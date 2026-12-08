using System.Globalization;
using System.Text.Json;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.ConfigFlow;
using MacroDeck.Sdk.MusicPlayer;
using MacroDeck.Sdk.MusicPlayer.Actions;
using MacroDeck.Sdk.Ui;
using MacroDeck.Sdk.Variables;
using MacroDeck.Sdk.Widgets;
using MacroDeck.Ui.Model.Resources;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using MacroDeck.Ui.Widgets;
using Serilog;

namespace Feishin;

/// <summary>
/// Exposes Feishin to Macro Deck as a standard music player (cover, title, artist, timeline, transport
/// actions), publishes synced lyric lines as variables, and provides a volume slider widget.
/// </summary>
public sealed class FeishinIntegration : IPluginIntegration, IMusicPlayerProvider, IVariableProvider,
	IWidgetTypeProvider, IUiProvider, IConfigFlowProvider, IAsyncDisposable
{
	private const string InstanceId = "feishin";
	private const string LyricsTypeLocalId = "lyrics";
	private const string VolumeTypeLocalId = "volume";

	// The volume-up glyph from the Font Awesome pack the deck already uses.
	private static readonly Guid SpeakerIconId = Guid.Parse("3c8ed205-8e08-4d6f-8ae4-428b9abb7ca2");

	// Lyrics move line by line; a one-second poll keeps them in step without a single push.
	private static readonly TimeSpan LyricRefresh = TimeSpan.FromSeconds(1);

	private readonly ILogger _logger;
	private readonly LyricsModel _lyrics = new();
	private readonly VolumeModel _volume = new();

	private FeishinOptions _options = FeishinOptions.Default;
	private FeishinClient _client;
	private FeishinPlayer _player;

	private IIntegrationContext? _context;
	private string? _lyricsTypeId;
	private string? _volumeTypeId;
	private int _animating;

	public FeishinIntegration(ILogger logger)
	{
		_logger = logger.ForContext<FeishinIntegration>();
		_client = new FeishinClient(_options, _logger);
		_player = new FeishinPlayer(_client);
		_client.Changed += OnClientChanged;
		Actions = MusicPlayerActions.Common(ResolvePlayer, GetInstances);
	}

	public IReadOnlyList<IActionDefinition> Actions { get; }

	public bool AllowsMultipleConfigurations => false;
	public bool RequiresConfiguration => false;
	public IConfigFlow CreateConfigFlow() => new FeishinConfigFlow(_options);

	public async Task InitializeAsync(IIntegrationContext context)
	{
		_context = context;
		try
		{
			_options = await FeishinOptions.LoadAsync(context.Config, CancellationToken.None);
		}
		catch (Exception ex)
		{
			_logger.Warning(ex, "Could not load Feishin config; using defaults.");
			_options = FeishinOptions.Default;
		}

		_client.UpdateOptions(_options);
		_client.Start();
		_volume.Level.Set(Math.Clamp(_client.Snapshot.Volume, 0, 100) / 100.0);	}

	public async Task ShutdownAsync()
	{
		_client.Stop();
		await _client.DisposeAsync();
	}

	public async ValueTask DisposeAsync()
	{
		_client.Stop();
		await _client.DisposeAsync();
	}

	// ---- music player provider ---------------------------------------------------------------

	public IReadOnlyList<MusicPlayerInstance> GetInstances() =>
	[
		new(InstanceId, "Feishin")
	];

	public IMusicPlayer? GetPlayer(string instanceId) => ResolvePlayer(instanceId);

	private IMusicPlayer? ResolvePlayer(string? instanceId) =>
		string.Equals(instanceId, InstanceId, StringComparison.Ordinal) ? _player : null;

	// ---- variables ---------------------------------------------------------------------------

	public IReadOnlyList<VariableDefinition> Variables { get; } =
	[
		Text("feishin_track", "Feishin Track"),
		Text("feishin_artist", "Feishin Artist"),
		Text("feishin_album", "Feishin Album"),
		Status(),
		Lyric("feishin_lyric_previous", "Feishin Lyric Previous"),
		Lyric("feishin_lyric_current", "Feishin Lyric Current"),
		Lyric("feishin_lyric_next", "Feishin Lyric Next"),
		VariableDefinition.Eager("feishin_volume", VariableType.Numeric) with
		{
			Id = "volume",
			DisplayName = "Feishin Volume",
			Unit = "%",
			RefreshInterval = TimeSpan.FromSeconds(1)
		}
	];

	public ValueTask<VariableReading> ReadAsync(string localId, CancellationToken cancellationToken)
	{
		var snapshot = _client.Snapshot;
		object? value = localId switch
		{
			"track" or "feishin_track" or "feishin-track" => snapshot.Track,
			"artist" or "feishin_artist" or "feishin-artist" => snapshot.Artist,
			"album" or "feishin_album" or "feishin-album" => snapshot.Album,
			"status" or "feishin_status" or "feishin-status" => snapshot.Playback == MacroDeck.Sdk.MusicPlayer.PlaybackState.Playing ? "playing"
				: snapshot.Playback == MacroDeck.Sdk.MusicPlayer.PlaybackState.Paused ? "paused"
				: "stopped",
			"lyric_previous" or "feishin_lyric_previous" or "feishin-lyric-previous" => snapshot.LyricPrevious,
			"lyric_current" or "feishin_lyric_current" or "feishin-lyric-current" => snapshot.LyricCurrent,
			"lyric_next" or "feishin_lyric_next" or "feishin-lyric-next" => snapshot.LyricNext,
			"volume" or "feishin_volume" or "feishin-volume" => snapshot.Volume,
			_ => null
		};

		return ValueTask.FromResult(VariableReading.Of(value ?? ""));
	}

	// ---- custom widgets ----------------------------------------------------------------------

	public async Task InitializeAsync(IWidgetTypeProviderContext context, CancellationToken cancellationToken = default)
	{
		var registration = await context.RegisterWidgetTypeAsync(
			new WidgetTypeDescriptor(
				LyricsTypeLocalId,
				"Feishin Lyrics",
				"Synced lyrics: previous, current and next line, updated as the song plays.",
				DefaultData: "{}",
				DataSchema: "{\"type\":\"object\"}"),
			cancellationToken);

		_lyricsTypeId = registration.WidgetTypeId;

		var volumeRegistration = await context.RegisterWidgetTypeAsync(
			new WidgetTypeDescriptor(
				VolumeTypeLocalId,
				"Feishin Volume",
				"Volume slider for Feishin.",
				DefaultData: "{}",
				DataSchema: "{\"type\":\"object\"}"),
			cancellationToken);

		_volumeTypeId = volumeRegistration.WidgetTypeId;

	}

	public IReadOnlyList<WidgetTypeDescriptor> GetWidgetTypes() => [];

	public IReadOnlyList<UiSurfaceDeclaration> Surfaces { get; } =
	[
		new() { Kind = UiSurfaceKinds.Widget, SessionMode = UiSessionModes.Shared },
		new() { Kind = UiSurfaceKinds.Preview, SessionMode = UiSessionModes.Shared }
	];

	public async Task<IUiSession?> CreateSessionAsync(UiSessionRequest request, CancellationToken cancellationToken)
	{
		var lyricsMatched = _lyricsTypeId is not null && UiWidgetSurface.IsFor(request.Surface, _lyricsTypeId);
		var volumeMatched = _volumeTypeId is not null && UiWidgetSurface.IsFor(request.Surface, _volumeTypeId);

		if (lyricsMatched)
		{
			var view = new UiView(request.Surface, LyricsView.Build(request.Surface, _lyrics));
			return new ViewSession(view);
		}

		if (volumeMatched)
		{
			var icon = await TryGetSpeakerIconAsync(cancellationToken);
			var view = new UiView(request.Surface, VolumeView.Build(request.Surface, _volume, SetVolumeFromLevel, icon));
			return new ViewSession(view);
		}

		return null;
	}

	private async Task<UiResource?> TryGetSpeakerIconAsync(CancellationToken cancellationToken)
	{
		if (_context is null) return null;
		try
		{
			return await _context.UiResources.GetIconAsync(SpeakerIconId, cancellationToken);
		}
		catch (UiResourceException)
		{
			return null;
		}
	}

	private void SetVolumeFromLevel(double level)
	{
		var volume = (int)Math.Round(Math.Clamp(level, 0, 1) * 100);
		_ = _client.SetVolumeAsync(volume, CancellationToken.None);
	}

	private void OnClientChanged()
	{
		_context?.Variables.RequestRefreshAsync();
		var snapshot = _client.Snapshot;

		var volume = Math.Clamp(snapshot.Volume, 0, 100) / 100.0;
		if (Math.Abs(_volume.Level.Peek() - volume) > 0.0005)
			_volume.Level.Set(volume);


		var changed = !string.Equals(_lyrics.Current.Peek(), snapshot.LyricCurrent, StringComparison.Ordinal)
			|| !string.Equals(_lyrics.Previous.Peek(), snapshot.LyricPrevious, StringComparison.Ordinal)
			|| !string.Equals(_lyrics.Next.Peek(), snapshot.LyricNext, StringComparison.Ordinal);

		if (!changed) return;

		_lyrics.Previous.Set(snapshot.LyricPrevious);
		_lyrics.Current.Set(snapshot.LyricCurrent);
		_lyrics.Next.Set(snapshot.LyricNext);
		_ = AnimateAsync();
	}

	private async Task AnimateAsync()
	{
		if (Interlocked.CompareExchange(ref _animating, 1, 0) != 0) return;
		try
		{
			_lyrics.Slide.Set(0.12);
			_lyrics.Fade.Set(0.2);
			for (var step = 0; step < 4; step++)
			{
				await Task.Delay(45);
				_lyrics.Slide.Set(_lyrics.Slide.Peek() * 0.35);
				_lyrics.Fade.Set(Math.Min(1, _lyrics.Fade.Peek() + 0.22));
			}
			_lyrics.Slide.Set(0);
			_lyrics.Fade.Set(1);
		}
		finally
		{
			Volatile.Write(ref _animating, 0);
		}
	}

	private static VariableDefinition Text(string name, string displayName)
		=> VariableDefinition.Eager(name, VariableType.Text) with
		{
			DisplayName = displayName,
			RefreshInterval = TimeSpan.FromSeconds(3)
		};

	private static VariableDefinition Status()
		=> VariableDefinition.Eager("feishin_status", VariableType.Text) with
		{
			DisplayName = "Feishin Status",
			RefreshInterval = TimeSpan.FromSeconds(1)
		};

	private static VariableDefinition Lyric(string name, string displayName)
		=> VariableDefinition.Eager(name, VariableType.Text) with
		{
			DisplayName = displayName,
			RefreshInterval = LyricRefresh
		};
}

