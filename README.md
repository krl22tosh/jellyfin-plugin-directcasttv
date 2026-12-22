# Jellyfin DirectCastTV Plugin (v1.22-fixed)

Native Jellyfin Live TV plugin (`net10.0`) combining IPTV/XMLTV aggregation with 24/7 virtual linear channels.

## Features
- Native `ILiveTvService` provider with 100+ library-based virtual channel presets
- Music Video, Music, Audiobook, SUB/WAVE radio, and FreshRSS briefing channels
- Optional AI channel assistant and Home Assistant webhook integration
- Built-in web configuration UI (`Configuration/configPage.html`)

## Build
```bash
dotnet publish Jellyfin.Plugin.DirectCastTV/Jellyfin.Plugin.DirectCastTV.csproj -c Release -o out
```
Copy the compiled files from `out/` into your Jellyfin `config/plugins/DirectCastTV_1.22.0.0/` directory and restart Jellyfin.

> **Release note (`v1.22-fixed`):** `build.yaml` is aligned to `1.22.0.0` (matching `.csproj`) and includes the updated `Api/StreamController.cs`.

## Human–AI Collaboration & Credits

DirectCastTV is developed through a human-directed collaboration between its creator and AI development tools.

The project creator defines the plugin's purpose, feature requirements, integration priorities, expected behavior, and release direction; reviews implementation choices; tests and evaluates changes; and decides what is accepted. AI tools assist with software design, C# implementation, troubleshooting, research, test and build improvements, and documentation.

The project is therefore neither solely AI-generated nor solely AI-authored: its direction and acceptance decisions are led by the human creator, with AI serving as a development collaborator.
