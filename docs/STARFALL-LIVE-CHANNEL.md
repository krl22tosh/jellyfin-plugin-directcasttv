# STARFALL — Galactic Network integration

DirectCastTV can expose STARFALL as a Live TV channel through its existing
IPTV M3U source support. This keeps the integration additive: it does not
replace library channels, music channels, Chronolists, or existing IPTV
providers.

## Requirements

- STARFALL 12.24.0 or newer with the broadcast-feed change merged.
- A separate read-only spectator renderer that captures the STARFALL spectator
  presentation and encodes a continuous HLS or MPEG-TS stream.
- Network reachability from both the STARFALL host and Jellyfin host to the
  renderer output, as appropriate.

**Important:** STARFALL's `/api/broadcast/state` endpoint supplies public game
state for camera selection and overlays. It is not a video stream. DirectCastTV
cannot turn JSON into gameplay video by itself; the renderer/encoder is
required.

## Setup

1. Deploy the STARFALL update and configure the renderer to publish an HLS
   playlist, for example
   `http://broadcast-renderer:8088/live/starfall/index.m3u8`.
2. Set `STARFALL_BROADCAST_STREAM_URL` in the STARFALL server environment to
   that exact renderer URL, then restart STARFALL.
3. Check `http://YOUR-STARFALL-HOST:8080/broadcast.m3u`. It should return an
   M3U playlist containing the configured stream URL and channel number 879.
   A 503 response means the renderer URL has not been configured.
4. In Jellyfin, open **Dashboard → Plugins → DirectCastTV → IPTV Sources**.
5. Add a custom IPTV source:
   - Name: `STARFALL — Galactic Network`
   - M3U URL: `http://YOUR-STARFALL-HOST:8080/broadcast.m3u`
   - XMLTV URL: leave blank (optional)
6. Save the DirectCastTV configuration and refresh Live TV channels in Jellyfin.

## STARFALL read-only feed

The renderer may poll:

`GET http://YOUR-STARFALL-HOST:8080/api/broadcast/state`

The response contains `ok`, `game`, `version`, `generatedAt`, and the
public STARFALL state object. It is intended only for observation. The renderer
must not send player commands, modify campaign saves, or use GM endpoints.

## Channel behavior and troubleshooting

- Channel number: **879** (change the playlist metadata if that number is
  already allocated in your Jellyfin lineup).
- If the playlist returns HTTP 503, set or correct
  `STARFALL_BROADCAST_STREAM_URL`.
- If the channel appears but playback fails, open the renderer's HLS URL from
  the Jellyfin host and verify that segments are being generated and remain
  reachable.
- Use a trusted LAN or VPN. The STARFALL API and renderer should not be exposed
  publicly without an access-control layer.
