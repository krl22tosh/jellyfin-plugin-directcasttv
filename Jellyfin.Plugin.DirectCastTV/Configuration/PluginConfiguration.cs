using System.Collections.Generic;
using Jellyfin.Plugin.DirectCastTV.Models;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.DirectCastTV.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    public string ServerBaseUrl { get; set; } = "http://127.0.0.1:8096";
    public bool ZeroTranscodeMode { get; set; } = true;
    public bool AllowTranscodeFallback { get; set; } = false;
    public bool EnableStreamMultiplexing { get; set; } = true;
    public bool SingleActiveChannelOnly { get; set; } = false;
    public bool PerDeviceChannelLock { get; set; } = false;
    public bool NormalizeMixedCodecsWithQsv { get; set; } = true;
    public int NormalizeWidth { get; set; } = 1280;
    public int NormalizeHeight { get; set; } = 720;
    public int NormalizeVideoBitrateKbps { get; set; } = 4500;
    public string UserAgent { get; set; } = "DirectCastTV (Jellyfin)";
    public string FfmpegPath { get; set; } = "/usr/lib/jellyfin-ffmpeg/ffmpeg";

    // AI Assistant (LiteLLM or Ollama OpenAI-compatible endpoint)
    public bool AiEnabled { get; set; } = false;
    public string AiProvider { get; set; } = "Ollama";
    public string AiEndpointUrl { get; set; } = "http://127.0.0.1:11434";
    public string AiApiKey { get; set; } = string.Empty;
    public string AiModel { get; set; } = "llama3.2";

    // Home Assistant Outbound Webhook (optional)
    public bool HaWebhookEnabled { get; set; } = false;
    public string HaWebhookUrl { get; set; } = string.Empty;

    // SUB/WAVE Open-Source Internet Radio (perminder-klair/subwave)
    public bool SubwaveEnabled { get; set; } = false;
    public string SubwaveBaseUrl { get; set; } = string.Empty;
    public string SubwaveChannelNumber { get; set; } = "350";
    public string SubwaveChannelName { get; set; } = "SUB/WAVE Radio";

    // FreshRSS Live News Briefing Channel
    public bool FreshRssEnabled { get; set; } = false;
    public string FreshRssBaseUrl { get; set; } = string.Empty;
    public string FreshRssUser { get; set; } = string.Empty;
    public string FreshRssApiPassword { get; set; } = string.Empty;
    public string FreshRssChannelNumber { get; set; } = "351";
    public string FreshRssChannelName { get; set; } = "FreshRSS Briefing";

    // Personal Weather Station (PWS) Channel
    public bool PwsEnabled { get; set; } = false;
    public string PwsFeedUrl { get; set; } = string.Empty;
    public string PwsStationName { get; set; } = "Local Weather";
    public string PwsChannelNumber { get; set; } = "352";
    public string PwsChannelName { get; set; } = "Weather Station";
    // NWS alert area filter (state code, e.g. "CA"). Empty = nationwide (legacy).
    public string PwsAlertArea { get; set; } = "CA";
    // Seconds per weather map slide (per-slide Seconds overrides when > 0).
    public int PwsSlideSeconds { get; set; } = 12;
    // Live weather / space-weather map slides rotated after the conditions card.
    // All defaults are free public sources, no API key. Empty list = legacy info card only.
    // Bumped when the default slide set grows; older saved configs merge in new defaults.
    public int PwsMapSlidesVersion { get; set; } = 2;
    public List<PwsMapSlideConfig> PwsMapSlides { get; set; } = DefaultPwsMapSlides();

    public static List<PwsMapSlideConfig> DefaultPwsMapSlides() => new()
    {
        // Weather
        new() { Label = "Bay Area Radar (KMUX)", Url = "https://radar.weather.gov/ridge/standard/KMUX_loop.gif", CacheMinutes = 4 },
        new() { Label = "Lightning - GOES GLM West", Url = "https://cdn.star.nesdis.noaa.gov/GOES18/GLM/SECTOR/wus/EXTENT3/1000x1000.jpg", CacheMinutes = 9 },
        new() { Label = "GOES-18 West Satellite", Url = "https://cdn.star.nesdis.noaa.gov/GOES18/ABI/SECTOR/wus/GEOCOLOR/1000x1000.jpg", CacheMinutes = 9 },
        new() { Label = "GOES Infrared Cloud Tops", Url = "https://cdn.star.nesdis.noaa.gov/GOES18/ABI/SECTOR/wus/13/1000x1000.jpg", CacheMinutes = 9 },
        new() { Label = "GOES Water Vapor", Url = "https://cdn.star.nesdis.noaa.gov/GOES18/ABI/SECTOR/wus/08/1000x1000.jpg", CacheMinutes = 9 },
        new() { Label = "US Radar (CONUS)", Url = "https://radar.weather.gov/ridge/standard/CONUS_loop.gif", CacheMinutes = 4 },
        new() { Label = "Rain Forecast 7-Day (QPF)", Url = "https://www.wpc.ncep.noaa.gov/qpf/p168i.gif", CacheMinutes = 360 },
        new() { Label = "Severe Outlook Day 1 (SPC)", Url = "https://www.spc.noaa.gov/products/outlook/day1otlk.png", CacheMinutes = 180 },
        new() { Label = "Sea Surface Temps / El Nino", Url = "https://www.ospo.noaa.gov/data/sst/contour/global.cf.gif", CacheMinutes = 720 },
        // Earth
        new() { Label = "Fire + Smoke (NOAA HMS)", Url = "https://www.ospo.noaa.gov/data/land/fire/currenthms.jpg", CacheMinutes = 180 },
        new() { Label = "US Drought Monitor", Url = "https://droughtmonitor.unl.edu/data/png/current/current_usdm.png", CacheMinutes = 1440 },
        new() { Label = "Earthquakes Near Bay Area (USGS)", Url = "card:quakes", CacheMinutes = 15 },
        // Space / sky
        new() { Label = "Aurora Forecast (SWPC)", Url = "https://services.swpc.noaa.gov/images/aurora-forecast-northern-hemisphere.jpg", CacheMinutes = 25 },
        new() { Label = "Solar Wind (ACE 24h)", Url = "https://services.swpc.noaa.gov/images/ace-mag-swepam-24-hour.gif", CacheMinutes = 30 },
        new() { Label = "Geomagnetic Activity (SWPC)", Url = "https://services.swpc.noaa.gov/images/geospace/geospace_3_day.png", CacheMinutes = 60 },
        new() { Label = "Sun Now - SDO 304A", Url = "https://sdo.gsfc.nasa.gov/assets/img/latest/latest_1024_0304.jpg", CacheMinutes = 12 },
        new() { Label = "ISS Position Now", Url = "card:iss", CacheMinutes = 5 },
        new() { Label = "Day / Night Terminator", Url = "https://www.timeanddate.com/scripts/sunmap.php?iso={utc}", CacheMinutes = 30 },
        new() { Label = "Moon Phase Tonight", Url = "card:moon", CacheMinutes = 360 },
        new() { Label = "GOES-18 Full Disk", Url = "https://cdn.star.nesdis.noaa.gov/GOES18/ABI/FD/GEOCOLOR/1808x1808.jpg", CacheMinutes = 9 }
    };

    // Morning Briefing Channel (calendar + weather + house status slides).
    // Default 903: 900 Weather, 901 FreshRSS, 902 SUB/WAVE on Karl's guide.
    public bool BriefingEnabled { get; set; } = true;
    public string BriefingChannelNumber { get; set; } = "903";
    public string BriefingChannelName { get; set; } = "Morning Briefing";
    public int BriefingSlideSeconds { get; set; } = 12;
    // Secret iCal (ICS) URL, e.g. Google Calendar "Secret address in iCal
    // format". Entered in plugin settings only; never commit a real value.
    public string BriefingCalendarIcsUrl { get; set; } = string.Empty;
    // Home Assistant house status (long-lived access token, settings only).
    public string BriefingHaBaseUrl { get; set; } = string.Empty;
    public string BriefingHaToken { get; set; } = string.Empty;
    // Optional comma-separated entity_ids; empty = auto summary.
    public string BriefingHaEntities { get; set; } = string.Empty;
    public bool BriefingIncludeWeatherMaps { get; set; } = true;

    // Weather narration scripts (Hermes free-model route via LiteLLM).
    // Endpoint/key empty = reuse AiEndpointUrl/AiApiKey above. Point the
    // endpoint at the Hermes API server (http://host:8642/v1) if reachable,
    // or leave empty to use LiteLLM with Hermes' default free model.
    public bool NarrationEnabled { get; set; } = true;
    public string NarrationEndpointUrl { get; set; } = string.Empty;
    public string NarrationModel { get; set; } = "gemini-flash-lite-latest";
    public string NarrationApiKey { get; set; } = string.Empty;
    public string NarrationLocation { get; set; } = "Concord, California";
    public int NarrationCacheMinutes { get; set; } = 180;

    // WorldMonitor Channel (koala73/worldmonitor world events/headlines).
    // Default 904: 900 Weather, 901 FreshRSS, 902 SUB/WAVE, 903 Briefing.
    // Default OFF and no URL: enabling is an explicit opt-in, nothing
    // changes on upgrade. Base URL is a self-hosted instance
    // (http://host:3000) or the hosted service; the plugin calls
    // {base}/api/news/v1/list-feed-digest. API key (hosted/operator key)
    // is settings-only, sent as X-WorldMonitor-Key, never committed.
    public bool WorldMonitorEnabled { get; set; } = false;
    public string WorldMonitorChannelNumber { get; set; } = "904";
    public string WorldMonitorChannelName { get; set; } = "World Monitor";
    public int WorldMonitorSlideSeconds { get; set; } = 15;
    public string WorldMonitorBaseUrl { get; set; } = string.Empty;
    public string WorldMonitorApiKey { get; set; } = string.Empty;
    public string WorldMonitorVariant { get; set; } = "full";
    public string WorldMonitorLang { get; set; } = "en";
    // Comma-separated digest categories; blank = whole digest, preferred
    // categories first. Each named category is one small bucket fetch.
    public string WorldMonitorCategories { get; set; } = string.Empty;
    public int WorldMonitorCacheMinutes { get; set; } = 15;
    // Optional map image (screenshot service / static map URL). WorldMonitor
    // has no screenshot API; blank = no map slide.
    public string WorldMonitorMapImageUrl { get; set; } = string.Empty;
    // Hermes narration for this channel (also gated by NarrationEnabled).
    public bool WorldMonitorNarrationEnabled { get; set; } = true;

    public List<IptvSourceConfig> IptvSources { get; set; } = new();
    public List<VirtualChannelConfig> VirtualChannels { get; set; } = new();
}

public class PwsMapSlideConfig
{
    public string Label { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    // 0 = use PluginConfiguration.PwsSlideSeconds.
    public int Seconds { get; set; } = 0;
    // Image cache TTL in minutes; 0 = infer from source host.
    public int CacheMinutes { get; set; } = 0;
}
