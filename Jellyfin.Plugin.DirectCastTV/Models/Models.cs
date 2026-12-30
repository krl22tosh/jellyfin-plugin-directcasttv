using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.DirectCastTV.Models;

public class IptvSourceConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "My IPTV Provider";
    public bool Enabled { get; set; } = true;
    public string M3uUrl { get; set; } = string.Empty;
    public string XmlTvUrl { get; set; } = string.Empty;
    public int MaxConcurrentStreams { get; set; } = 1;
    public int ChannelNumberOffset { get; set; } = 0;
    public string GroupFilter { get; set; } = string.Empty;
    public bool UseRelayProxy { get; set; } = true;
}

public class VirtualChannelConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ChannelNumber { get; set; } = "1";
    public string Name { get; set; } = "24/7 Library Channel";
    public bool Enabled { get; set; } = true;
    public string LogoUrl { get; set; } = string.Empty;

    /// <summary>
    /// Auto (combines any populated filters below), Genre, Collection, Playlist, SeriesName, Tag, or RecentlyAdded.
    /// </summary>
    public string SourceType { get; set; } = "Auto";

    /// <summary>
    /// Jellyfin Collection (BoxSet) or Playlist name (case-insensitive exact or partial match).
    /// </summary>
    public string SourceName { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated genre filters (e.g. "Comedy,Sci-Fi").
    /// </summary>
    public string GenreFilter { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated series name or title keywords (e.g. "Simpsons,Futurama").
    /// </summary>
    public string KeywordFilter { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated Jellyfin tag filters.
    /// </summary>
    public string TagFilter { get; set; } = string.Empty;

    public string IncludeItemTypes { get; set; } = "Movie,Episode";
    public int? MinYear { get; set; }
    public int? MaxYear { get; set; }
    public int? EpisodeNumberFilter { get; set; }

    /// <summary>
    /// Shuffle, Sequential, Chronological, Chronolists, or DateCreatedDesc (newest additions first).
    /// </summary>
    public string SortOrder { get; set; } = "Shuffle";

    public bool ShuffleDeterministic { get; set; } = true;
    public int RandomSeed { get; set; } = 42;
    public string LogoColor { get; set; } = "#2563eb";
    public string IconType { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ChronolistsSlug { get; set; } = string.Empty;

    /// <summary>
    /// Optional time-of-day scheduling blocks (local server time).
    /// </summary>
    public List<ScheduleBlockConfig> ScheduleBlocks { get; set; } = new();
}

public sealed class ScheduleBlockConfig
{
    public string Name { get; set; } = "Block";
    public int StartHour { get; set; } = 6;
    public int EndHour { get; set; } = 12;
    public string GenreFilter { get; set; } = string.Empty;
    public string KeywordFilter { get; set; } = string.Empty;
    public string SourceType { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
}

public class ParsedM3uChannel
{
    public string ChannelId { get; set; } = string.Empty;
    public string TvgId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Number { get; set; } = string.Empty;
    public string GroupTitle { get; set; } = string.Empty;
    public string LogoUrl { get; set; } = string.Empty;
    public string StreamUrl { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public bool UseRelayProxy { get; set; } = true;
}

public class XmlTvProgram
{
    public string ChannelId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public string IconUrl { get; set; } = string.Empty;
}

public class VirtualScheduleSlot
{
    public Guid ItemId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Overview { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;
    public TimeSpan Duration { get; set; }
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public TimeSpan SeekOffset { get; set; }
    public bool IsMovie { get; set; }
    public bool IsAudioOnly { get; set; }
    public string? SeriesName { get; set; }
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }
    public string? Genre { get; set; }
    public string? ImageUrl { get; set; }
    public string? ImagePath { get; set; }
    public string? OfficialRating { get; set; }
    public int? ProductionYear { get; set; }
    public float? CommunityRating { get; set; }
    public DateTime? OriginalAirDate { get; set; }

    // Real per-file MediaStreams metadata (populated from Jellyfin ILibraryManager)
    public string? VideoCodec { get; set; }
    public int? VideoWidth { get; set; }
    public int? VideoHeight { get; set; }
    public int? VideoBitRate { get; set; }
    public bool IsInterlaced { get; set; }
    public string? AudioCodec { get; set; }
    public int? AudioChannels { get; set; }
    public int? AudioSampleRate { get; set; }
}

public sealed class ActiveRelayInfo
{
    public string ChannelId { get; set; } = string.Empty;
    public string ChannelName { get; set; } = string.Empty;
    public string ChannelNumber { get; set; } = string.Empty;
    public string ChannelType { get; set; } = string.Empty;
    public string? ProgramTitle { get; set; }
    public string? ProgramSeries { get; set; }
    public string? ProgramGenre { get; set; }
    public int ClientCount { get; set; }
    public DateTime StartedUtc { get; set; }
    public double TsOffsetSec { get; set; }
}

public sealed class GenreCountInfo
{
    public string Genre { get; set; } = string.Empty;
    public int Count { get; set; }
}

public sealed class SubwaveNowPlaying
{
    public string Title { get; set; } = "SUB/WAVE Live";
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public string Genre { get; set; } = string.Empty;
    public string DjName { get; set; } = string.Empty;
    public string ShowName { get; set; } = string.Empty;
    public string? CoverUrl { get; set; }
}

public sealed class FreshRssItem
{
    public string Title { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public DateTime PublishedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>One slide in an info-card deck (Morning Briefing).</summary>
public sealed class SlideCard
{
    public string Header { get; set; } = string.Empty;
    public List<string> Lines { get; set; } = new();
    // When ImageSlideUrl is set the slide renders that cached map image
    // (same fetch/cache path as Weather Station slides) instead of Lines.
    public string ImageSlideLabel { get; set; } = string.Empty;
    public string ImageSlideUrl { get; set; } = string.Empty;
    public int ImageCacheMinutes { get; set; } = 0;
    public string Footer { get; set; } = string.Empty;
    // 0 = deck default seconds.
    public int Seconds { get; set; } = 0;
}

public sealed class PwsReading
{
    public string StationName { get; set; } = "Local Weather";
    public string Temperature { get; set; } = "--";
    public string Humidity { get; set; } = "--";
    public string Wind { get; set; } = "--";
    public string Pressure { get; set; } = "--";
    public string Precip { get; set; } = "--";
    public string Condition { get; set; } = "Live Conditions";
    public DateTime ObservedUtc { get; set; } = DateTime.UtcNow;
    public List<string> ExtremeEvents { get; set; } = new();
}
