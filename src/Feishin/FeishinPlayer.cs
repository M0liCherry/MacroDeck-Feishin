using MacroDeck.Sdk.MusicPlayer;

namespace Feishin;

/// <summary>Adapts the live <see cref="FeishinClient"/> to the host's provider-agnostic player contract.</summary>
internal sealed class FeishinPlayer(FeishinClient client) : IMusicPlayer
{
	public Task<MusicPlayerState> GetStateAsync(CancellationToken cancellationToken = default)
	{
		var snapshot = client.Snapshot;
		if (!snapshot.Connected)
		{
			return Task.FromResult(MusicPlayerState.Unavailable("Feishin offline"));
		}

		return Task.FromResult(new MusicPlayerState
		{
			IsConnected = true,
			PlaybackState = snapshot.Playback,
			TrackName = snapshot.Track,
			Artists = string.IsNullOrEmpty(snapshot.Artist) ? [] : [snapshot.Artist],
			AlbumName = snapshot.Album,
			ArtworkId = string.IsNullOrEmpty(snapshot.SongId) ? null : snapshot.SongId,
			Position = TimeSpan.FromSeconds(snapshot.PositionSeconds),
			Duration = TimeSpan.FromSeconds(snapshot.DurationSeconds),
			VolumePercent = snapshot.Volume,
			ShuffleEnabled = snapshot.Shuffle,
			RepeatMode = snapshot.Repeat,
			DeviceName = "Feishin"
		});
	}

	public async Task<MusicPlayerArtwork?> GetArtworkAsync(string artworkId, CancellationToken cancellationToken = default)
	{
		var bytes = await client.GetArtworkAsync(artworkId, cancellationToken);
		return bytes is null ? null : new MusicPlayerArtwork(bytes, "image/jpeg");
	}

	public Task PlayAsync(CancellationToken cancellationToken = default) => client.PlayAsync(cancellationToken);

	public Task PauseAsync(CancellationToken cancellationToken = default) => client.PauseAsync(cancellationToken);

	public Task TogglePlayPauseAsync(CancellationToken cancellationToken = default) =>
		client.TogglePlayPauseAsync(cancellationToken);

	public Task NextAsync(CancellationToken cancellationToken = default) => client.NextAsync(cancellationToken);

	public Task PreviousAsync(CancellationToken cancellationToken = default) => client.PreviousAsync(cancellationToken);

	public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) =>
		client.SeekAsync(position, cancellationToken);

	public Task SetVolumeAsync(int volumePercent, CancellationToken cancellationToken = default) =>
		client.SetVolumeAsync(volumePercent, cancellationToken);

	public Task SetShuffleAsync(bool enabled, CancellationToken cancellationToken = default) =>
		client.SetShuffleAsync(enabled, cancellationToken);

	public Task SetRepeatModeAsync(RepeatMode mode, CancellationToken cancellationToken = default) =>
		client.SetRepeatModeAsync(mode, cancellationToken);
}