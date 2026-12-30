using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DirectCastTV.Services;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DirectCastTV.LiveTv;

public class DirectCastLiveTvService : ILiveTvService
{
    private readonly IptvAggregatorService _iptvAggregator;
    private readonly VirtualScheduleService _virtualSchedule;
    private readonly SubwaveService _subwave;
    private readonly FreshRssService _freshRss;
    private readonly PwsWeatherService _pwsWeather;
    private readonly WeatherNarrationService _narration;
    private readonly WorldMonitorService _worldMonitor;
    private readonly ILogger<DirectCastLiveTvService> _logger;

    public DirectCastLiveTvService(
        IptvAggregatorService iptvAggregator,
        VirtualScheduleService virtualSchedule,
        SubwaveService subwave,
        FreshRssService freshRss,
        PwsWeatherService pwsWeather,
        WeatherNarrationService narration,
        WorldMonitorService worldMonitor,
        ILogger<DirectCastLiveTvService> logger)
    {
        _iptvAggregator = iptvAggregator;
        _virtualSchedule = virtualSchedule;
        _subwave = subwave;
        _freshRss = freshRss;
        _pwsWeather = pwsWeather;
        _narration = narration;
        _worldMonitor = worldMonitor;
        _logger = logger;
    }

    public string Name => "DirectCastTV";

    public string HomePageUrl => "https://jellyfin.org";

    public async Task<IEnumerable<ChannelInfo>> GetChannelsAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        var baseUrl = (config?.ServerBaseUrl ?? "http://127.0.0.1:8096").TrimEnd('/');
        var channels = new List<ChannelInfo>();

        var iptv = await _iptvAggregator.GetChannelsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var ch in iptv)
        {
            var logo = string.IsNullOrWhiteSpace(ch.LogoUrl)
                ? $"{baseUrl}/DirectCastTV/logo/{Uri.EscapeDataString(ch.ChannelId)}.svg"
                : ch.LogoUrl;

            channels.Add(new ChannelInfo
            {
                Id = ch.ChannelId,
                Name = ch.Name,
                Number = ch.Number,
                ImageUrl = logo,
                ChannelType = ChannelType.TV
            });
        }

        var vChannels = config?.VirtualChannels ?? new();
        foreach (var vc in vChannels.Where(v => v.Enabled))
        {
            var logo = string.IsNullOrWhiteSpace(vc.LogoUrl)
                ? $"{baseUrl}/DirectCastTV/logo/virtual_{Uri.EscapeDataString(vc.Id)}.svg"
                : vc.LogoUrl;

            channels.Add(new ChannelInfo
            {
                Id = $"virtual_{vc.Id}",
                Name = vc.Name,
                Number = vc.ChannelNumber,
                ImageUrl = logo,
                ChannelType = ChannelType.TV
            });
        }

        if (config?.SubwaveEnabled == true && !string.IsNullOrWhiteSpace(config.SubwaveBaseUrl))
        {
            channels.Add(new ChannelInfo
            {
                Id = "subwave_radio",
                Name = string.IsNullOrWhiteSpace(config.SubwaveChannelName) ? "SUB/WAVE Radio" : config.SubwaveChannelName,
                Number = string.IsNullOrWhiteSpace(config.SubwaveChannelNumber) ? "350" : config.SubwaveChannelNumber,
                ImageUrl = $"{baseUrl}/DirectCastTV/logo/subwave_radio.svg",
                ChannelType = ChannelType.TV
            });
        }

        if (config?.FreshRssEnabled == true && !string.IsNullOrWhiteSpace(config.FreshRssBaseUrl))
        {
            channels.Add(new ChannelInfo
            {
                Id = "freshrss_briefing",
                Name = string.IsNullOrWhiteSpace(config.FreshRssChannelName) ? "FreshRSS Briefing" : config.FreshRssChannelName,
                Number = string.IsNullOrWhiteSpace(config.FreshRssChannelNumber) ? "351" : config.FreshRssChannelNumber,
                ImageUrl = $"{baseUrl}/DirectCastTV/logo/freshrss_briefing.svg",
                ChannelType = ChannelType.TV
            });
        }

        if (config?.PwsEnabled == true && !string.IsNullOrWhiteSpace(config.PwsFeedUrl))
        {
            channels.Add(new ChannelInfo
            {
                Id = "pws_weather",
                Name = string.IsNullOrWhiteSpace(config.PwsChannelName) ? "Weather Station" : config.PwsChannelName,
                Number = string.IsNullOrWhiteSpace(config.PwsChannelNumber) ? "352" : config.PwsChannelNumber,
                ImageUrl = $"{baseUrl}/DirectCastTV/logo/pws_weather.svg",
                ChannelType = ChannelType.TV
            });
        }

        if (config?.BriefingEnabled == true)
        {
            channels.Add(new ChannelInfo
            {
                Id = "morning_briefing",
                Name = string.IsNullOrWhiteSpace(config.BriefingChannelName) ? "Morning Briefing" : config.BriefingChannelName,
                Number = string.IsNullOrWhiteSpace(config.BriefingChannelNumber) ? "903" : config.BriefingChannelNumber,
                ImageUrl = $"{baseUrl}/DirectCastTV/logo/morning_briefing.svg",
                ChannelType = ChannelType.TV
            });
        }

        if (config?.WorldMonitorEnabled == true)
        {
            channels.Add(new ChannelInfo
            {
                Id = "world_monitor",
                Name = string.IsNullOrWhiteSpace(config.WorldMonitorChannelName) ? "World Monitor" : config.WorldMonitorChannelName,
                Number = string.IsNullOrWhiteSpace(config.WorldMonitorChannelNumber) ? "904" : config.WorldMonitorChannelNumber,
                ImageUrl = $"{baseUrl}/DirectCastTV/logo/world_monitor.svg",
                ChannelType = ChannelType.TV
            });
        }

        _logger.LogInformation("DirectCastTV: Exposed {Count} channels directly to Jellyfin Live TV", channels.Count);
        return channels;
    }

    public async Task<IEnumerable<ProgramInfo>> GetProgramsAsync(
        string channelId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        CancellationToken cancellationToken)
    {
        if (string.Equals(channelId, "subwave_radio", StringComparison.Ordinal))
        {
            var np = await _subwave.GetNowPlayingAsync(cancellationToken).ConfigureAwait(false);
            var title = np == null ? "SUB/WAVE Live" : (string.IsNullOrWhiteSpace(np.Artist) ? np.Title : $"{np.Artist} - {np.Title}");
            var overview = np == null ? "Personal AI DJ Internet Radio" : string.Join(" · ", new[] { np.ShowName, np.DjName, np.Album }.Where(s => !string.IsNullOrWhiteSpace(s)));
            return new[]
            {
                new ProgramInfo
                {
                    Id = $"subwave_radio_{startDateUtc.Ticks}",
                    ChannelId = channelId,
                    Name = title,
                    Overview = overview,
                    StartDate = startDateUtc,
                    EndDate = endDateUtc,
                    ImageUrl = np?.CoverUrl,
                    HasImage = !string.IsNullOrWhiteSpace(np?.CoverUrl),
                    Genres = new List<string> { np?.Genre ?? "Radio" }
                }
            };
        }

        if (string.Equals(channelId, "freshrss_briefing", StringComparison.Ordinal))
        {
            var items = await _freshRss.GetHeadlinesAsync(cancellationToken).ConfigureAwait(false);
            var overview = items.Count > 0
                ? string.Join("\n", items.Take(6).Select(i => $"• {i.Title}"))
                : "Live headlines from your FreshRSS feeds.";
            return new[]
            {
                new ProgramInfo
                {
                    Id = $"freshrss_briefing_{startDateUtc.Ticks}",
                    ChannelId = channelId,
                    Name = items.FirstOrDefault()?.Title ?? "FreshRSS News Briefing",
                    Overview = overview,
                    StartDate = startDateUtc,
                    EndDate = endDateUtc,
                    Genres = new List<string> { "News" }
                }
            };
        }

        if (string.Equals(channelId, "pws_weather", StringComparison.Ordinal))
        {
            var wx = await _pwsWeather.GetReadingAsync(cancellationToken).ConfigureAwait(false);
            var overview = wx == null
                ? "Live conditions from your Personal Weather Station."
                : $"{wx.StationName}: {wx.Temperature}, Humidity {wx.Humidity}, Wind {wx.Wind}, Pressure {wx.Pressure}, Rain {wx.Precip}" + (wx.ExtremeEvents.Count > 0 ? "\nExtreme Alerts: " + string.Join(" | ", wx.ExtremeEvents.Take(3)) : string.Empty);
            return new[]
            {
                new ProgramInfo
                {
                    Id = $"pws_weather_{startDateUtc.Ticks}",
                    ChannelId = channelId,
                    Name = wx == null ? "Local Weather" : $"{wx.StationName} — {wx.Temperature}",
                    Overview = overview,
                    StartDate = startDateUtc,
                    EndDate = endDateUtc,
                    Genres = new List<string> { "Weather" }
                }
            };
        }

        if (string.Equals(channelId, "morning_briefing", StringComparison.Ordinal))
        {
            // Guide-safe: cached narration only, no calendar/house details
            // and no model call during guide refresh.
            var cached = _narration.TryGetCached();
            var wx = await _pwsWeather.GetReadingAsync(cancellationToken).ConfigureAwait(false);
            var overview = cached?.Text
                ?? (wx == null
                    ? "Calendar, weather, and house status slides."
                    : $"{wx.StationName}: {wx.Temperature}, Humidity {wx.Humidity}, Wind {wx.Wind}. Calendar and house status slides follow.");
            return new[]
            {
                new ProgramInfo
                {
                    Id = $"morning_briefing_{startDateUtc.Ticks}",
                    ChannelId = channelId,
                    Name = $"Morning Briefing — {DateTime.Now:ddd MMM d}",
                    Overview = overview,
                    StartDate = startDateUtc,
                    EndDate = endDateUtc,
                    Genres = new List<string> { "News", "Weather" }
                }
            };
        }

        if (string.Equals(channelId, "world_monitor", StringComparison.Ordinal))
        {
            // Guide-safe: cached headline only, no fetch during guide refresh.
            var top = _worldMonitor.TryGetCachedTopHeadline();
            return new[]
            {
                new ProgramInfo
                {
                    Id = $"world_monitor_{startDateUtc.Ticks}",
                    ChannelId = channelId,
                    Name = $"World Monitor — {DateTime.Now:ddd MMM d}",
                    Overview = top ?? "World events, maps, and headlines from WorldMonitor.",
                    StartDate = startDateUtc,
                    EndDate = endDateUtc,
                    Genres = new List<string> { "News" }
                }
            };
        }

        if (channelId.StartsWith("virtual_", StringComparison.Ordinal))
        {
            var vcId = channelId["virtual_".Length..];
            var vc = Plugin.Instance?.Configuration.VirtualChannels.FirstOrDefault(v => v.Id == vcId);
            if (vc == null)
            {
                return Array.Empty<ProgramInfo>();
            }

            var slots = _virtualSchedule.GetScheduleWindow(vc, startDateUtc, endDateUtc);
            return slots.Select(s => new ProgramInfo
            {
                Id = $"{channelId}_{s.StartUtc.Ticks}",
                ChannelId = channelId,
                Name = s.IsMovie || string.IsNullOrWhiteSpace(s.SeriesName) ? s.Title : s.SeriesName,
                EpisodeTitle = s.IsMovie ? null : s.Title,
                Overview = string.IsNullOrWhiteSpace(s.Overview) ? vc.Description : s.Overview,
                StartDate = s.StartUtc,
                EndDate = s.EndUtc,
                IsMovie = s.IsMovie,
                IsSeries = !s.IsMovie && !s.IsAudioOnly,
                SeasonNumber = s.SeasonNumber,
                EpisodeNumber = s.EpisodeNumber,
                ImageUrl = s.ImageUrl,
                HasImage = !string.IsNullOrWhiteSpace(s.ImageUrl),
                Genres = string.IsNullOrWhiteSpace(s.Genre)
                    ? new List<string>()
                    : s.Genre.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                OfficialRating = s.OfficialRating,
                ProductionYear = s.ProductionYear,
                CommunityRating = s.CommunityRating,
                OriginalAirDate = s.OriginalAirDate
            }).ToList();
        }

        var epg = await _iptvAggregator.GetProgramsAsync(channelId, startDateUtc, endDateUtc, cancellationToken).ConfigureAwait(false);
        return epg.Select(p => new ProgramInfo
        {
            Id = $"{channelId}_{p.StartUtc.Ticks}",
            ChannelId = channelId,
            Name = p.Title,
            Overview = p.Description,
            StartDate = p.StartUtc,
            EndDate = p.EndUtc,
            ImageUrl = string.IsNullOrWhiteSpace(p.IconUrl) ? null : p.IconUrl
        }).ToList();
    }

    public Task<MediaSourceInfo> GetChannelStream(string channelId, string streamId, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        var baseUrl = (config?.ServerBaseUrl ?? "http://127.0.0.1:8096").TrimEnd('/');
        var zeroTranscode = config?.ZeroTranscodeMode ?? true;
        var allowTranscode = !zeroTranscode || (config?.AllowTranscodeFallback ?? false);

        var isSpecial = channelId is "subwave_radio" or "freshrss_briefing" or "pws_weather" or "morning_briefing" or "world_monitor";
        string targetUrl;
        Models.VirtualScheduleSlot? activeSlot = null;
        if (isSpecial)
        {
            targetUrl = $"{baseUrl}/DirectCastTV/stream/{Uri.EscapeDataString(channelId)}";
        }
        else if (channelId.StartsWith("virtual_", StringComparison.Ordinal))
        {
            targetUrl = $"{baseUrl}/DirectCastTV/stream/{Uri.EscapeDataString(channelId)}";
            var vcId = channelId["virtual_".Length..];
            var vc = config?.VirtualChannels.FirstOrDefault(v => v.Id == vcId);
            if (vc != null)
            {
                activeSlot = _virtualSchedule.GetCurrentSlot(vc);
            }
        }
        else
        {
            var iptv = _iptvAggregator.TryGetChannel(channelId);
            if (iptv != null && (!iptv.UseRelayProxy || !(config?.EnableStreamMultiplexing ?? true)))
            {
                targetUrl = iptv.StreamUrl;
            }
            else
            {
                targetUrl = $"{baseUrl}/DirectCastTV/stream/{Uri.EscapeDataString(channelId)}";
            }
        }

        var isHls = targetUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)
            || targetUrl.Contains("jmp2.uk", StringComparison.OrdinalIgnoreCase);

        var useNormalizedH264 = isSpecial
            || (activeSlot?.IsAudioOnly == true)
            || (channelId.StartsWith("virtual_", StringComparison.Ordinal)
                && (config?.NormalizeMixedCodecsWithQsv ?? true)
                && HardwareProbe.IsIntelQsvAvailable);

        var videoStream = useNormalizedH264
            ? new MediaStream
            {
                Type = MediaStreamType.Video,
                Codec = "h264",
                IsInterlaced = false,
                Width = config?.NormalizeWidth ?? 1280,
                Height = config?.NormalizeHeight ?? 720,
                BitRate = (config?.NormalizeVideoBitrateKbps ?? 4500) * 1000,
                Index = -1
            }
            : new MediaStream
            {
                Type = MediaStreamType.Video,
                Codec = string.IsNullOrWhiteSpace(activeSlot?.VideoCodec) ? "h264" : activeSlot.VideoCodec,
                IsInterlaced = activeSlot?.IsInterlaced ?? false,
                Width = activeSlot?.VideoWidth ?? 1920,
                Height = activeSlot?.VideoHeight ?? 1080,
                BitRate = activeSlot?.VideoBitRate ?? 6000000,
                Index = -1
            };

        var audioStream = useNormalizedH264
            ? new MediaStream
            {
                Type = MediaStreamType.Audio,
                Codec = "aac",
                Channels = 2,
                SampleRate = 48000,
                IsDefault = true,
                Index = -1
            }
            : new MediaStream
            {
                Type = MediaStreamType.Audio,
                Codec = string.IsNullOrWhiteSpace(activeSlot?.AudioCodec) ? "aac" : activeSlot.AudioCodec,
                Channels = activeSlot?.AudioChannels ?? 2,
                SampleRate = activeSlot?.AudioSampleRate ?? 48000,
                IsDefault = true,
                Index = -1
            };

        var source = new MediaSourceInfo
        {
            Id = streamId ?? channelId,
            Path = targetUrl,
            Protocol = MediaProtocol.Http,
            Container = isHls ? "hls" : "mpegts",
            IsInfiniteStream = true,
            IsRemote = true,
            SupportsDirectPlay = true,
            SupportsDirectStream = true,
            SupportsTranscoding = allowTranscode,
            SupportsProbing = false,
            RequiresOpening = true,
            RequiresClosing = true,
            IgnoreDts = true,
            GenPtsInput = true,
            AnalyzeDurationMs = 3000,
            MediaStreams = new List<MediaStream> { videoStream, audioStream }
        };

        return Task.FromResult(source);
    }

    public async Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
    {
        var source = await GetChannelStream(channelId, channelId, cancellationToken).ConfigureAwait(false);
        return new List<MediaSourceInfo> { source };
    }

    public Task CloseLiveStream(string id, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task ResetTuner(string id, CancellationToken cancellationToken) =>
        _iptvAggregator.ForceRefreshAsync(cancellationToken);

    public Task<IEnumerable<TimerInfo>> GetTimersAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IEnumerable<TimerInfo>>(Array.Empty<TimerInfo>());

    public Task<IEnumerable<SeriesTimerInfo>> GetSeriesTimersAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IEnumerable<SeriesTimerInfo>>(Array.Empty<SeriesTimerInfo>());

    public Task<SeriesTimerInfo> GetNewTimerDefaultsAsync(CancellationToken cancellationToken, ProgramInfo? program = null) =>
        Task.FromResult(new SeriesTimerInfo());

    public Task CreateTimerAsync(TimerInfo info, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task UpdateTimerAsync(TimerInfo updatedTimer, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task CancelTimerAsync(string timerId, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task CreateSeriesTimerAsync(SeriesTimerInfo info, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task UpdateSeriesTimerAsync(SeriesTimerInfo info, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task CancelSeriesTimerAsync(string timerId, CancellationToken cancellationToken) => Task.CompletedTask;
}
