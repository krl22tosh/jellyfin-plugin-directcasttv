# DirectCastTV: Building More Than a Playlist in Jellyfin

DirectCastTV is a project to make Jellyfin feel more like a customizable television platform. Instead of treating Live TV as only a collection of external IPTV channels, the plugin can combine IPTV/XMLTV sources with virtual linear channels assembled from media already in a Jellyfin library.

The project README describes more than 100 library-based channel presets, music video and music channels, audiobook channels, SUB/WAVE radio, FreshRSS briefing channels, an optional AI channel assistant, a Home Assistant webhook integration, and a built-in web configuration page.

## Installing it

DirectCastTV is a native Jellyfin plugin targeting .NET 10. To build it from source, install the .NET 10 SDK, clone the GitHub repository, and publish the plugin:

```bash
git clone https://github.com/krl22tosh/jellyfin-plugin-directcasttv.git
cd jellyfin-plugin-directcasttv
dotnet publish Jellyfin.Plugin.DirectCastTV/Jellyfin.Plugin.DirectCastTV.csproj -c Release -o out
```

Copy the published output into a versioned DirectCastTV folder under the active Jellyfin configuration's plugins directory, then restart Jellyfin. The exact path depends on whether Jellyfin runs directly on Linux, Windows, or in Docker. Back up the existing plugin folder first and verify the Jellyfin server/API compatibility before installing.

After restart, open the Jellyfin Dashboard, find DirectCastTV in Plugins, and configure only the sources and optional integrations you want to use. Validate the channels and playback before expanding the lineup.

## A transparent note about how it was made

This project was created through a human-led, AI-assisted process. I set the idea, goals, feature priorities, and direction, and I tested the results, identified problems, and decided what to keep or change.

I used Claude, ChatGPT, and Google AI tools, all on their free tiers. I would often take an idea or answer from one system, bring it to another, compare the responses, challenge contradictions, and bounce the approaches back and forth. That cross-checking helped me refine requirements and work through implementation choices. The AI tools helped with research, design, code, debugging, and documentation, but they did not independently decide what the project should become. I directed the work and remain responsible for reviewing and maintaining it.

The goal is to be honest about the process: this is not a claim of solo hand-written code, and it is not a claim that an AI autonomously built and validated a finished product. It is a project developed by a person using several AI assistants as collaborators.

Source code and updates: https://github.com/krl22tosh/jellyfin-plugin-directcasttv
