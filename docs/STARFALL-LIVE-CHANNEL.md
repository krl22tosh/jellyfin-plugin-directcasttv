# STARFALL — Galactic Network integration

DirectCastTV exposes STARFALL as a Live TV channel through its existing IPTV
M3U source support. This is additive and does not replace library channels,
music channels, Chronolists, or existing IPTV providers.

## Requirements

- STARFALL 12.24.1 or newer.
- Docker Compose on the STARFALL host.
- Network reachability from the Jellyfin host to STARFALL port 8090 and the
  renderer HLS port 8088.

STARFALL 12.24.1 includes the read-only Browser TV spectator renderer and FFmpeg
HLS encoder in its Compose stack. No separate third-party renderer is needed.

## Configure STARFALL

In the STARFALL deployment directory, add this to the existing \`.env\` file.
Use the STARFALL host LAN IP or DNS name reachable from Jellyfin:

\`\`\`env
STARFALL_BROADCAST_STREAM_URL=http://YOUR-STARFALL-HOST:8088/live/starfall/index.m3u8
\`\`\`

Rebuild and start the STARFALL stack:

\`\`\`bash
docker compose up -d --build
docker compose ps
docker compose logs --tail=100 starfall-broadcast-renderer
curl -fsS http://127.0.0.1:8088/healthz
curl -fsS http://127.0.0.1:8090/broadcast.m3u
\`\`\`

The renderer opens STARFALL's shared Browser TV view in read-only broadcast
mode, captures the live game display, and publishes HLS. The M3U endpoint
returns HTTP 503 until \`STARFALL_BROADCAST_STREAM_URL\` is set to a valid
HTTP(S) URL.

## Add the channel in Jellyfin

Open **Dashboard → Plugins → DirectCastTV → IPTV Sources** and add a custom
source:

- Name: \`STARFALL — Galactic Network\`
- M3U URL: \`http://YOUR-STARFALL-HOST:8090/broadcast.m3u\`
- XMLTV URL: leave blank (optional).

Save the DirectCastTV configuration and refresh Live TV channels. The channel
appears as **879 — STARFALL — Galactic Network**.

## Troubleshooting

- If \`/broadcast.m3u\` returns HTTP 503, set or correct
  \`STARFALL_BROADCAST_STREAM_URL\` in STARFALL's \`.env\`, then recreate the
  STARFALL container.
- If the renderer health endpoint is unavailable, inspect
  \`docker compose logs starfall-broadcast-renderer\`.
- If the channel appears but playback fails, open the HLS playlist from the
  Jellyfin host and confirm that its referenced \`.ts\` segments are reachable.
- Channel 879 can be changed in STARFALL's \`broadcast.js\` if it conflicts with
  an existing lineup assignment.
- Keep both ports on a trusted LAN or VPN. Do not expose the open STARFALL GM
  interface or renderer publicly without an access-control layer.
