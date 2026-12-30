using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.DirectCastTV.Models;
using Jellyfin.Plugin.DirectCastTV.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Jellyfin.Plugin.DirectCastTV.Api;

[ApiController]
[Route("DirectCastTV")]
public class StreamController : ControllerBase
{
    private readonly IptvAggregatorService _iptvAggregator;
    private readonly VirtualScheduleService _virtualSchedule;
    private readonly StreamRelayManager _relayManager;
    private readonly ITaskManager _taskManager;
    private readonly AiChannelAssistantService _aiAssistant;
    private readonly ChronolistsOrderService _chronolistsOrder;
    private readonly HaWebhookService _haWebhook;
    private readonly SubwaveService _subwave;
    private readonly FreshRssService _freshRss;
    private readonly PwsWeatherService _pwsWeather;
    private readonly WeatherNarrationService _narration;
    private readonly MorningBriefingService _briefing;
    private readonly WorldMonitorService _worldMonitor;
    private readonly ILibraryManager _libraryManager;
    private readonly ISessionManager _sessionManager;

    public StreamController(
        IptvAggregatorService iptvAggregator,
        VirtualScheduleService virtualSchedule,
        StreamRelayManager relayManager,
        ITaskManager taskManager,
        AiChannelAssistantService aiAssistant,
        ChronolistsOrderService chronolistsOrder,
        HaWebhookService haWebhook,
        SubwaveService subwave,
        FreshRssService freshRss,
        PwsWeatherService pwsWeather,
        WeatherNarrationService narration,
        MorningBriefingService briefing,
        WorldMonitorService worldMonitor,
        ILibraryManager libraryManager,
        ISessionManager sessionManager)
    {
        _iptvAggregator = iptvAggregator;
        _virtualSchedule = virtualSchedule;
        _relayManager = relayManager;
        _taskManager = taskManager;
        _aiAssistant = aiAssistant;
        _chronolistsOrder = chronolistsOrder;
        _haWebhook = haWebhook;
        _subwave = subwave;
        _freshRss = freshRss;
        _pwsWeather = pwsWeather;
        _narration = narration;
        _briefing = briefing;
        _worldMonitor = worldMonitor;
        _libraryManager = libraryManager;
        _sessionManager = sessionManager;
    }

    [HttpGet("status")]
    [AllowAnonymous]
    public IActionResult GetStatus()
    {
        var config = Plugin.Instance?.Configuration;
        var primary = _relayManager.GetPrimaryActiveRelay();
        var activeRelays = _relayManager.GetActiveRelays();
        return Ok(new
        {
            plugin = "DirectCastTV",
            version = typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "1.22.0",
            nativeLiveTvProvider = true,
            zeroTranscodeMode = config?.ZeroTranscodeMode ?? true,
            singleActiveChannelOnly = config?.SingleActiveChannelOnly ?? true,
            activeIptvRelays = _relayManager.ActiveRelayCount,
            activeChannelId = primary?.ChannelId ?? _relayManager.ActiveChannelId,
            activeChannelName = primary?.ChannelName,
            activeChannelNumber = primary?.ChannelNumber,
            activeChannelType = primary?.ChannelType,
            activeProgramTitle = primary?.ProgramTitle,
            activeProgramSeries = primary?.ProgramSeries,
            activeProgramGenre = primary?.ProgramGenre,
            activeClientCount = _relayManager.ActiveClientCount,
            activeTsOffsetSec = primary?.TsOffsetSec ?? 0,
            chronolistsCachedCounts = _chronolistsOrder.GetAllCachedCounts(),
            activeRelays,
            lastGuideRefreshUtc = _haWebhook.LastGuideRefreshUtc ?? _iptvAggregator.LastRefreshUtc,
            lastChronolistsSyncUtc = _haWebhook.LastChronolistsSyncUtc ?? _chronolistsOrder.LastSyncUtc,
            lastError = _haWebhook.LastError,
            lastErrorUtc = _haWebhook.LastErrorUtc,
            iptvSources = config?.IptvSources.Count ?? 0,
            virtualChannels = config?.VirtualChannels.Count ?? 0
        });
    }

    [HttpGet("sessions")]
    [Authorize]
    public IActionResult GetActiveSessions()
    {
        var sessions = _sessionManager.Sessions
            .Where(s => s.SupportsRemoteControl)
            .Select(s => new { sessionId = s.Id, deviceName = s.DeviceName, client = s.Client })
            .ToList();
        return Ok(sessions);
    }

    [HttpGet("now-playing")]
    [AllowAnonymous]
    public IActionResult GetNowPlaying()
    {
        var primary = _relayManager.GetPrimaryActiveRelay();
        var activeRelays = _relayManager.GetActiveRelays();
        return Ok(new
        {
            isPlaying = primary != null,
            activeChannelId = primary?.ChannelId,
            activeChannelName = primary?.ChannelName,
            activeChannelNumber = primary?.ChannelNumber,
            activeChannelType = primary?.ChannelType,
            activeProgramTitle = primary?.ProgramTitle,
            activeProgramSeries = primary?.ProgramSeries,
            activeProgramGenre = primary?.ProgramGenre,
            activeClientCount = _relayManager.ActiveClientCount,
            activeRelays
        });
    }

    private sealed class ChannelSummary
    {
        public string Id { get; set; } = string.Empty;
        public string? JellyfinItemId { get; set; }
        public string Number { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string LogoUrl { get; set; } = string.Empty;
        public string StreamUrl { get; set; } = string.Empty;
    }

    private async Task<List<ChannelSummary>> BuildChannelSummariesAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        var baseUrl = (config?.ServerBaseUrl ?? "http://127.0.0.1:8096").TrimEnd('/');

        var jellyfinChannels = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.LiveTvChannel },
            Recursive = true
        });

        string? ResolveJellyfinId(string externalId, string number, string name)
        {
            var match = jellyfinChannels.FirstOrDefault(c =>
                    !string.IsNullOrWhiteSpace(c.ExternalId)
                    && string.Equals(c.ExternalId, externalId, StringComparison.OrdinalIgnoreCase))
                ?? jellyfinChannels.FirstOrDefault(c =>
                    c is LiveTvChannel lc
                    && !string.IsNullOrWhiteSpace(lc.Number)
                    && string.Equals(lc.Number, number, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? jellyfinChannels.FirstOrDefault(c =>
                    string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

            return match?.Id.ToString("N");
        }

        var list = new List<ChannelSummary>();
        if (config != null)
        {
            foreach (var vc in config.VirtualChannels.Where(v => v.Enabled))
            {
                var id = $"virtual_{vc.Id}";
                list.Add(new ChannelSummary
                {
                    Id = id,
                    JellyfinItemId = ResolveJellyfinId(id, vc.ChannelNumber, vc.Name),
                    Number = vc.ChannelNumber,
                    Name = vc.Name,
                    Type = "virtual",
                    LogoUrl = string.IsNullOrWhiteSpace(vc.LogoUrl) ? $"{baseUrl}/DirectCastTV/logo/{id}.svg" : vc.LogoUrl,
                    StreamUrl = $"{baseUrl}/DirectCastTV/stream/{Uri.EscapeDataString(id)}"
                });
            }
        }

        if (config?.SubwaveEnabled == true && !string.IsNullOrWhiteSpace(config.SubwaveBaseUrl))
        {
            var num = string.IsNullOrWhiteSpace(config.SubwaveChannelNumber) ? "350" : config.SubwaveChannelNumber;
            var name = string.IsNullOrWhiteSpace(config.SubwaveChannelName) ? "SUB/WAVE Radio" : config.SubwaveChannelName;
            list.Add(new ChannelSummary
            {
                Id = "subwave_radio",
                JellyfinItemId = ResolveJellyfinId("subwave_radio", num, name),
                Number = num,
                Name = name,
                Type = "external",
                LogoUrl = $"{baseUrl}/DirectCastTV/logo/subwave_radio.svg",
                StreamUrl = $"{baseUrl}/DirectCastTV/stream/subwave_radio"
            });
        }
        if (config?.FreshRssEnabled == true && !string.IsNullOrWhiteSpace(config.FreshRssBaseUrl))
        {
            var num = string.IsNullOrWhiteSpace(config.FreshRssChannelNumber) ? "351" : config.FreshRssChannelNumber;
            var name = string.IsNullOrWhiteSpace(config.FreshRssChannelName) ? "FreshRSS Briefing" : config.FreshRssChannelName;
            list.Add(new ChannelSummary
            {
                Id = "freshrss_briefing",
                JellyfinItemId = ResolveJellyfinId("freshrss_briefing", num, name),
                Number = num,
                Name = name,
                Type = "external",
                LogoUrl = $"{baseUrl}/DirectCastTV/logo/freshrss_briefing.svg",
                StreamUrl = $"{baseUrl}/DirectCastTV/stream/freshrss_briefing"
            });
        }
        if (config?.PwsEnabled == true && !string.IsNullOrWhiteSpace(config.PwsFeedUrl))
        {
            var num = string.IsNullOrWhiteSpace(config.PwsChannelNumber) ? "352" : config.PwsChannelNumber;
            var name = string.IsNullOrWhiteSpace(config.PwsChannelName) ? "Weather Station" : config.PwsChannelName;
            list.Add(new ChannelSummary
            {
                Id = "pws_weather",
                JellyfinItemId = ResolveJellyfinId("pws_weather", num, name),
                Number = num,
                Name = name,
                Type = "external",
                LogoUrl = $"{baseUrl}/DirectCastTV/logo/pws_weather.svg",
                StreamUrl = $"{baseUrl}/DirectCastTV/stream/pws_weather"
            });
        }
        if (config?.BriefingEnabled == true)
        {
            var num = string.IsNullOrWhiteSpace(config.BriefingChannelNumber) ? "903" : config.BriefingChannelNumber;
            var name = string.IsNullOrWhiteSpace(config.BriefingChannelName) ? "Morning Briefing" : config.BriefingChannelName;
            list.Add(new ChannelSummary
            {
                Id = "morning_briefing",
                JellyfinItemId = ResolveJellyfinId("morning_briefing", num, name),
                Number = num,
                Name = name,
                Type = "external",
                LogoUrl = $"{baseUrl}/DirectCastTV/logo/morning_briefing.svg",
                StreamUrl = $"{baseUrl}/DirectCastTV/stream/morning_briefing"
            });
        }

        if (config?.WorldMonitorEnabled == true)
        {
            var num = string.IsNullOrWhiteSpace(config.WorldMonitorChannelNumber) ? "904" : config.WorldMonitorChannelNumber;
            var name = string.IsNullOrWhiteSpace(config.WorldMonitorChannelName) ? "World Monitor" : config.WorldMonitorChannelName;
            list.Add(new ChannelSummary
            {
                Id = "world_monitor",
                JellyfinItemId = ResolveJellyfinId("world_monitor", num, name),
                Number = num,
                Name = name,
                Type = "external",
                LogoUrl = $"{baseUrl}/DirectCastTV/logo/world_monitor.svg",
                StreamUrl = $"{baseUrl}/DirectCastTV/stream/world_monitor"
            });
        }

        var iptvChannels = await _iptvAggregator.GetChannelsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var ch in iptvChannels)
        {
            list.Add(new ChannelSummary
            {
                Id = ch.ChannelId,
                JellyfinItemId = ResolveJellyfinId(ch.ChannelId, ch.Number, ch.Name),
                Number = ch.Number,
                Name = ch.Name,
                Type = "iptv",
                LogoUrl = string.IsNullOrWhiteSpace(ch.LogoUrl) ? $"{baseUrl}/DirectCastTV/logo/{ch.ChannelId}.svg" : ch.LogoUrl,
                StreamUrl = $"{baseUrl}/DirectCastTV/stream/{Uri.EscapeDataString(ch.ChannelId)}"
            });
        }

        return list;
    }

    [HttpGet("channels")]
    [AllowAnonymous]
    public async Task<IActionResult> GetChannels(CancellationToken cancellationToken)
    {
        var list = await BuildChannelSummariesAsync(cancellationToken).ConfigureAwait(false);
        return Ok(list.OrderBy(c => int.TryParse(c.Number, out var n) ? n : int.MaxValue).ThenBy(c => c.Name).Select(c => new
        {
            id = c.Id,
            jellyfinItemId = c.JellyfinItemId,
            number = c.Number,
            name = c.Name,
            type = c.Type,
            logoUrl = c.LogoUrl,
            streamUrl = c.StreamUrl
        }));
    }

    public sealed class TuneRequest
    {
        public string? ChannelId { get; set; }
        public string? ChannelNumber { get; set; }
        public string? ChannelName { get; set; }
        public string? DeviceName { get; set; }
        public string? SessionId { get; set; }
    }

    [HttpPost("tune")]
    [Authorize]
    public async Task<IActionResult> TuneChannel([FromBody] TuneRequest? request, CancellationToken cancellationToken)
    {
        if (request == null || (string.IsNullOrWhiteSpace(request.ChannelId)
            && string.IsNullOrWhiteSpace(request.ChannelNumber)
            && string.IsNullOrWhiteSpace(request.ChannelName)))
        {
            return BadRequest(new { error = "Provide channelId, channelNumber, or channelName." });
        }

        var channels = await BuildChannelSummariesAsync(cancellationToken).ConfigureAwait(false);
        ChannelSummary? target = null;

        if (!string.IsNullOrWhiteSpace(request.ChannelId))
        {
            target = channels.FirstOrDefault(c => string.Equals(c.Id, request.ChannelId, StringComparison.OrdinalIgnoreCase));
        }

        if (target == null && !string.IsNullOrWhiteSpace(request.ChannelNumber))
        {
            target = channels.FirstOrDefault(c => string.Equals(c.Number, request.ChannelNumber.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (target == null && !string.IsNullOrWhiteSpace(request.ChannelName))
        {
            target = channels.FirstOrDefault(c => string.Equals(c.Name, request.ChannelName.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? channels.FirstOrDefault(c => c.Name.Contains(request.ChannelName.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (target == null)
        {
            return NotFound(new { error = "Channel not found in DirectCastTV.", request.ChannelId, request.ChannelNumber, request.ChannelName });
        }

        if (string.IsNullOrWhiteSpace(target.JellyfinItemId) || !Guid.TryParse(target.JellyfinItemId, out var itemGuid))
        {
            return NotFound(new { error = $"Channel '{target.Name}' does not have a Jellyfin LiveTvChannel ID yet. Run Refresh Guide first.", channelId = target.Id });
        }

        var allSessions = _sessionManager.Sessions.ToList();
        SessionInfo? session = null;

        if (!string.IsNullOrWhiteSpace(request.SessionId))
        {
            session = allSessions.FirstOrDefault(s => string.Equals(s.Id, request.SessionId.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        else if (!string.IsNullOrWhiteSpace(request.DeviceName))
        {
            var dev = request.DeviceName.Trim();
            session = allSessions.FirstOrDefault(s =>
                s.SupportsRemoteControl
                && ((s.DeviceName != null && s.DeviceName.Contains(dev, StringComparison.OrdinalIgnoreCase))
                    || (s.Client != null && s.Client.Contains(dev, StringComparison.OrdinalIgnoreCase))));
        }
        else
        {
            session = allSessions.FirstOrDefault(s => s.SupportsRemoteControl);
        }

        if (session == null)
        {
            var available = allSessions
                .Where(s => s.SupportsRemoteControl)
                .Select(s => new { sessionId = s.Id, deviceName = s.DeviceName, client = s.Client })
                .ToList();

            return NotFound(new
            {
                error = $"No active Jellyfin session found matching '{request.SessionId ?? request.DeviceName ?? "any remote-controllable device"}'.",
                availableSessions = available
            });
        }

        await _sessionManager.SendPlayCommand(
            string.Empty,
            session.Id,
            new PlayRequest
            {
                ItemIds = new[] { itemGuid },
                PlayCommand = PlayCommand.PlayNow
            },
            cancellationToken).ConfigureAwait(false);

        return Ok(new
        {
            tuned = true,
            channelId = target.Id,
            jellyfinItemId = target.JellyfinItemId,
            sessionId = session.Id,
            deviceName = session.DeviceName,
            channelName = target.Name
        });
    }

    [HttpGet("playlist.m3u")]
    [AllowAnonymous]
    public async Task<IActionResult> GetPlaylistM3u(CancellationToken cancellationToken)
    {
        var channels = await BuildChannelSummariesAsync(cancellationToken).ConfigureAwait(false);
        var sb = new StringBuilder();
        sb.AppendLine("#EXTM3U");

        foreach (var ch in channels.OrderBy(c => int.TryParse(c.Number, out var n) ? n : int.MaxValue).ThenBy(c => c.Name))
        {
            var safeName = ch.Name.Replace(",", " ");
            sb.Append("#EXTINF:-1 ")
              .Append($"tvg-id=\"{ch.Id}\" ")
              .Append($"tvg-chno=\"{ch.Number}\" ")
              .Append($"tvg-name=\"{safeName}\" ")
              .Append($"tvg-logo=\"{ch.LogoUrl}\" ")
              .Append($"group-title=\"{(ch.Type == "virtual" ? "DirectCast Virtual" : "DirectCast IPTV")}\",")
              .AppendLine(safeName);
            sb.AppendLine(ch.StreamUrl);
        }

        return Content(sb.ToString(), "audio/x-mpegurl", Encoding.UTF8);
    }

    [HttpGet("guide.xml")]
    [AllowAnonymous]
    public async Task<IActionResult> GetGuideXml(CancellationToken cancellationToken)
    {
        var channels = await BuildChannelSummariesAsync(cancellationToken).ConfigureAwait(false);
        var nowUtc = DateTime.UtcNow;
        var endUtc = nowUtc.AddHours(24);
        var config = Plugin.Instance?.Configuration;

        var tv = new XElement("tv", new XAttribute("generator-info-name", "DirectCastTV"));

        foreach (var ch in channels)
        {
            tv.Add(new XElement("channel",
                new XAttribute("id", ch.Id),
                new XElement("display-name", ch.Name),
                new XElement("icon", new XAttribute("src", ch.LogoUrl))));
        }

        static string FormatXmlTvTime(DateTime utc) =>
            utc.ToString("yyyyMMddHHmmss +0000", CultureInfo.InvariantCulture);

        if (config != null)
        {
            foreach (var vc in config.VirtualChannels.Where(v => v.Enabled))
            {
                var id = $"virtual_{vc.Id}";
                var slots = _virtualSchedule.GetScheduleWindow(vc, nowUtc, endUtc);
                foreach (var s in slots)
                {
                    var title = s.IsMovie || string.IsNullOrWhiteSpace(s.SeriesName) ? s.Title : $"{s.SeriesName} - {s.Title}";
                    var prog = new XElement("programme",
                        new XAttribute("start", FormatXmlTvTime(s.StartUtc)),
                        new XAttribute("stop", FormatXmlTvTime(s.EndUtc)),
                        new XAttribute("channel", id),
                        new XElement("title", title),
                        new XElement("desc", s.Overview ?? string.Empty));
                    if (!string.IsNullOrWhiteSpace(s.Genre))
                    {
                        foreach (var g in s.Genre.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            prog.Add(new XElement("category", g));
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(s.ImageUrl))
                    {
                        prog.Add(new XElement("icon", new XAttribute("src", s.ImageUrl)));
                    }
                    if (!s.IsMovie && s.SeasonNumber.HasValue && s.EpisodeNumber.HasValue && s.SeasonNumber.Value > 0 && s.EpisodeNumber.Value > 0)
                    {
                        prog.Add(new XElement("episode-num",
                            new XAttribute("system", "xmltv_ns"),
                            $"{s.SeasonNumber.Value - 1}.{s.EpisodeNumber.Value - 1}."));
                    }
                    if (s.ProductionYear.HasValue)
                    {
                        prog.Add(new XElement("date", s.ProductionYear.Value.ToString(CultureInfo.InvariantCulture)));
                    }
                    if (!string.IsNullOrWhiteSpace(s.OfficialRating))
                    {
                        prog.Add(new XElement("rating", new XElement("value", s.OfficialRating)));
                    }
                    tv.Add(prog);
                }
            }
        }

        foreach (var ch in channels.Where(c => c.Type == "iptv"))
        {
            var programs = await _iptvAggregator.GetProgramsAsync(ch.Id, nowUtc, endUtc, cancellationToken).ConfigureAwait(false);
            foreach (var p in programs)
            {
                var prog = new XElement("programme",
                    new XAttribute("start", FormatXmlTvTime(p.StartUtc)),
                    new XAttribute("stop", FormatXmlTvTime(p.EndUtc)),
                    new XAttribute("channel", ch.Id),
                    new XElement("title", p.Title),
                    new XElement("desc", p.Description ?? string.Empty));
                if (!string.IsNullOrWhiteSpace(p.Category))
                {
                    prog.Add(new XElement("category", p.Category));
                }
                tv.Add(prog);
            }
        }

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), tv);
        return Content(doc.ToString(), "application/xml", Encoding.UTF8);
    }

    public sealed class StopRelaysRequest
    {
        public string? ChannelId { get; set; }
    }

    [HttpPost("relays/stop")]
    [Authorize]
    public IActionResult StopRelays([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] StopRelaysRequest? request)
    {
        var stopped = _relayManager.StopRelays(request?.ChannelId);
        return Ok(new
        {
            stopped,
            channelId = string.IsNullOrWhiteSpace(request?.ChannelId) ? "all" : request.ChannelId,
            activeIptvRelays = _relayManager.ActiveRelayCount,
            activeClientCount = _relayManager.ActiveClientCount
        });
    }

    [HttpGet("library-options")]
    [Authorize]
    public IActionResult GetLibraryOptions()
    {
        return Ok(new
        {
            collections = _virtualSchedule.GetAvailableCollections(),
            playlists = _virtualSchedule.GetAvailablePlaylists(),
            genres = _virtualSchedule.GetAvailableGenres()
        });
    }

    [HttpGet("presets")]
    [Authorize]
    public IActionResult GetPresets()
    {
        return Ok(DefaultChannels.BuildAll());
    }

    [HttpPost("refresh")]
    [Authorize]
    public async Task<IActionResult> RefreshNativeLiveTv(CancellationToken cancellationToken)
    {
        _virtualSchedule.ClearCache();
        await _iptvAggregator.ForceRefreshAsync(cancellationToken).ConfigureAwait(false);

        var guideTask = _taskManager.ScheduledTasks
            .FirstOrDefault(t => string.Equals(t.ScheduledTask.Key, "RefreshGuide", StringComparison.OrdinalIgnoreCase));

        if (guideTask != null)
        {
            _ = _taskManager.Execute(guideTask, new TaskOptions());
        }

        _haWebhook.RecordGuideRefresh();
        return Ok(new { refreshed = true, triggeredGuideTask = guideTask != null });
    }

    [HttpGet("logo/{channelId}.svg")]
    [AllowAnonymous]
    public IActionResult GetDefaultLogo([FromRoute] string channelId)
    {
        string number = "TV";
        string name = "Live Channel";
        string color = "#2563eb";
        string iconType = "tv";
        string subtitle = "DIRECTCAST 24/7";

        if (channelId.StartsWith("virtual_", StringComparison.Ordinal))
        {
            var vcId = channelId["virtual_".Length..];
            var vc = Plugin.Instance?.Configuration.VirtualChannels.FirstOrDefault(v => v.Id == vcId);
            if (vc != null)
            {
                number = vc.ChannelNumber;
                name = vc.Name;
                if (!string.IsNullOrWhiteSpace(vc.LogoColor)) color = vc.LogoColor;
                iconType = InferIconType(vc);
                subtitle = vc.IncludeItemTypes.Contains("MusicVideo", StringComparison.OrdinalIgnoreCase)
                    ? "MUSIC VIDEO 24/7"
                    : vc.IncludeItemTypes.Contains("AudioBook", StringComparison.OrdinalIgnoreCase)
                        ? "AUDIOBOOK 24/7"
                        : vc.IncludeItemTypes.Contains("Audio", StringComparison.OrdinalIgnoreCase)
                            ? "MUSIC RADIO 24/7"
                            : !string.IsNullOrWhiteSpace(vc.ChronolistsSlug)
                                ? "CHRONOLISTS ORDER"
                                : "DIRECTCAST 24/7";
            }
        }
        else if (string.Equals(channelId, "subwave_radio", StringComparison.Ordinal))
        {
            var cfg = Plugin.Instance?.Configuration;
            number = string.IsNullOrWhiteSpace(cfg?.SubwaveChannelNumber) ? "350" : cfg.SubwaveChannelNumber;
            name = string.IsNullOrWhiteSpace(cfg?.SubwaveChannelName) ? "SUB/WAVE Radio" : cfg.SubwaveChannelName;
            color = "#7c3aed";
            iconType = "radio";
            subtitle = "AI DJ INTERNET RADIO";
        }
        else if (string.Equals(channelId, "freshrss_briefing", StringComparison.Ordinal))
        {
            var cfg = Plugin.Instance?.Configuration;
            number = string.IsNullOrWhiteSpace(cfg?.FreshRssChannelNumber) ? "351" : cfg.FreshRssChannelNumber;
            name = string.IsNullOrWhiteSpace(cfg?.FreshRssChannelName) ? "FreshRSS Briefing" : cfg.FreshRssChannelName;
            color = "#ea580c";
            iconType = "rss";
            subtitle = "NEWS + MUSIC BRIEFING";
        }
        else if (string.Equals(channelId, "pws_weather", StringComparison.Ordinal))
        {
            var cfg = Plugin.Instance?.Configuration;
            number = string.IsNullOrWhiteSpace(cfg?.PwsChannelNumber) ? "352" : cfg.PwsChannelNumber;
            name = string.IsNullOrWhiteSpace(cfg?.PwsChannelName) ? "Weather Station" : cfg.PwsChannelName;
            color = "#0284c7";
            iconType = "cloud";
            subtitle = "PWS + NWS ALERTS";
        }
        else if (string.Equals(channelId, "morning_briefing", StringComparison.Ordinal))
        {
            var cfg = Plugin.Instance?.Configuration;
            number = string.IsNullOrWhiteSpace(cfg?.BriefingChannelNumber) ? "903" : cfg.BriefingChannelNumber;
            name = string.IsNullOrWhiteSpace(cfg?.BriefingChannelName) ? "Morning Briefing" : cfg.BriefingChannelName;
            color = "#d97706";
            iconType = "sun";
            subtitle = "CALENDAR + WEATHER + HOUSE";
        }
        else if (string.Equals(channelId, "world_monitor", StringComparison.Ordinal))
        {
            var cfg = Plugin.Instance?.Configuration;
            number = string.IsNullOrWhiteSpace(cfg?.WorldMonitorChannelNumber) ? "904" : cfg.WorldMonitorChannelNumber;
            name = string.IsNullOrWhiteSpace(cfg?.WorldMonitorChannelName) ? "World Monitor" : cfg.WorldMonitorChannelName;
            color = "#0e7490";
            iconType = "globe";
            subtitle = "WORLD EVENTS + HEADLINES";
        }
        else
        {
            var iptv = _iptvAggregator.TryGetChannel(channelId);
            if (iptv != null)
            {
                number = iptv.Number;
                name = iptv.Name;
                color = "#0f766e";
                subtitle = "LIVE IPTV";
            }
        }

        var safeName = name.Length > 22 ? name[..20].TrimEnd() + "…" : name;
        var encColor = WebUtility.HtmlEncode(color);
        var encNum = WebUtility.HtmlEncode(number);
        var encName = WebUtility.HtmlEncode(safeName);
        var encSub = WebUtility.HtmlEncode(subtitle);
        var glyph = GetSvgGlyph(iconType);

        var svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 320 180\" width=\"320\" height=\"180\">"
            + $"<defs><linearGradient id=\"bg\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"1\">"
            + $"<stop offset=\"0%\" stop-color=\"#0f172a\"/>"
            + $"<stop offset=\"100%\" stop-color=\"{encColor}\"/>"
            + $"</linearGradient></defs>"
            + $"<rect width=\"320\" height=\"180\" rx=\"18\" fill=\"url(#bg)\"/>"
            + $"<g transform=\"translate(248,18)\" opacity=\"0.9\">{glyph}</g>"
            + $"<rect x=\"18\" y=\"18\" width=\"70\" height=\"38\" rx=\"10\" fill=\"rgba(255,255,255,0.18)\"/>"
            + $"<text x=\"53\" y=\"44\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"22\" font-weight=\"700\" fill=\"#ffffff\" text-anchor=\"middle\">{encNum}</text>"
            + $"<text x=\"20\" y=\"122\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"24\" font-weight=\"700\" fill=\"#ffffff\">{encName}</text>"
            + $"<text x=\"20\" y=\"150\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"12\" font-weight=\"600\" letter-spacing=\"1\" fill=\"rgba(255,255,255,0.78)\">{encSub}</text>"
            + $"</svg>";

        return Content(svg, "image/svg+xml", Encoding.UTF8);
    }

    private static string InferIconType(VirtualChannelConfig vc)
    {
        if (!string.IsNullOrWhiteSpace(vc.IconType)) return vc.IconType.Trim().ToLowerInvariant();
        if (vc.IncludeItemTypes.Contains("MusicVideo", StringComparison.OrdinalIgnoreCase)) return "music";
        if (vc.IncludeItemTypes.Contains("AudioBook", StringComparison.OrdinalIgnoreCase)) return "book";
        if (vc.IncludeItemTypes.Contains("Audio", StringComparison.OrdinalIgnoreCase)) return "headphones";
        var n = (vc.Name + " " + vc.GenreFilter).ToLowerInvariant();
        if (n.Contains("horror") || n.Contains("crime") || n.Contains("resident evil") || n.Contains("virus")) return "skull";
        if (n.Contains("sci-fi") || n.Contains("sci fi") || n.Contains("space") || n.Contains("alien") || n.Contains("star wars")) return "rocket";
        if (n.Contains("comedy") || n.Contains("sitcom") || n.Contains("simpsons") || n.Contains("family guy")) return "sparkles";
        if (n.Contains("romance") || n.Contains("family")) return "heart";
        if (n.Contains("sport")) return "trophy";
        if (n.Contains("doc") || n.Contains("nature") || n.Contains("history")) return "globe";
        if (n.Contains("movie") || n.Contains("cinema") || n.Contains("vault")) return "film";
        return "tv";
    }

    private static string GetSvgGlyph(string iconType) => iconType switch
    {
        "film" => "<rect x=\"4\" y=\"8\" width=\"44\" height=\"36\" rx=\"6\" fill=\"rgba(255,255,255,0.18)\" stroke=\"#fff\" stroke-width=\"2.5\"/><circle cx=\"14\" cy=\"17\" r=\"2.5\" fill=\"#fff\"/><circle cx=\"38\" cy=\"17\" r=\"2.5\" fill=\"#fff\"/><circle cx=\"14\" cy=\"35\" r=\"2.5\" fill=\"#fff\"/><circle cx=\"38\" cy=\"35\" r=\"2.5\" fill=\"#fff\"/><polygon points=\"22,20 34,26 22,32\" fill=\"#fff\"/>",
        "music" => "<path d=\"M18 36V14l22-5v22\" fill=\"none\" stroke=\"#fff\" stroke-width=\"3\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/><circle cx=\"13\" cy=\"36\" r=\"5\" fill=\"#fff\"/><circle cx=\"35\" cy=\"31\" r=\"5\" fill=\"#fff\"/>",
        "headphones" => "<path d=\"M10 30v-6a16 16 0 0 1 32 0v6\" fill=\"none\" stroke=\"#fff\" stroke-width=\"3\" stroke-linecap=\"round\"/><rect x=\"8\" y=\"28\" width=\"8\" height=\"14\" rx=\"3\" fill=\"#fff\"/><rect x=\"36\" y=\"28\" width=\"8\" height=\"14\" rx=\"3\" fill=\"#fff\"/>",
        "book" => "<path d=\"M8 12h14a4 4 0 0 1 4 4v26a4 4 0 0 0-4-3H8zM44 12H30a4 4 0 0 0-4 4v26a4 4 0 0 1 4-3h14z\" fill=\"rgba(255,255,255,0.18)\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linejoin=\"round\"/>",
        "radio" => "<circle cx=\"26\" cy=\"26\" r=\"5\" fill=\"#fff\"/><path d=\"M17 17a13 13 0 0 0 0 18M35 17a13 13 0 0 1 0 18M11 11a21 21 0 0 0 0 30M41 11a21 21 0 0 1 0 30\" fill=\"none\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linecap=\"round\"/>",
        "rss" => "<circle cx=\"12\" cy=\"40\" r=\"4\" fill=\"#fff\"/><path d=\"M8 26a18 18 0 0 1 18 18M8 14a30 30 0 0 1 30 30\" fill=\"none\" stroke=\"#fff\" stroke-width=\"3\" stroke-linecap=\"round\"/>",
        "cloud" => "<path d=\"M16 38h22a9 9 0 0 0 1-18 12 12 0 0 0-23-3 10 10 0 0 0 0 21z\" fill=\"rgba(255,255,255,0.22)\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linejoin=\"round\"/>",
        "rocket" => "<path d=\"M26 6c8 6 12 16 12 24l-6 6-6-4-6 4-6-6c0-8 4-18 12-24z\" fill=\"rgba(255,255,255,0.2)\" stroke=\"#fff\" stroke-width=\"2.5\"/><circle cx=\"26\" cy=\"20\" r=\"3.5\" fill=\"#fff\"/>",
        "skull" => "<path d=\"M12 26a14 14 0 1 1 28 0c0 6-3 10-7 12v4H19v-4c-4-2-7-6-7-12z\" fill=\"rgba(255,255,255,0.2)\" stroke=\"#fff\" stroke-width=\"2.5\"/><circle cx=\"21\" cy=\"25\" r=\"3\" fill=\"#fff\"/><circle cx=\"31\" cy=\"25\" r=\"3\" fill=\"#fff\"/>",
        "heart" => "<path d=\"M26 42L10 26a10 10 0 0 1 14-14l2 2 2-2a10 10 0 0 1 14 14z\" fill=\"rgba(255,255,255,0.22)\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linejoin=\"round\"/>",
        "globe" => "<circle cx=\"26\" cy=\"26\" r=\"16\" fill=\"rgba(255,255,255,0.16)\" stroke=\"#fff\" stroke-width=\"2.5\"/><ellipse cx=\"26\" cy=\"26\" rx=\"7\" ry=\"16\" fill=\"none\" stroke=\"#fff\" stroke-width=\"2\"/><line x1=\"10\" y1=\"26\" x2=\"42\" y2=\"26\" stroke=\"#fff\" stroke-width=\"2\"/>",
        "sparkles" => "<path d=\"M26 6l4 14 14 4-14 4-4 14-4-14-14-4 14-4z\" fill=\"rgba(255,255,255,0.22)\" stroke=\"#fff\" stroke-width=\"2\" stroke-linejoin=\"round\"/>",
        "shield" => "<path d=\"M26 6l16 6v12c0 10-7 17-16 20-9-3-16-10-16-20V12z\" fill=\"rgba(255,255,255,0.2)\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linejoin=\"round\"/>",
        "trophy" => "<path d=\"M16 10h20v12a10 10 0 0 1-20 0zM26 32v8M18 42h16\" fill=\"none\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linecap=\"round\"/>",
        "moon" => "<path d=\"M33 8a17 17 0 1 0 11 29A14 14 0 0 1 33 8z\" fill=\"rgba(255,255,255,0.22)\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linejoin=\"round\"/>",
        "sun" => "<circle cx=\"26\" cy=\"26\" r=\"9\" fill=\"rgba(255,255,255,0.25)\" stroke=\"#fff\" stroke-width=\"2.5\"/><path d=\"M26 6v6M26 40v6M6 26h6M40 26h6M12 12l4 4M36 36l4 4M40 12l-4 4M16 36l-4 4\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linecap=\"round\"/>",
        "mic" => "<rect x=\"20\" y=\"8\" width=\"12\" height=\"22\" rx=\"6\" fill=\"rgba(255,255,255,0.22)\" stroke=\"#fff\" stroke-width=\"2.5\"/><path d=\"M14 24a12 12 0 0 0 24 0M26 36v7M20 43h12\" fill=\"none\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linecap=\"round\"/>",
        "compass" => "<circle cx=\"26\" cy=\"26\" r=\"16\" fill=\"rgba(255,255,255,0.16)\" stroke=\"#fff\" stroke-width=\"2.5\"/><polygon points=\"26,14 31,26 26,38 21,26\" fill=\"#fff\"/>",
        "flame" => "<path d=\"M26 6c6 8 13 13 13 23a13 13 0 0 1-26 0c0-6 4-11 7-14 0 5 4 7 4 7s2-7 2-16z\" fill=\"rgba(255,255,255,0.22)\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linejoin=\"round\"/>",
        "award" => "<circle cx=\"26\" cy=\"20\" r=\"11\" fill=\"rgba(255,255,255,0.22)\" stroke=\"#fff\" stroke-width=\"2.5\"/><path d=\"M20 30l-3 14 9-5 9 5-3-14\" fill=\"none\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linejoin=\"round\"/>",
        _ => "<rect x=\"6\" y=\"11\" width=\"40\" height=\"28\" rx=\"5\" fill=\"rgba(255,255,255,0.18)\" stroke=\"#fff\" stroke-width=\"2.5\"/><line x1=\"18\" y1=\"43\" x2=\"34\" y2=\"43\" stroke=\"#fff\" stroke-width=\"2.5\" stroke-linecap=\"round\"/><polygon points=\"22,19 33,25 22,31\" fill=\"#fff\"/>"
    };

    [HttpGet("stream/{channelId}")]
    [AllowAnonymous]
    public async Task StreamChannel([FromRoute] string channelId, [FromQuery] string? deviceId, CancellationToken cancellationToken)
    {
        if (channelId.StartsWith("virtual_", StringComparison.Ordinal))
        {
            var vcId = channelId["virtual_".Length..];
            var vc = Plugin.Instance?.Configuration.VirtualChannels.FirstOrDefault(v => v.Id == vcId && v.Enabled);
            if (vc == null)
            {
                Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var initialSlot = _virtualSchedule.GetCurrentSlot(vc);
            if (initialSlot == null)
            {
                Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            Response.ContentType = "video/mp2t";
            Response.Headers["Cache-Control"] = "no-store";
            await _relayManager.StreamVirtualChannelAsync(
                initialSlot,
                atUtc => _virtualSchedule.GetCurrentSlot(vc, atUtc),
                Response.Body,
                cancellationToken,
                channelId,
                vc.Name,
                vc.ChannelNumber,
                deviceId ?? Request.Headers["X-Device-Id"].FirstOrDefault()).ConfigureAwait(false);
            return;
        }

        var deviceKey = deviceId ?? Request.Headers["X-Device-Id"].FirstOrDefault();
        var cfg = Plugin.Instance?.Configuration;
        if (channelId == "subwave_radio" && cfg?.SubwaveEnabled == true)
        {
            var audio = _subwave.GetStreamUrl();
            if (string.IsNullOrWhiteSpace(audio))
            {
                Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            var track = await _subwave.GetNowPlayingAsync(cancellationToken).ConfigureAwait(false);
            var label = track == null ? "SUB/WAVE Live" : $"{track.Artist} - {track.Title}";
            Response.ContentType = "video/mp2t";
            Response.Headers["Cache-Control"] = "no-store";
            await _relayManager.StreamAudioUrlWithVisualAsync(audio, channelId, cfg.SubwaveChannelName,
                cfg.SubwaveChannelNumber, label, Response.Body, cancellationToken, deviceKey).ConfigureAwait(false);
            return;
        }
        if (channelId == "freshrss_briefing" && cfg?.FreshRssEnabled == true)
        {
            var stories = await _freshRss.GetHeadlinesAsync(cancellationToken).ConfigureAwait(false);
            var lines = stories.Count == 0 ? new[] { "No headlines available. Check the FreshRSS feed." }
                : stories.Take(8).Select(x => x.Title).ToArray();
            Response.ContentType = "video/mp2t";
            Response.Headers["Cache-Control"] = "no-store";
            await _relayManager.StreamInfoCardAsync(channelId, cfg.FreshRssChannelName,
                cfg.FreshRssChannelNumber, "FreshRSS Briefing", lines, "#182b42",
                Response.Body, cancellationToken, deviceKey,
                () => _virtualSchedule.GetNextBackgroundAudioPath()).ConfigureAwait(false);
            return;
        }
        if (channelId == "morning_briefing" && cfg?.BriefingEnabled == true)
        {
            Response.ContentType = "video/mp2t";
            Response.Headers["Cache-Control"] = "no-store";
            await _relayManager.StreamSlideDeckAsync(channelId, cfg.BriefingChannelName,
                cfg.BriefingChannelNumber, "Morning Briefing", "#1c1917",
                Response.Body, cancellationToken, deviceKey,
                ct => _briefing.BuildDeckAsync(ct),
                cfg.BriefingSlideSeconds).ConfigureAwait(false);
            return;
        }
        if (channelId == "world_monitor" && cfg?.WorldMonitorEnabled == true)
        {
            Response.ContentType = "video/mp2t";
            Response.Headers["Cache-Control"] = "no-store";
            await _relayManager.StreamSlideDeckAsync(channelId, cfg.WorldMonitorChannelName,
                cfg.WorldMonitorChannelNumber, "World Monitor", "#082f3a",
                Response.Body, cancellationToken, deviceKey,
                ct => _worldMonitor.BuildDeckAsync(ct),
                cfg.WorldMonitorSlideSeconds).ConfigureAwait(false);
            return;
        }
        if (channelId == "pws_weather" && cfg?.PwsEnabled == true)
        {
            var weather = await _pwsWeather.GetReadingAsync(cancellationToken).ConfigureAwait(false);
            var narration = await _narration.GetNarrationAsync(weather, cancellationToken).ConfigureAwait(false);
            var lines = weather == null ? new List<string> { "Weather data unavailable. Check the configured feed." }
                : BuildPwsCardLines(weather, narration.Lines);
            Response.ContentType = "video/mp2t";
            Response.Headers["Cache-Control"] = "no-store";
            if (cfg.PwsMapSlides != null && cfg.PwsMapSlides.Any(s => !string.IsNullOrWhiteSpace(s.Url)))
            {
                await _relayManager.StreamWeatherSlidesAsync(channelId, cfg.PwsChannelName,
                    cfg.PwsChannelNumber, "Weather Station", lines, "#123c56",
                    Response.Body, cancellationToken, deviceKey,
                    async ct =>
                    {
                        var fresh = await _pwsWeather.GetReadingAsync(ct).ConfigureAwait(false);
                        if (fresh == null) return lines;
                        var freshNarration = await _narration.GetNarrationAsync(fresh, ct).ConfigureAwait(false);
                        return BuildPwsCardLines(fresh, freshNarration.Lines);
                    },
                    async ct =>
                    {
                        var fresh = await _pwsWeather.GetReadingAsync(ct).ConfigureAwait(false);
                        var freshNarration = await _narration.GetNarrationAsync(fresh, ct).ConfigureAwait(false);
                        return freshNarration.Lines.FirstOrDefault();
                    }).ConfigureAwait(false);
            }
            else
            {
                await _relayManager.StreamInfoCardAsync(channelId, cfg.PwsChannelName,
                    cfg.PwsChannelNumber, "Weather Station", lines, "#123c56",
                    Response.Body, cancellationToken, deviceKey).ConfigureAwait(false);
            }
            return;
        }

        var iptv = _iptvAggregator.TryGetChannel(channelId);
        if (iptv == null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (!_relayManager.TryCanOpenIptvStream(iptv))
        {
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await Response.WriteAsync("MaxConcurrentStreams reached for this IPTV source.", cancellationToken).ConfigureAwait(false);
            return;
        }

        Response.ContentType = "video/mp2t";
        Response.Headers["Cache-Control"] = "no-store";
        var currentProgram = _iptvAggregator.GetCurrentProgram(channelId);
        try
        {
            await _relayManager.StreamIptvAsync(iptv, Response.Body, cancellationToken, currentProgram).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex) when (!Response.HasStarted)
        {
            Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await Response.WriteAsync(ex.Message, cancellationToken).ConfigureAwait(false);
        }
    }

    public sealed class AiChannelPromptRequest
    {
        public string Prompt { get; set; } = string.Empty;
        public string ChannelNumber { get; set; } = "100";
    }

    [HttpPost("ai-channel")]
    [Authorize]
    public async Task<IActionResult> GenerateAiChannel([FromBody] AiChannelPromptRequest request, CancellationToken cancellationToken)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Prompt))
        {
            return BadRequest(new { error = "Prompt is required." });
        }

        try
        {
            var ch = await _aiAssistant.GenerateChannelAsync(
                request.Prompt,
                string.IsNullOrWhiteSpace(request.ChannelNumber) ? "100" : request.ChannelNumber,
                cancellationToken).ConfigureAwait(false);
            return Ok(ch);
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("ai-test")]
    [Authorize]
    public async Task<IActionResult> TestAiConnection(CancellationToken cancellationToken)
    {
        var result = await _aiAssistant.TestConnectionAsync(cancellationToken).ConfigureAwait(false);
        return Ok(result);
    }

    [HttpGet("chronolists-presets")]
    [Authorize]
    public IActionResult GetChronolistsPresets()
    {
        return Ok(ChronolistsChannels.BuildAll());
    }

    [HttpPost("chronolists-add-presets")]
    [Authorize]
    public IActionResult AddChronolistsPresets()
    {
        var plugin = Plugin.Instance;
        if (plugin == null)
        {
            return BadRequest(new { error = "Plugin instance unavailable." });
        }

        var presets = ChronolistsChannels.BuildAll();
        int added = 0;
        int updated = 0;
        foreach (var channel in presets)
        {
            var index = plugin.Configuration.VirtualChannels.FindIndex(existing =>
                string.Equals(existing.Id, channel.Id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(existing.Name, channel.Name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                plugin.Configuration.VirtualChannels.Add(channel);
                added++;
            }
            else
            {
                plugin.Configuration.VirtualChannels[index] = channel;
                updated++;
            }
        }

        if (added > 0 || updated > 0)
        {
            plugin.SaveConfiguration();
            _virtualSchedule.ClearCache();
        }

        return Ok(new { added, updated, totalPresets = presets.Count });
    }

    [HttpPost("chronolists-sync")]
    [Authorize]
    public async Task<IActionResult> SyncChronolistsWatchOrder(CancellationToken cancellationToken)
    {
        var counts = await _chronolistsOrder.SyncAllAsync(cancellationToken).ConfigureAwait(false);
        return Ok(new { synced = counts });
    }


    private static List<string> BuildPwsCardLines(PwsReading wx, IReadOnlyList<string>? narrationLines = null)
    {
        var lines = new List<string>
        {
            $"Condition: {wx.Condition}  |  Temp: {wx.Temperature}",
            $"Humidity: {wx.Humidity}  |  Wind: {wx.Wind}",
            $"Pressure: {wx.Pressure}  |  Rain: {wx.Precip}"
        };

        var hasNarration = narrationLines != null && narrationLines.Count > 0;
        if (hasNarration)
        {
            lines.AddRange(narrationLines!.Take(2));
        }

        if (wx.ExtremeEvents != null && wx.ExtremeEvents.Count > 0)
        {
            lines.Add("EXTREME WEATHER ALERTS (NWS):");
            foreach (var ev in wx.ExtremeEvents.Take(hasNarration ? 2 : 3))
            {
                lines.Add($"ALERT: {ev}");
            }
        }
        else if (!hasNarration)
        {
            lines.Add("No active Extreme/Severe NWS alerts.");
        }

        if (!hasNarration)
        {
            lines.Add($"Updated: {wx.ObservedUtc.ToLocalTime():h:mm tt}");
        }
        return lines.Take(8).ToList();
    }

    /// <summary>
    /// Current weather narration script (Hermes/LiteLLM, cached). Weather
    /// text only, so anonymous like /status; a cron curl here keeps the
    /// cache warm. Refresh is TTL- and lock-bounded in the service.
    /// </summary>
    [HttpGet("narration")]
    [AllowAnonymous]
    public async Task<IActionResult> GetNarration(CancellationToken cancellationToken)
    {
        var weather = await _pwsWeather.GetReadingAsync(cancellationToken).ConfigureAwait(false);
        var narration = await _narration.GetNarrationAsync(weather, cancellationToken).ConfigureAwait(false);
        return Ok(new
        {
            text = narration.Text,
            lines = narration.Lines,
            source = narration.Source,
            model = narration.Model,
            generatedUtc = narration.GeneratedUtc
        });
    }

    [HttpPost("narration/refresh")]
    [Authorize]
    public async Task<IActionResult> RefreshNarration(CancellationToken cancellationToken)
    {
        var weather = await _pwsWeather.GetReadingAsync(cancellationToken).ConfigureAwait(false);
        var narration = await _narration.GetNarrationAsync(weather, cancellationToken, forceRefresh: true).ConfigureAwait(false);
        return Ok(new
        {
            text = narration.Text,
            lines = narration.Lines,
            source = narration.Source,
            model = narration.Model,
            generatedUtc = narration.GeneratedUtc
        });
    }

    /// <summary>Morning Briefing deck preview as JSON. Authorized: it can
    /// contain calendar titles and house status.</summary>
    [HttpGet("briefing")]
    [Authorize]
    public async Task<IActionResult> GetBriefing(CancellationToken cancellationToken)
    {
        var deck = await _briefing.BuildDeckAsync(cancellationToken).ConfigureAwait(false);
        return Ok(new
        {
            generatedLocal = DateTime.Now,
            slides = deck.Select(s => new
            {
                header = s.Header,
                lines = s.Lines,
                imageSlideUrl = s.ImageSlideUrl,
                footer = s.Footer
            })
        });
    }

    /// <summary>WorldMonitor deck preview as JSON. Authorized: it reflects
    /// the configured feed/key state, even though headlines are public.</summary>
    [HttpGet("worldmonitor")]
    [Authorize]
    public async Task<IActionResult> GetWorldMonitor(CancellationToken cancellationToken)
    {
        var deck = await _worldMonitor.BuildDeckAsync(cancellationToken).ConfigureAwait(false);
        return Ok(new
        {
            generatedLocal = DateTime.Now,
            slides = deck.Select(s => new
            {
                header = s.Header,
                lines = s.Lines,
                imageSlideUrl = s.ImageSlideUrl,
                footer = s.Footer
            })
        });
    }

    [HttpGet("top-genres")]
    [Authorize]
    public IActionResult GetTopGenres([FromQuery] int limit = 10)
    {
        return Ok(new
        {
            musicVideo = _virtualSchedule.GetTopGenres(new[] { BaseItemKind.MusicVideo }, limit),
            music = _virtualSchedule.GetTopGenres(new[] { BaseItemKind.Audio }, limit)
        });
    }

    [HttpPost("generate-genre-channels")]
    [Authorize]
    public IActionResult GenerateTopGenreChannels([FromQuery] int limit = 10)
    {
        var plugin = Plugin.Instance;
        if (plugin == null)
        {
            return BadRequest(new { error = "Plugin instance unavailable." });
        }

        var generated = _virtualSchedule.BuildTopGenreChannels(limit);
        int added = 0;
        int updated = 0;
        foreach (var ch in generated)
        {
            var index = plugin.Configuration.VirtualChannels.FindIndex(existing =>
                string.Equals(existing.Id, ch.Id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(existing.Name, ch.Name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                plugin.Configuration.VirtualChannels.Add(ch);
                added++;
            }
            else
            {
                plugin.Configuration.VirtualChannels[index] = ch;
                updated++;
            }
        }

        if (added > 0 || updated > 0)
        {
            plugin.SaveConfiguration();
            _virtualSchedule.ClearCache();
        }

        return Ok(new
        {
            added,
            updated,
            totalGenerated = generated.Count,
            channels = generated
        });
    }

    [HttpGet("expanded-presets")]
    [Authorize]
    public IActionResult GetExpandedPresets()
    {
        return Ok(ExpandedLibraryChannels.BuildAll());
    }

    [HttpPost("add-expanded-presets")]
    [Authorize]
    public IActionResult AddExpandedPresets()
    {
        var plugin = Plugin.Instance;
        if (plugin == null)
        {
            return BadRequest(new { error = "Plugin instance unavailable." });
        }

        var presets = ExpandedLibraryChannels.BuildAll();
        int added = 0;
        int updated = 0;
        foreach (var ch in presets)
        {
            var index = plugin.Configuration.VirtualChannels.FindIndex(existing =>
                string.Equals(existing.Id, ch.Id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(existing.Name, ch.Name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                plugin.Configuration.VirtualChannels.Add(ch);
                added++;
            }
            else
            {
                plugin.Configuration.VirtualChannels[index] = ch;
                updated++;
            }
        }

        if (added > 0 || updated > 0)
        {
            plugin.SaveConfiguration();
            _virtualSchedule.ClearCache();
        }

        return Ok(new { added, updated, totalPresets = presets.Count });
    }
}
