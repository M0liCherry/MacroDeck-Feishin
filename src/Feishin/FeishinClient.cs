using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using MacroDeck.Sdk.MusicPlayer;
using Serilog;

namespace Feishin;

/// <summary>
/// Keeps one WebSocket to Feishin's remote-control server open, mirrors the player state it broadcasts,
/// and fetches synced lyrics from the same Navidrome server the cover art comes from. Everything the
/// rest of the plugin reads is taken from a lock-protected snapshot, so callers never touch the socket.
/// </summary>
internal sealed class FeishinClient : IAsyncDisposable
{
	private FeishinOptions _options;
	private readonly ILogger _logger;
	private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };

	public FeishinClient(FeishinOptions options, ILogger logger)
	{
		_options = options;
		_logger = logger;
	}

	public void UpdateOptions(FeishinOptions options) => _options = options;
	private readonly SemaphoreSlim _sendLock = new(1, 1);
	private readonly object _gate = new();

	// Live state, guarded by _gate.
	private bool _connected;
	private PlaybackState _playback = PlaybackState.Stopped;
	private string _track = "";
	private string _artist = "";
	private string _album = "";
	private string _songId = "";
	private string _imageUrl = "";
	private double _positionSeconds;
	private double _durationSeconds;
	private int _volume = 50;
	private bool _shuffle;
	private RepeatMode _repeat = RepeatMode.Off;
	private string _lyricPrevious = "";
	private string _lyricCurrent = "";
	private string _lyricNext = "";

	private List<(double StartMs, string Text)> _lyrics = [];
	private int _lyricIndex = -1;

	private readonly Dictionary<string, string> _artworkUrls = new(StringComparer.Ordinal);

	private ClientWebSocket? _socket;
	private CancellationTokenSource? _cts;
	private Task? _loop;

	/// <summary>Raised from a background thread whenever something a widget could show has changed.</summary>
	public event Action? Changed;

	public FeishinSnapshot Snapshot
	{
		get
		{
			lock (_gate)
			{
				return new FeishinSnapshot(
					_connected, _playback, _track, _artist, _album, _songId,
					_positionSeconds, _durationSeconds, _volume, _shuffle, _repeat,
					_lyricPrevious, _lyricCurrent, _lyricNext);
			}
		}
	}

	public void Start()
	{
		if (_cts is not null)
		{
			return;
		}

		_cts = new CancellationTokenSource();
		_loop = Task.Run(() => RunAsync(_cts.Token));
	}

	public void Stop()
	{
		var cts = _cts;
		_cts = null;
		cts?.Cancel();
		cts?.Dispose();
	}

	public async ValueTask DisposeAsync()
	{
		Stop();
		if (_loop is not null)
		{
			try
			{
				await _loop;
			}
			catch
			{
				// Shutdown is best effort.
			}
		}

		_http.Dispose();
		_sendLock.Dispose();
	}

	// ---- playback commands -------------------------------------------------------------------

	public Task PlayAsync(CancellationToken ct) => SendAsync(Simple("play"), ct);

	public Task PauseAsync(CancellationToken ct) => SendAsync(Simple("pause"), ct);

	public Task TogglePlayPauseAsync(CancellationToken ct)
	{
		var playing = Snapshot.Playback == PlaybackState.Playing;
		return SendAsync(Simple(playing ? "pause" : "play"), ct);
	}

	public Task NextAsync(CancellationToken ct) => SendAsync(Simple("next"), ct);

	public Task PreviousAsync(CancellationToken ct) => SendAsync(Simple("previous"), ct);

	public Task SetShuffleAsync(bool enabled, CancellationToken ct)
	{
		// Feishin's shuffle event is a toggle only, so only send it when the state must change.
		return Snapshot.Shuffle == enabled ? Task.CompletedTask : SendAsync(Simple("shuffle"), ct);
	}

	public Task SetRepeatModeAsync(RepeatMode mode, CancellationToken ct)
	{
		// Feishin cycles none -> all -> one. Drive it until it reaches the requested mode.
		var current = Snapshot.Repeat;
		if (current == mode)
		{
			return Task.CompletedTask;
		}

		var steps = (mode, current) switch
		{
			(RepeatMode.Track, RepeatMode.Off) => 3,       // off -> all -> one
			(RepeatMode.Track, RepeatMode.Context) => 2,   // all -> one
			(RepeatMode.Context, RepeatMode.Off) => 2,     // off -> all
			(RepeatMode.Context, RepeatMode.Track) => 3,   // one -> off -> all
			(RepeatMode.Off, RepeatMode.Track) => 1,       // one -> off
			(RepeatMode.Off, RepeatMode.Context) => 1,     // all -> off
			_ => 0
		};

		return RepeatAsync(steps, ct);
	}

	private async Task RepeatAsync(int steps, CancellationToken ct)
	{
		for (var i = 0; i < steps; i++)
		{
			await SendAsync(Simple("repeat"), ct);
			await Task.Delay(120, ct);
		}
	}

	public Task SeekAsync(TimeSpan position, CancellationToken ct)
	{
		var seconds = Math.Max(0, position.TotalSeconds);
		return SendAsync(new Dictionary<string, object?>
		{
			["event"] = "position",
			["position"] = seconds
		}, ct);
	}

	public Task SetVolumeAsync(int volumePercent, CancellationToken ct)
	{
		var volume = Math.Clamp(volumePercent, 0, 100);
		lock (_gate)
		{
			_volume = volume;
		}

		Changed?.Invoke();
		return SendAsync(new Dictionary<string, object?>
		{
			["event"] = "volume",
			["volume"] = volume
		}, ct);
	}

	// ---- artwork ------------------------------------------------------------------------------

	public async Task<byte[]?> GetArtworkAsync(string artworkId, CancellationToken ct)
	{
		string? url;
		lock (_gate)
		{
			if (string.Equals(artworkId, _songId, StringComparison.Ordinal))
			{
				url = _imageUrl;
			}
			else if (!_artworkUrls.TryGetValue(artworkId, out url))
			{
				url = null;
			}
		}

		if (string.IsNullOrEmpty(url))
		{
			_logger.Information("Artwork requested for {ArtworkId} but no URL (current song={SongId}).", artworkId, _songId);
			return null;
		}

		try
		{
			var fetchUrl = WithBiggerSize(url);
			using var response = await _http.GetAsync(fetchUrl, ct);
			if (!response.IsSuccessStatusCode)
			{
				_logger.Warning("Artwork fetch failed {Status} for {Url}", (int)response.StatusCode, RedactUrl(fetchUrl));
				return null;
			}

			var bytes = await response.Content.ReadAsByteArrayAsync(ct);
			_logger.Information("Artwork fetched {Bytes} bytes for {ArtworkId}.", bytes.Length, artworkId);
			return bytes;
		}
		catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
		{
			_logger.Warning("Could not fetch cover art for {ArtworkId}: {ErrorType}: {Error}",
				artworkId, exception.GetType().Name, Scrub(exception.Message));
			return null;
		}
	}

	// Subsonic/Navidrome URLs carry credentials in the query string (u/t/s/p). Logs are shared
	// when asking for support, so never log the query: keep only scheme, host and path.
	private static string RedactUrl(string? url)
	{
		if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
		{
			return "<invalid url>";
		}

		return uri.GetLeftPart(UriPartial.Path);
	}

	// Exception messages can embed the request URI (and therefore the Subsonic auth params), so
	// anything logged from a fetch failure goes through here first.
	private static string Scrub(string? text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return string.Empty;
		}

		return System.Text.RegularExpressions.Regex.Replace(
			text,
			@"[a-z][a-z0-9+.-]*://[^\s""'<>]+",
			match => RedactUrl(match.Value));
	}

	private static string WithBiggerSize(string url)
	{
		// Feishin asks Navidrome for size=300; the widget has more pixels, so ask for a sharper one.
		return System.Text.RegularExpressions.Regex.Replace(url, @"([?&]size=)\d+", "${1}600");
	}

	// ---- socket loop -------------------------------------------------------------------------

	private async Task RunAsync(CancellationToken ct)
	{
		while (!ct.IsCancellationRequested)
		{
			try
			{
				using var socket = new ClientWebSocket();
				_socket = socket;
				await socket.ConnectAsync(_options.WebSocketUri, ct);
				await SendRawAsync(socket, new Dictionary<string, object?>
				{
					["event"] = "authenticate",
					["header"] = $"Basic {_options.BasicAuth}"
				}, ct);

				await ReceiveLoopAsync(socket, ct);
			}
			catch (OperationCanceledException)
			{
				break;
			}
			catch (Exception exception) when (exception is WebSocketException or HttpRequestException or IOException)
			{
				_logger.Debug(exception, "Feishin remote connection dropped; retrying.");
			}

			lock (_gate)
			{
				_connected = false;
			}

			Changed?.Invoke();
			_socket = null;

			try
			{
				await Task.Delay(TimeSpan.FromSeconds(3), ct);
			}
			catch (OperationCanceledException)
			{
				break;
			}
		}
	}

	private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
	{
		var buffer = new byte[64 * 1024];
		var builder = new StringBuilder();

		while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
		{
			var result = await socket.ReceiveAsync(buffer, ct);
			if (result.MessageType == WebSocketMessageType.Close)
			{
				return;
			}

			builder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
			if (!result.EndOfMessage)
			{
				continue;
			}

			var text = builder.ToString();
			builder.Clear();
			HandleMessage(text);
		}
	}

	private void HandleMessage(string text)
	{
		try
		{
			using var document = JsonDocument.Parse(text);
			var root = document.RootElement;
			if (!root.TryGetProperty("event", out var eventElement))
			{
				return;
			}

			var name = eventElement.GetString();
			if (!root.TryGetProperty("data", out var data))
			{
				return;
			}

			var changed = name switch
			{
				"state" => ApplyState(data),
				"song" => ApplySong(data),
				"playback" => ApplyPlayback(data),
				"position" => ApplyPosition(data),
				"volume" => ApplyVolume(data),
				"repeat" => ApplyRepeat(data),
				"shuffle" => ApplyShuffle(data),
				_ => false
			};

			if (changed)
			{
				Changed?.Invoke();
			}
		}
		catch (JsonException exception)
		{
			_logger.Debug(exception, "Ignored a malformed Feishin message.");
		}
	}

	private bool ApplyState(JsonElement data)
	{
		var changed = false;

		if (data.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String)
		{
			changed |= SetPlayback(status.GetString());
		}

		if (data.TryGetProperty("volume", out var volume) && volume.ValueKind == JsonValueKind.Number)
		{
			changed |= SetVolume(volume.GetDouble());
		}

		if (data.TryGetProperty("shuffle", out var shuffle) &&
			shuffle.ValueKind is JsonValueKind.True or JsonValueKind.False)
		{
			changed |= SetShuffle(shuffle.GetBoolean());
		}

		if (data.TryGetProperty("repeat", out var repeat) && repeat.ValueKind == JsonValueKind.String)
		{
			changed |= SetRepeat(repeat.GetString());
		}

		if (data.TryGetProperty("song", out var song) && song.ValueKind == JsonValueKind.Object)
		{
			changed |= ApplySongProperties(song, queueLyrics: true);
		}

		if (data.TryGetProperty("position", out var position) && position.ValueKind == JsonValueKind.Number)
		{
			changed |= SetPosition(position.GetDouble());
		}

		bool wasConnected;
		lock (_gate)
		{
			wasConnected = _connected;
			_connected = true;
		}

		if (!wasConnected)
		{
			_logger.Information("Connected to the Feishin remote at {Uri}.", _options.WebSocketUri);
		}

		return true;
	}

	private bool ApplySong(JsonElement data)
	{
		if (data.ValueKind != JsonValueKind.Object)
		{
			return false;
		}

		return ApplySongProperties(data, queueLyrics: true);
	}

	private bool ApplySongProperties(JsonElement data, bool queueLyrics)
	{
		var id = data.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
			? idElement.GetString() ?? ""
			: "";

		var track = Str(data, "name");
		var artist = Str(data, "artistName");
		var album = Str(data, "album");
		var imageUrl = Str(data, "imageUrl");
		double durationMs = data.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number
			? d.GetDouble()
			: 0;

		var songChanged = id.Length > 0 && !string.Equals(id, _songId, StringComparison.Ordinal);

		lock (_gate)
		{
			_track = track;
			_artist = artist;
			_album = album;
			_songId = id;
			_imageUrl = imageUrl;
			_durationSeconds = durationMs / 1000.0;

			if (id.Length > 0 && !string.IsNullOrEmpty(imageUrl))
			{
				_artworkUrls[id] = imageUrl;
				if (_artworkUrls.Count > 32)
				{
					_artworkUrls.Clear();
					_artworkUrls[id] = imageUrl;
				}
			}

			if (songChanged)
			{
				_lyrics = [];
				_lyricIndex = -1;
				_lyricPrevious = "";
				_lyricCurrent = "";
				_lyricNext = "";
			}
		}

		if (songChanged)
		{
			_logger.Information("Song changed to {Track} by {Artist} ({SongId}).", track, artist, id);
		}

		if (queueLyrics && songChanged && id.Length > 0 && !string.IsNullOrEmpty(imageUrl))
		{
			_ = Task.Run(() => LoadLyricsAsync(id, imageUrl));
		}

		return true;
	}

	private bool ApplyPlayback(JsonElement data)
	{
		return data.ValueKind == JsonValueKind.String && SetPlayback(data.GetString());
	}

	private bool ApplyPosition(JsonElement data)
	{
		return data.ValueKind == JsonValueKind.Number && SetPosition(data.GetDouble());
	}

	private bool ApplyVolume(JsonElement data)
	{
		return data.ValueKind == JsonValueKind.Number && SetVolume(data.GetDouble());
	}

	private bool ApplyRepeat(JsonElement data)
	{
		return data.ValueKind == JsonValueKind.String && SetRepeat(data.GetString());
	}

	private bool ApplyShuffle(JsonElement data)
	{
		return data.ValueKind is JsonValueKind.True or JsonValueKind.False && SetShuffle(data.GetBoolean());
	}

	// ---- state setters (must be called under _gate) -------------------------------------------

	private bool SetPlayback(string? status)
	{
		var playback = status switch
		{
			"playing" => PlaybackState.Playing,
			"paused" => PlaybackState.Paused,
			_ => PlaybackState.Stopped
		};

		lock (_gate)
		{
			if (_playback == playback)
			{
				return false;
			}

			_playback = playback;
		}

		return true;
	}

	private bool SetVolume(double volume)
	{
		var value = (int)Math.Round(Math.Clamp(volume, 0, 100));
		lock (_gate)
		{
			if (_volume == value)
			{
				return false;
			}

			_volume = value;
		}

		return true;
	}

	private bool SetShuffle(bool shuffle)
	{
		lock (_gate)
		{
			if (_shuffle == shuffle)
			{
				return false;
			}

			_shuffle = shuffle;
		}

		return true;
	}

	private bool SetRepeat(string? repeat)
	{
		var mode = repeat switch
		{
			"all" => RepeatMode.Context,
			"one" => RepeatMode.Track,
			_ => RepeatMode.Off
		};

		lock (_gate)
		{
			if (_repeat == mode)
			{
				return false;
			}

			_repeat = mode;
		}

		return true;
	}

	private bool SetPosition(double seconds)
	{
		lock (_gate)
		{
			if (Math.Abs(_positionSeconds - seconds) < 0.01)
			{
				return false;
			}

			_positionSeconds = seconds;
			return RecomputeLyricUnderLock();
		}
	}

	/// <summary>Recomputes which synced lyric line is current. Caller holds <c>_gate</c>.</summary>
	private bool RecomputeLyricUnderLock()
	{
		if (_lyrics.Count == 0)
		{
			return false;
		}

		var ms = _positionSeconds * 1000.0;
		var index = -1;
		for (var i = 0; i < _lyrics.Count; i++)
		{
			if (_lyrics[i].StartMs <= ms)
			{
				index = i;
			}
			else
			{
				break;
			}
		}

		if (index == _lyricIndex)
		{
			return false;
		}

		_lyricIndex = index;
		_lyricPrevious = index > 0 ? _lyrics[index - 1].Text : "";
		_lyricCurrent = index >= 0 ? _lyrics[index].Text : "";
		_lyricNext = index + 1 < _lyrics.Count ? _lyrics[index + 1].Text : "";
		return true;
	}

	// ---- lyrics ------------------------------------------------------------------------------

	private async Task LoadLyricsAsync(string songId, string imageUrl)
	{
		try
		{
			var auth = ParseSubsonic(imageUrl);
			if (auth is not { } parts)
			{
				return;
			}

			var url = $"{parts.Base}/rest/getLyricsBySongId.view?id={Uri.EscapeDataString(songId)}" +
				$"&{parts.Query}&f=json&v=1.16.1&c=Feishin";
			_logger.Information("Fetching synced lyrics for {SongId} from {Url}.", songId, RedactUrl(url));
			var json = await _http.GetStringAsync(url);
			var lines = ParseLyrics(json);
			_logger.Information("Parsed {Count} synced lyric line(s) for {SongId}.", lines.Count, songId);
			if (lines.Count == 0)
			{
				return;
			}

			lock (_gate)
			{
				if (!string.Equals(_songId, songId, StringComparison.Ordinal))
				{
					_logger.Information("Ignored lyrics for {SongId}: the song moved on.", songId);
					return;
				}

				_lyrics = lines;
				_lyricIndex = int.MinValue; // force a recompute even when the playhead is before line 1
				RecomputeLyricUnderLock();
			}

			Changed?.Invoke();
		}
		catch (Exception exception)
		{
			_logger.Warning("Could not load synced lyrics for {SongId}: {ErrorType}: {Error}",
				songId, exception.GetType().Name, Scrub(exception.Message));
		}
	}

	private static List<(double StartMs, string Text)> ParseLyrics(string json)
	{
		var lines = new List<(double, string)>();
		using var document = JsonDocument.Parse(json);
		if (!document.RootElement.TryGetProperty("subsonic-response", out var response) ||
			!response.TryGetProperty("lyricsList", out var list) ||
			!list.TryGetProperty("structuredLyrics", out var structured) ||
			structured.ValueKind != JsonValueKind.Array)
		{
			return lines;
		}

		foreach (var entry in structured.EnumerateArray())
		{
			if (!entry.TryGetProperty("line", out var lineArray) || lineArray.ValueKind != JsonValueKind.Array)
			{
				continue;
			}

			foreach (var line in lineArray.EnumerateArray())
			{
				if (!line.TryGetProperty("start", out var start) || start.ValueKind != JsonValueKind.Number ||
					!line.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String)
				{
					continue;
				}

				lines.Add((start.GetDouble(), value.GetString() ?? ""));
			}

			if (lines.Count > 0)
			{
				break;
			}
		}

		lines.Sort((a, b) => a.Item1.CompareTo(b.Item1));
		return lines;
	}

	private static readonly string[] RequiredAuthKeys = ["u", "s", "t", "p"];

	private static (string Base, string Query)? ParseSubsonic(string? imageUrl)
	{
		if (string.IsNullOrEmpty(imageUrl) || !Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri))
		{
			return null;
		}

		var values = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
		{
			var separator = part.IndexOf('=');
			if (separator > 0)
			{
				values[part[..separator]] = part[(separator + 1)..];
			}
		}

		if (!values.ContainsKey("u"))
		{
			return null;
		}

		var kept = RequiredAuthKeys
			.Where(values.ContainsKey)
			.Select(key => $"{key}={values[key]}");

		return ($"{uri.Scheme}://{uri.Authority}", string.Join("&", kept));
	}

	// ---- sending -----------------------------------------------------------------------------

	private static Dictionary<string, object?> Simple(string name) => new() { ["event"] = name };

	private async Task SendAsync(object payload, CancellationToken ct)
	{
		var socket = _socket;
		if (socket is null || socket.State != WebSocketState.Open)
		{
			return;
		}

		try
		{
			await SendRawAsync(socket, payload, ct);
		}
		catch (Exception exception) when (exception is WebSocketException or IOException or ObjectDisposedException)
		{
			_logger.Debug(exception, "Could not send a command to Feishin.");
		}
	}

	private async Task SendRawAsync(ClientWebSocket socket, object payload, CancellationToken ct)
	{
		var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
		await _sendLock.WaitAsync(ct);
		try
		{
			await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
		}
		finally
		{
			_sendLock.Release();
		}
	}

	private static string Str(JsonElement data, string name)
	{
		return data.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
			? element.GetString() ?? ""
			: "";
	}
}