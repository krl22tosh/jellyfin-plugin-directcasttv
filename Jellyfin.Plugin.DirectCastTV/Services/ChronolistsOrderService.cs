using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DirectCastTV.Models;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DirectCastTV.Services;

/// <summary>
/// Fetches and caches the exact in-universe watch order directly from https://chronolists.com/{slug}
/// so crossovers, prequels, and alternate timelines play in the exact viewing order listed on the site.
/// </summary>
public class ChronolistsOrderService
{
    private static readonly Regex StripTagsRegex = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex EpisodeCodeRegex = new(@"^(?<series>.+?)\s+S(?<season>\d{1,2})\s*E(?<episode>\d{1,3})\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex NormalizeRegex = new(@"[^a-z0-9]", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ListItemRegex = new(@"<li[^>]*>(.*?)</li>", RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ChronolistsOrderService> _logger;
    private readonly HaWebhookService _haWebhook;
    private readonly string _cacheDir;
    private readonly ConcurrentDictionary<string, Dictionary<string, int>> _orderCache = new(StringComparer.OrdinalIgnoreCase);

    public DateTime? LastSyncUtc { get; private set; }

    public ChronolistsOrderService(
        IHttpClientFactory httpClientFactory,
        IApplicationPaths applicationPaths,
        HaWebhookService haWebhook,
        ILogger<ChronolistsOrderService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _haWebhook = haWebhook;
        _logger = logger;
        _cacheDir = Path.Combine(applicationPaths.PluginConfigurationsPath, "DirectCastTV_Chronolists");
        Directory.CreateDirectory(_cacheDir);
        LoadCachedFromDisk();
    }

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        return NormalizeRegex.Replace(value.ToLowerInvariant(), string.Empty);
    }

    public int GetOrderIndex(string slug, BaseItem item)
    {
        if (string.IsNullOrWhiteSpace(slug) || !_orderCache.TryGetValue(slug, out var map) || map.Count == 0)
        {
            return int.MaxValue;
        }

        if (item is Episode ep)
        {
            var s = ep.ParentIndexNumber ?? 0;
            var e = ep.IndexNumber ?? 0;
            var epKey = $"ep:{Normalize(ep.SeriesName)}:s{s}e{e}";
            if (map.TryGetValue(epKey, out var idx)) return idx;

            var titleKey = $"title:{Normalize(ep.Name)}";
            if (map.TryGetValue(titleKey, out var tIdx)) return tIdx;
        }
        else if (item is Movie mv)
        {
            var mvKey = $"movie:{Normalize(mv.Name)}";
            if (map.TryGetValue(mvKey, out var idx)) return idx;

            var titleKey = $"title:{Normalize(mv.Name)}";
            if (map.TryGetValue(titleKey, out var tIdx)) return tIdx;
        }

        return int.MaxValue;
    }

    public int GetCachedEntryCount(string slug) =>
        _orderCache.TryGetValue(slug, out var map) ? map.Count : 0;

    public Dictionary<string, int> GetAllCachedCounts() =>
        _orderCache.ToDictionary(kv => kv.Key, kv => kv.Value.Count, StringComparer.OrdinalIgnoreCase);

    public async Task<Dictionary<string, int>> SyncAllAsync(CancellationToken cancellationToken)
    {
        var results = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var slugs = ChronolistsChannels.BuildAll()
            .Select(c => c.ChronolistsSlug)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var slug in slugs)
        {
            try
            {
                var count = await SyncSlugAsync(slug, cancellationToken).ConfigureAwait(false);
                results[slug] = count;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "DirectCastTV: Failed to sync chronolists.com/{Slug}", slug);
                _haWebhook.RecordAndNotifyError("source_refresh_failed", $"chronolists/{slug}", ex.Message);
                results[slug] = -1;
            }
        }

        LastSyncUtc = DateTime.UtcNow;
        _haWebhook.RecordChronolistsSync(results.Count);
        return results;
    }

    public async Task<int> SyncSlugAsync(string slug, CancellationToken cancellationToken)
    {
        var url = $"https://chronolists.com/{slug}";
        var client = _httpClientFactory.CreateClient("DirectCastTV");
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", Plugin.Instance?.Configuration.UserAgent ?? "DirectCastTV (Jellyfin)");

        using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var html = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        var orderedKeys = ParseWatchOrder(html);
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        int order = 0;
        foreach (var entry in orderedKeys)
        {
            if (entry.StartsWith("ep:", StringComparison.Ordinal))
            {
                map.TryAdd(entry, order);
            }
            else if (entry.StartsWith("movie:", StringComparison.Ordinal))
            {
                map.TryAdd(entry, order);
            }
            else
            {
                map.TryAdd(entry, order);
            }
            order++;
        }

        _orderCache[slug] = map;
        var cachePath = Path.Combine(_cacheDir, $"{slug}.json");
        await File.WriteAllTextAsync(cachePath, JsonSerializer.Serialize(map), cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("DirectCastTV: Synced {Count} watch-order keys from {Url}", map.Count, url);
        return map.Count;
    }

    private void LoadCachedFromDisk()
    {
        if (!Directory.Exists(_cacheDir)) return;
        foreach (var file in Directory.GetFiles(_cacheDir, "*.json"))
        {
            try
            {
                var slug = Path.GetFileNameWithoutExtension(file);
                var data = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(file));
                if (data != null)
                {
                    _orderCache[slug] = new Dictionary<string, int>(data, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch
            {
            }
        }
    }

    private static List<string> ParseWatchOrder(string html)
    {
        var keys = new List<string>();
        foreach (Match m in ListItemRegex.Matches(html))
        {
            var raw = WebUtility.HtmlDecode(StripTagsRegex.Replace(m.Groups[1].Value, " "));
            var cleaned = Regex.Replace(raw, @"\s+", " ").Trim();
            if (string.IsNullOrWhiteSpace(cleaned) || cleaned.Length > 260) continue;

            // Check if this entry contains a ShowName S01 E02 token
            var epMatch = Regex.Match(cleaned, @"([A-Za-z0-9:'\.\-&!\s]{2,70}?)\s+S(\d{1,2})\s*E(\d{1,3})\b", RegexOptions.IgnoreCase);
            if (epMatch.Success)
            {
                var seriesRaw = epMatch.Groups[1].Value.Trim();
                // Trim leading episode title separated by double-space or punctuation if present
                var series = Normalize(seriesRaw);
                if (int.TryParse(epMatch.Groups[2].Value, out var s) && int.TryParse(epMatch.Groups[3].Value, out var e))
                {
                    keys.Add($"ep:{series}:s{s}e{e}");
                    // Also capture common shorter series names (e.g. "Marvel's Agents of S.H.I.E.L.D." -> "agentsofshield")
                    if (seriesRaw.StartsWith("Marvel's ", StringComparison.OrdinalIgnoreCase))
                    {
                        keys.Add($"ep:{Normalize(seriesRaw[9..])}:s{s}e{e}");
                    }
                    continue;
                }
            }

            // Otherwise treat as movie/heading title if it looks like a real media item
            var firstPart = cleaned.Split(new[] { "  ", "\n" }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
            var norm = Normalize(firstPart);
            if (norm.Length >= 2)
            {
                keys.Add($"movie:{norm}");
                keys.Add($"title:{norm}");
            }
        }
        return keys;
    }
}
