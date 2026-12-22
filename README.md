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

## Documentation

- [Installation and operations](INSTALLATION.md)
- [Project story / article draft](docs/WORDPRESS-POST-DRAFT.md)

## Human–AI Collaboration & Credits

This is a human-directed project developed with AI assistance. I set the goals, priorities, design direction and acceptance decisions, and I review and test the work.

I used Claude, ChatGPT, and Google AI tools, all on their free tiers. I regularly bounced ideas, proposed implementations, and answers between the assistants: I would ask one system for an approach, take it to another for critique or alternatives, compare disagreements, and iterate. This informal cross-review process helped me explore options and catch issues, but it does not guarantee correctness.

The AI tools assisted with research, architecture, implementation, troubleshooting, test ideas, and documentation. The project direction and final decisions remained mine. This is not a claim of solo hand-written development, nor a claim that AI autonomously designed, validated, or shipped the project.

