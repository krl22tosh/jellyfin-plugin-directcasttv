using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.DirectCastTV.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.DirectCastTV.Services;

public class VirtualScheduleService
{
    private readonly ILibraryManager _libraryManager;
    private readonly ChronolistsOrderService _chronolistsOrder;
    private readonly ConcurrentDictionary<string, (DateTime CachedUtc, IReadOnlyList<BaseItem> Items)> _channelCache = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);

    public void ClearCache() => _channelCache.Clear();

    public VirtualScheduleService(ILibraryManager libraryManager, ChronolistsOrderService chronolistsOrder)
    {
        _libraryManager = libraryManager;
        _chronolistsOrder = chronolistsOrder;
    }

    public IReadOnlyList<string> GetAvailableCollections()
    {
        return _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.BoxSet },
            Recursive = true
        })
        .Select(i => i.Name)
        .Where(n => !string.IsNullOrWhiteSpace(n))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(n => n)
        .ToList();
    }

    public IReadOnlyList<string> GetAvailablePlaylists()
    {
        return _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Playlist },
            Recursive = true
        })
        .Select(i => i.Name)
        .Where(n => !string.IsNullOrWhiteSpace(n))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(n => n)
        .ToList();
    }

    public IReadOnlyList<string> GetAvailableGenres()
    {
        return _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.MusicVideo, BaseItemKind.Audio, BaseItemKind.AudioBook },
            Recursive = true
        })
        .SelectMany(i => i.Genres ?? Array.Empty<string>())
        .Where(g => !string.IsNullOrWhiteSpace(g))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(g => g)
        .ToList();
    }

    private int _bgAudioIdx;
    private IReadOnlyList<string>? _bgAudioCache;
    private DateTime _bgAudioCacheUtc = DateTime.MinValue;

    public string? GetNextBackgroundAudioPath()
    {
        if (_bgAudioCache == null || DateTime.UtcNow - _bgAudioCacheUtc > CacheTtl)
        {
            var tracks = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { BaseItemKind.Audio },
                IsVirtualItem = false,
                Recursive = true
            })
            .Where(i => i.RunTimeTicks.HasValue && i.RunTimeTicks.Value >= TimeSpan.FromSeconds(15).Ticks && !string.IsNullOrWhiteSpace(i.Path) && File.Exists(i.Path))
            .Select(i => i.Path!)
            .OrderBy(_ => Random.Shared.Next())
            .ToList();

            _bgAudioCache = tracks;
            _bgAudioCacheUtc = DateTime.UtcNow;
            _bgAudioIdx = 0;
        }

        var list = _bgAudioCache;
        if (list == null || list.Count == 0)
        {
            return null;
        }

        var idx = System.Threading.Interlocked.Increment(ref _bgAudioIdx) - 1;
        return list[Math.Abs(idx) % list.Count];
    }

    public IReadOnlyList<GenreCountInfo> GetTopGenres(BaseItemKind[] itemTypes, int limit = 10)
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = itemTypes,
            IsVirtualItem = false,
            Recursive = true
        });

        return items
            .SelectMany(i => (i.Genres ?? Array.Empty<string>()).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(g => g.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(grp => new GenreCountInfo { Genre = grp.Key, Count = grp.Count() })
            .OrderByDescending(g => g.Count)
            .ThenBy(g => g.Genre, StringComparer.OrdinalIgnoreCase)
            .Take(Math.Clamp(limit, 1, 50))
            .ToList();
    }

    public IReadOnlyList<VirtualChannelConfig> BuildTopGenreChannels(int limit = 10)
    {
        var channels = new List<VirtualChannelConfig>();
        var musicGenres = GetTopGenres(new[] { BaseItemKind.Audio }, limit);
        var mvGenres = GetTopGenres(new[] { BaseItemKind.MusicVideo }, limit);

        // Some Jellyfin libraries do not expose MusicVideo genre metadata even when
        // MusicVideo items exist. Reuse the library's top audio genres as station
        // filters so the requested MV slots are still created and can populate
        // whenever the corresponding music videos carry matching genre tags.
        if (mvGenres.Count == 0)
        {
            mvGenres = musicGenres;
        }

        int mvNum = 818;
        foreach (var g in mvGenres)
        {
            channels.Add(new VirtualChannelConfig
            {
                Id = $"mv_genre_{Slugify(g.Genre)}",
                ChannelNumber = mvNum.ToString(),
                Name = $"MV: {g.Genre}",
                Enabled = true,
                SourceType = "Genre",
                GenreFilter = g.Genre,
                IncludeItemTypes = "MusicVideo",
                SortOrder = "Shuffle",
                ShuffleDeterministic = true,
                RandomSeed = 300 + mvNum,
                LogoColor = "#db2777",
                IconType = "music",
                Description = $"24/7 {g.Genre} music videos from your Jellyfin Music Video library ({g.Count} videos)."
            });
            mvNum++;
        }

        int musicNum = 828;
        foreach (var g in musicGenres)
        {
            channels.Add(new VirtualChannelConfig
            {
                Id = $"music_genre_{Slugify(g.Genre)}",
                ChannelNumber = musicNum.ToString(),
                Name = $"Music: {g.Genre}",
                Enabled = true,
                SourceType = "Genre",
                GenreFilter = g.Genre,
                IncludeItemTypes = "Audio",
                SortOrder = "Shuffle",
                ShuffleDeterministic = true,
                RandomSeed = 400 + musicNum,
                LogoColor = "#7c3aed",
                IconType = "headphones",
                Description = $"24/7 {g.Genre} music station with album cover art ({g.Count} tracks)."
            });
            musicNum++;
        }

        channels.Add(new VirtualChannelConfig
        {
            Id = "audiobooks_247",
            ChannelNumber = "838",
            Name = "Audiobooks 24/7",
            Enabled = true,
            SourceType = "Auto",
            IncludeItemTypes = "AudioBook",
            SortOrder = "Sequential",
            ShuffleDeterministic = false,
            RandomSeed = 838,
            LogoColor = "#0f766e",
            IconType = "book",
            Description = "Sequential 24/7 audiobook playback in chapter order with cover art."
        });

        return channels;
    }

    private static string Slugify(string value)
    {
        var chars = value.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        return new string(chars).Trim('_');
    }

    private static VirtualChannelConfig ApplyScheduleBlock(VirtualChannelConfig channel, DateTime atUtc)
    {
        if (channel.ScheduleBlocks == null || channel.ScheduleBlocks.Count == 0)
        {
            return channel;
        }

        int hour = atUtc.ToLocalTime().Hour;
        var block = channel.ScheduleBlocks.FirstOrDefault(b =>
        {
            int start = Math.Clamp(b.StartHour, 0, 23);
            int end = Math.Clamp(b.EndHour, 0, 24);
            if (start == end) return true;
            return start < end
                ? (hour >= start && hour < end)
                : (hour >= start || hour < end);
        });

        if (block == null)
        {
            return channel;
        }

        return new VirtualChannelConfig
        {
            Id = $"{channel.Id}_blk_{block.StartHour}_{block.EndHour}",
            ChannelNumber = channel.ChannelNumber,
            Name = channel.Name,
            Enabled = channel.Enabled,
            LogoUrl = channel.LogoUrl,
            LogoColor = channel.LogoColor,
            SourceType = string.IsNullOrWhiteSpace(block.SourceType) ? channel.SourceType : block.SourceType,
            SourceName = string.IsNullOrWhiteSpace(block.SourceName) ? channel.SourceName : block.SourceName,
            GenreFilter = string.IsNullOrWhiteSpace(block.GenreFilter) ? channel.GenreFilter : block.GenreFilter,
            KeywordFilter = string.IsNullOrWhiteSpace(block.KeywordFilter) ? channel.KeywordFilter : block.KeywordFilter,
            TagFilter = channel.TagFilter,
            IncludeItemTypes = channel.IncludeItemTypes,
            MinYear = channel.MinYear,
            MaxYear = channel.MaxYear,
            EpisodeNumberFilter = channel.EpisodeNumberFilter,
            SortOrder = channel.SortOrder,
            ShuffleDeterministic = channel.ShuffleDeterministic,
            RandomSeed = channel.RandomSeed,
            ChronolistsSlug = channel.ChronolistsSlug
        };
    }

    public IReadOnlyList<BaseItem> GetChannelLibraryItems(VirtualChannelConfig channel)
    {
        var cacheKey = $"{channel.Id}|{channel.SourceType}|{channel.SourceName}|{channel.GenreFilter}|{channel.KeywordFilter}|{channel.TagFilter}|{channel.IncludeItemTypes}|{channel.MinYear}|{channel.MaxYear}|{channel.EpisodeNumberFilter}|{channel.SortOrder}|{channel.RandomSeed}|{channel.ChronolistsSlug}";
        if (_channelCache.TryGetValue(cacheKey, out var cached) && DateTime.UtcNow - cached.CachedUtc < CacheTtl)
        {
            return cached.Items;
        }

        var result = BuildChannelLibraryItems(channel);
        _channelCache[cacheKey] = (DateTime.UtcNow, result);
        return result;
    }

    private IReadOnlyList<BaseItem> BuildChannelLibraryItems(VirtualChannelConfig channel)
    {
        List<BaseItem> items;

        if (string.Equals(channel.SourceType, "Collection", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(channel.SourceName))
        {
            items = GetItemsFromContainer(BaseItemKind.BoxSet, channel.SourceName);
        }
        else if (string.Equals(channel.SourceType, "Playlist", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(channel.SourceName))
        {
            items = GetItemsFromContainer(BaseItemKind.Playlist, channel.SourceName);
        }
        else
        {
            var itemTypes = ParseItemTypes(channel.IncludeItemTypes);
            var genres = SplitCsv(channel.GenreFilter);
            var tags = SplitCsv(channel.TagFilter);

            var query = new InternalItemsQuery
            {
                IncludeItemTypes = itemTypes,
                IsVirtualItem = false,
                Recursive = true,
                Genres = genres.Length > 0 ? genres : Array.Empty<string>(),
                Tags = tags.Length > 0 ? tags : Array.Empty<string>()
            };

            items = _libraryManager.GetItemList(query).ToList();
        }

        // Apply optional keyword / series filter
        var keywords = SplitCsv(channel.KeywordFilter);
        if (keywords.Length > 0)
        {
            items = items.Where(item =>
            {
                var ep = item as Episode;
                var haystack = $"{item.Name} {ep?.SeriesName} {item.SortName} {string.Join(" ", item.Tags ?? Array.Empty<string>())}";
                return keywords.Any(kw => haystack.Contains(kw, StringComparison.OrdinalIgnoreCase));
            }).ToList();
        }

        // Apply optional year bounds
        if (channel.MinYear.HasValue)
        {
            items = items.Where(i => i.ProductionYear.HasValue && i.ProductionYear.Value >= channel.MinYear.Value).ToList();
        }
        if (channel.MaxYear.HasValue)
        {
            items = items.Where(i => i.ProductionYear.HasValue && i.ProductionYear.Value <= channel.MaxYear.Value).ToList();
        }

        // Apply optional episode number filter (e.g. Episode 1 / pilots channel)
        if (channel.EpisodeNumberFilter.HasValue)
        {
            items = items.Where(i => i is Episode ep && ep.IndexNumber == channel.EpisodeNumberFilter.Value).ToList();
        }

        // Relax minimum runtime for Music / MusicVideo / AudioBook so short tracks aren't dropped
        items = items
            .Where(i =>
            {
                if (!i.RunTimeTicks.HasValue || string.IsNullOrWhiteSpace(i.Path)) return false;
                var kind = i.GetBaseItemKind();
                var minTicks = (kind is BaseItemKind.Audio or BaseItemKind.AudioBook or BaseItemKind.MusicVideo)
                    ? TimeSpan.FromSeconds(15).Ticks
                    : TimeSpan.FromMinutes(1).Ticks;
                return i.RunTimeTicks.Value >= minTicks;
            })
            .ToList();

        if (string.Equals(channel.SortOrder, "Sequential", StringComparison.OrdinalIgnoreCase))
        {
            items = items
                .OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.ParentIndexNumber ?? 0)
                .ThenBy(i => i.IndexNumber ?? 0)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        else if (string.Equals(channel.SortOrder, "Chronolists", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(channel.ChronolistsSlug) && string.Equals(channel.SortOrder, "Chronological", StringComparison.OrdinalIgnoreCase)))
        {
            items = items
                .OrderBy(i => _chronolistsOrder.GetOrderIndex(channel.ChronolistsSlug, i))
                .ThenBy(i => i.PremiereDate ?? (i.ProductionYear.HasValue ? new DateTime(i.ProductionYear.Value, 1, 1, 0, 0, 0, DateTimeKind.Utc) : DateTime.MaxValue))
                .ThenBy(i => (i as Episode)?.SeriesName ?? i.Name)
                .ThenBy(i => i.ParentIndexNumber ?? 0)
                .ThenBy(i => i.IndexNumber ?? 0)
                .ToList();
        }
        else if (string.Equals(channel.SortOrder, "Chronological", StringComparison.OrdinalIgnoreCase))
        {
            items = items
                .OrderBy(i => i.PremiereDate ?? (i.ProductionYear.HasValue ? new DateTime(i.ProductionYear.Value, 1, 1, 0, 0, 0, DateTimeKind.Utc) : DateTime.MaxValue))
                .ThenBy(i => (i as Episode)?.SeriesName ?? i.Name)
                .ThenBy(i => i.ParentIndexNumber ?? 0)
                .ThenBy(i => i.IndexNumber ?? 0)
                .ToList();
        }
        else if (string.Equals(channel.SortOrder, "DateCreatedDesc", StringComparison.OrdinalIgnoreCase))
        {
            items = items.OrderByDescending(i => i.DateCreated).Take(200).ToList();
        }
        else
        {
            items = items.OrderBy(i => i.Id).ToList();
            if (channel.ShuffleDeterministic && items.Count > 1)
            {
                var rng = new Random(channel.RandomSeed);
                for (int i = items.Count - 1; i > 0; i--)
                {
                    int j = rng.Next(i + 1);
                    (items[i], items[j]) = (items[j], items[i]);
                }
            }
        }

        return items;
    }

    private List<BaseItem> GetItemsFromContainer(BaseItemKind containerKind, string name)
    {
        var containers = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { containerKind },
            Recursive = true
        });

        var container = containers.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? containers.FirstOrDefault(c => c.Name != null && c.Name.Contains(name, StringComparison.OrdinalIgnoreCase));

        if (container is Folder folder)
        {
            return folder.GetRecursiveChildren()
                .Where(i => i.GetBaseItemKind() is BaseItemKind.Movie or BaseItemKind.Episode or BaseItemKind.MusicVideo or BaseItemKind.Audio or BaseItemKind.AudioBook)
                .ToList();
        }

        return new List<BaseItem>();
    }

    private static BaseItemKind[] ParseItemTypes(string csv)
    {
        var list = SplitCsv(csv)
            .Select(t => Enum.TryParse<BaseItemKind>(t, true, out var kind) ? kind : (BaseItemKind?)null)
            .Where(k => k.HasValue)
            .Select(k => k!.Value)
            .ToArray();

        return list.Length > 0 ? list : new[] { BaseItemKind.Movie, BaseItemKind.Episode };
    }

    private static string[] SplitCsv(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return Array.Empty<string>();
        }

        return csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public VirtualScheduleSlot? GetCurrentSlot(VirtualChannelConfig channel, DateTime? atUtc = null)
    {
        var effectiveAt = atUtc ?? DateTime.UtcNow;
        var effectiveChannel = ApplyScheduleBlock(channel, effectiveAt);
        var items = GetChannelLibraryItems(effectiveChannel);
        if (items.Count == 0 && !ReferenceEquals(effectiveChannel, channel))
        {
            items = GetChannelLibraryItems(channel);
        }
        if (items.Count == 0)
        {
            return null;
        }

        var now = atUtc ?? DateTime.UtcNow;
        long totalTicks = items.Sum(i => i.RunTimeTicks!.Value);
        if (totalTicks <= 0)
        {
            return null;
        }

        var epoch = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        long elapsedTicks = Math.Max(0, (now - epoch).Ticks);
        long cycleOffset = elapsedTicks % totalTicks;

        long cursor = 0;
        foreach (var item in items)
        {
            long dur = item.RunTimeTicks!.Value;
            if (cycleOffset < cursor + dur)
            {
                long seekTicks = cycleOffset - cursor;
                var startUtc = now - TimeSpan.FromTicks(seekTicks);
                var endUtc = startUtc + TimeSpan.FromTicks(dur);
                return ToSlot(item, startUtc, endUtc, TimeSpan.FromTicks(seekTicks));
            }
            cursor += dur;
        }

        return null;
    }

    public IReadOnlyList<VirtualScheduleSlot> GetScheduleWindow(VirtualChannelConfig channel, DateTime startUtc, DateTime endUtc)
    {
        var effectiveChannel = ApplyScheduleBlock(channel, startUtc);
        var items = GetChannelLibraryItems(effectiveChannel);
        if (items.Count == 0 && !ReferenceEquals(effectiveChannel, channel))
        {
            items = GetChannelLibraryItems(channel);
        }
        var slots = new List<VirtualScheduleSlot>();
        if (items.Count == 0)
        {
            return slots;
        }

        long totalTicks = items.Sum(i => i.RunTimeTicks!.Value);
        if (totalTicks <= 0)
        {
            return slots;
        }

        var epoch = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        long startOffset = Math.Max(0, (startUtc - epoch).Ticks) % totalTicks;

        long cursor = 0;
        int startIndex = 0;
        DateTime slotStart = startUtc;

        for (int i = 0; i < items.Count; i++)
        {
            long dur = items[i].RunTimeTicks!.Value;
            if (startOffset < cursor + dur)
            {
                startIndex = i;
                slotStart = startUtc - TimeSpan.FromTicks(startOffset - cursor);
                break;
            }
            cursor += dur;
        }

        int idx = startIndex;
        while (slotStart < endUtc && slots.Count < 500)
        {
            var item = items[idx % items.Count];
            var durSpan = TimeSpan.FromTicks(item.RunTimeTicks!.Value);
            var slotEnd = slotStart + durSpan;
            slots.Add(ToSlot(item, slotStart, slotEnd, TimeSpan.Zero));
            slotStart = slotEnd;
            idx++;
        }

        return slots;
    }

    private static VirtualScheduleSlot ToSlot(BaseItem item, DateTime startUtc, DateTime endUtc, TimeSpan seekOffset)
    {
        var ep = item as Episode;
        var kind = item.GetBaseItemKind();
        var isAudioOnly = kind is BaseItemKind.Audio or BaseItemKind.AudioBook;
        var streams = item.GetMediaStreams();
        var video = streams?.FirstOrDefault(s => s.Type == MediaBrowser.Model.Entities.MediaStreamType.Video);
        var audio = streams?.FirstOrDefault(s => s.Type == MediaBrowser.Model.Entities.MediaStreamType.Audio && s.IsDefault)
            ?? streams?.FirstOrDefault(s => s.Type == MediaBrowser.Model.Entities.MediaStreamType.Audio);

        var baseUrl = (Plugin.Instance?.Configuration.ServerBaseUrl ?? "http://127.0.0.1:8096").TrimEnd('/');
        Guid? imageItemId = null;
        string? imagePath = null;
        if (item.HasImage(ImageType.Primary))
        {
            imageItemId = item.Id;
            try { imagePath = item.GetImagePath(ImageType.Primary); } catch { }
        }
        else if (ep != null && ep.SeriesId != Guid.Empty)
        {
            imageItemId = ep.SeriesId;
        }
        else if (item.HasImage(ImageType.Thumb) || item.HasImage(ImageType.Backdrop))
        {
            imageItemId = item.Id;
            try
            {
                imagePath = item.HasImage(ImageType.Thumb)
                    ? item.GetImagePath(ImageType.Thumb)
                    : item.GetImagePath(ImageType.Backdrop);
            }
            catch { }
        }

        if (!string.IsNullOrWhiteSpace(imagePath) && !File.Exists(imagePath))
        {
            imagePath = null;
        }

        string? imageUrl = null;
        if (imageItemId.HasValue)
        {
            var imgType = (imageItemId.Value == item.Id && !item.HasImage(ImageType.Primary))
                ? (item.HasImage(ImageType.Thumb) ? "Thumb" : "Backdrop")
                : "Primary";
            imageUrl = $"{baseUrl}/Items/{imageItemId.Value:N}/Images/{imgType}?maxWidth=640&quality=85";
        }

        return new VirtualScheduleSlot
        {
            ItemId = item.Id,
            Title = item.Name ?? "Untitled",
            Overview = item.Overview ?? string.Empty,
            FilePath = item.Path,
            Duration = TimeSpan.FromTicks(item.RunTimeTicks!.Value),
            StartUtc = startUtc,
            EndUtc = endUtc,
            SeekOffset = seekOffset,
            IsMovie = item is Movie,
            IsAudioOnly = isAudioOnly,
            SeriesName = ep?.SeriesName,
            SeasonNumber = ep?.ParentIndexNumber,
            EpisodeNumber = ep?.IndexNumber,
            Genre = (item.Genres != null && item.Genres.Length > 0) ? string.Join(", ", item.Genres) : null,
            ImageUrl = imageUrl,
            ImagePath = imagePath,
            OfficialRating = item.OfficialRating,
            ProductionYear = item.ProductionYear,
            CommunityRating = item.CommunityRating,
            OriginalAirDate = item.PremiereDate,
            VideoCodec = video?.Codec,
            VideoWidth = video?.Width,
            VideoHeight = video?.Height,
            VideoBitRate = video?.BitRate,
            IsInterlaced = video?.IsInterlaced ?? false,
            AudioCodec = audio?.Codec,
            AudioChannels = audio?.Channels,
            AudioSampleRate = audio?.SampleRate
        };
    }
}
