using MacroDeck.Sdk.MusicPlayer;

namespace Feishin;

/// <summary>An immutable view of the player at one moment, safe to hand across threads.</summary>
internal readonly record struct FeishinSnapshot(
	bool Connected,
	PlaybackState Playback,
	string Track,
	string Artist,
	string Album,
	string SongId,
	string CoverUrl,
	double PositionSeconds,
	double DurationSeconds,
	int Volume,
	bool Shuffle,
	RepeatMode Repeat,
	string LyricPrevious,
	string LyricCurrent,
	string LyricNext)
{
	public static FeishinSnapshot Empty { get; } = new(
		false, PlaybackState.Stopped, "", "", "", "", "", 0, 0, 50, false, RepeatMode.Off, "", "", "");
}