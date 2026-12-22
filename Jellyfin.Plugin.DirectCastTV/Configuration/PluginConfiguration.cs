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

    public List<IptvSourceConfig> IptvSources { get; set; } = new();
    public List<VirtualChannelConfig> VirtualChannels { get; set; } = new();
}
