# Jellyfin DirectCastTV Plugin (v1.23.1)

Native Jellyfin Live TV plugin (`net10.0`) combining IPTV/XMLTV aggregation with 24/7 virtual linear channels.

## Features
- Native `ILiveTvService` provider with 100+ library-based virtual channel presets
- 18 Chronolists channels (800–817), synced to in-universe watch order
- Up to 10 top music-video genre channels (818–827), 10 music genre channels (828–837), and an audiobook channel (838)
- 40 curated library channels (839–878)
- Music Video, Music, Audiobook, SUB/WAVE radio, and FreshRSS briefing channels
- Weather Station (900), Morning Briefing (903), and World Monitor (904, default off) slide channels — see [docs/MORNING-BRIEFING-AND-NARRATION.md](docs/MORNING-BRIEFING-AND-NARRATION.md) and [docs/WORLDMONITOR-CHANNEL.md](docs/WORLDMONITOR-CHANNEL.md)
- Optional AI channel assistant and Home Assistant webhook integration
- Built-in web configuration UI (`Configuration/configPage.html`)

## Build
```bash
dotnet publish Jellyfin.Plugin.DirectCastTV/Jellyfin.Plugin.DirectCastTV.csproj -c Release -o out
```
Copy the compiled files from `out/` into your Jellyfin `config/plugins/DirectCastTV_1.23.1.0/` directory and restart Jellyfin.

> **Release note (`v1.23.0`):** `build.yaml` is aligned to `1.22.0.0` (matching `.csproj`) and adds the 800-series Chronolists, music, audiobook, and expanded library channel lineup.

## Human–AI Collaboration & Credits

DirectCastTV is developed through a human-directed collaboration between its creator and AI development tools.

The project creator defines the plugin's purpose, feature requirements, integration priorities, expected behavior, and release direction; reviews implementation choices; tests and evaluates changes; and decides what is accepted. AI tools assist with software design, C# implementation, troubleshooting, research, test and build improvements, and documentation.

The project is therefore neither solely AI-generated nor solely AI-authored: its direction and acceptance decisions are led by the human creator, with AI serving as a development collaborator.


## STARFALL — Galactic Network

STARFALL 12.24.1 now includes its own read-only Browser TV spectator renderer and FFmpeg HLS service. Add `http://YOUR-STARFALL-HOST:8090/broadcast.m3u` as a DirectCastTV IPTV source after configuring `STARFALL_BROADCAST_STREAM_URL` in STARFALL's `.env`. See [docs/STARFALL-LIVE-CHANNEL.md](docs/STARFALL-LIVE-CHANNEL.md) for the complete setup and troubleshooting steps.
