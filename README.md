# Feishin plugin for Macro Deck

<a href="https://macro-deck.app/store/com.molicherry.feishin-support"><img alt="Open in the Macro Deck Store" src="https://assets.macro-deck.app/branding/Open%20in%20the%20Macro%20Deck%20Store%20Badge%20Dark.png" height="56"></a>

Control [Feishin](https://github.com/jeffvli/feishin) from Macro Deck.

## Features

- **Now playing**: track, artist, album, playback status, and cover art (via Macro Deck music player integration).
- **Transport controls**: play/pause, next, previous, shuffle, repeat, seek, volume.
- **Volume slider widget**: a custom Feishin volume slider (`Feishin Volume`) you can place on the deck.
- **Synced lyrics widget**: shows previous/current/next lyric line (`Feishin Lyrics`).
- **Variables**: `feishin_track`, `feishin_artist`, `feishin_album`, `feishin_status`, `feishin_volume`, `feishin_lyric_previous/current/next`.

## Setup

1. In Feishin desktop, enable the **Remote Control** server (Settings → Remote Control).
2. Note the host/port/username/password shown by Feishin.
3. Install the plugin in Macro Deck.
4. Open the plugin configuration in Macro Deck and enter:
   - **Host**: Feishin PC IP/hostname (use `127.0.0.1` if Macro Deck runs on the same PC)
   - **Port**: default `4333`
   - **Username**: Feishin remote username
   - **Password**: Feishin remote password
5. Save the configuration and restart/reload the plugin if needed.

## Widgets

- **Feishin Volume**: drag to set Feishin volume.
- **Feishin Lyrics**: displays synced lyrics for the current track.

## Notes

- This plugin connects to Feishin's local remote-control WebSocket server for playback state and
  control.
- **Lyrics and cover art are not fetched over that WebSocket.** Feishin exposes the URLs for them, and
  the plugin loads them directly from the media server running behind Feishin (for example Navidrome or
  any other Subsonic-compatible server), using the URL Feishin provides for the current track. Those
  requests therefore reach your media server directly and carry the media server's own access
  parameters; they are separate from the Feishin WebSocket connection.
- Default connection is `127.0.0.1:4333` with username `feishin` (configure your own password).

## Build

```bash
dotnet build src/Feishin/Feishin.csproj -c Release
```

## Disclosure

Developed with AI coding assistance; reviewed and tested before release.

## License

MIT
