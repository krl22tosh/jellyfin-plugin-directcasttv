using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Jellyfin.Plugin.DirectCastTV.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DirectCastTV.Services;

public class IptvAggregatorService
{
    private static readonly Regex AttrRegex = new(@"(\w[\w-]*)=(""[^""]*""|[^\s]+)", RegexOptions.Compiled);
    private static readonly Regex NormalizeRegex = new(@"[^a-z0-9]", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly HaWebhookService _haWebhook;
    private readonly ILogger<IptvAggregatorService> _logger;

    private readonly ConcurrentDictionary<string, List<ParsedM3uChannel>> _channelsBySource = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, List<XmlTvProgram>>> _epgBySource = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ParsedM3uChannel> _channelsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<XmlTvProgram>> _epgByKey = new(StringComparer.OrdinalIgnoreCase);

    private DateTime _lastRefreshUtc = DateTime.MinValue;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public IptvAggregatorService(IHttpClientFactory httpClientFactory, HaWebhookService haWebhook, ILogger<IptvAggregatorService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _haWebhook = haWebhook;
        _logger = logger;
    }

    public DateTime? LastRefreshUtc => _lastRefreshUtc == DateTime.MinValue ? null : _lastRefreshUtc;

    private static string NormalizeKey(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : NormalizeRegex.Replace(value.ToLowerInvariant(), string.Empty);

    private static readonly HashSet<string> VolatileQueryParams = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "auth", "expires", "exp", "sig", "signature", "hdnts", "session", "sid", "ts", "nonce", "username", "password"
    };

    private static string HashChannelKey(string sourceId, string key)
    {
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(key));
        return $"iptv_{sourceId}_{Convert.ToHexString(hash, 0, 8).ToLowerInvariant()}";
    }

    private static string ComputeStableChannelId(string sourceId, string tvgId, string name, string streamUrl, bool forceFullUrl = false)
    {
        if (forceFullUrl)
        {
            return HashChannelKey(sourceId, $"{sourceId}|{tvgId}|{name}|{streamUrl}");
        }

        // When tvg-id is present, hash sourceId + tvgId + name so rotating Xtream credentials never change channel IDs
        if (!string.IsNullOrWhiteSpace(tvgId))
        {
            return HashChannelKey(sourceId, $"{sourceId}|{tvgId}|{name}");
        }

        // Otherwise strip only unambiguous rotating auth/token/credential params
        var stableUrl = streamUrl;
        var hashIdx = stableUrl.IndexOf('#');
        if (hashIdx >= 0)
        {
            stableUrl = stableUrl[..hashIdx];
        }

        var qIdx = stableUrl.IndexOf('?');
        if (qIdx >= 0 && qIdx + 1 < stableUrl.Length)
        {
            var basePart = stableUrl[..qIdx];
            var kept = stableUrl[(qIdx + 1)..]
                .Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Where(pair =>
                {
                    var eq = pair.IndexOf('=');
                    var key = eq >= 0 ? pair[..eq] : pair;
                    return !VolatileQueryParams.Contains(key);
                })
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            stableUrl = kept.Length > 0 ? $"{basePart}?{string.Join('&', kept)}" : basePart;
        }

        return HashChannelKey(sourceId, $"{sourceId}|{name}|{stableUrl}");
    }

    private static int ParseSortNumber(string? number) =>
        int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;

    public async Task<IReadOnlyList<ParsedM3uChannel>> GetChannelsAsync(CancellationToken cancellationToken)
    {
        await EnsureFreshAsync(cancellationToken).ConfigureAwait(false);
        return _channelsById.Values
            .OrderBy(c => ParseSortNumber(c.Number))
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public ParsedM3uChannel? TryGetChannel(string channelId)
    {
        _channelsById.TryGetValue(channelId, out var ch);
        return ch;
    }

    private List<XmlTvProgram>? FindEpgList(ParsedM3uChannel channel)
    {
        if (!string.IsNullOrWhiteSpace(channel.TvgId))
        {
            if (_epgByKey.TryGetValue(channel.TvgId, out var byTvg)) return byTvg;
            var normTvg = NormalizeKey(channel.TvgId);
            if (!string.IsNullOrEmpty(normTvg) && _epgByKey.TryGetValue(normTvg, out var byNormTvg)) return byNormTvg;
        }

        if (_epgByKey.TryGetValue(channel.Name, out var byName)) return byName;
        var normName = NormalizeKey(channel.Name);
        if (!string.IsNullOrEmpty(normName) && _epgByKey.TryGetValue(normName, out var byNormName)) return byNormName;

        return null;
    }

    public XmlTvProgram? GetCurrentProgram(string channelId)
    {
        if (!_channelsById.TryGetValue(channelId, out var channel))
        {
            return null;
        }

        var programs = FindEpgList(channel);
        if (programs == null)
        {
            return null;
        }

        var now = DateTime.UtcNow;
        lock (programs)
        {
            return programs.FirstOrDefault(p => p.StartUtc <= now && p.EndUtc > now);
        }
    }

    public async Task<IReadOnlyList<XmlTvProgram>> GetProgramsAsync(
        string channelId,
        DateTime startUtc,
        DateTime endUtc,
        CancellationToken cancellationToken)
    {
        await EnsureFreshAsync(cancellationToken).ConfigureAwait(false);

        if (!_channelsById.TryGetValue(channelId, out var channel))
        {
            return Array.Empty<XmlTvProgram>();
        }

        var programs = FindEpgList(channel);
        if (programs == null)
        {
            return Array.Empty<XmlTvProgram>();
        }

        lock (programs)
        {
            return programs
                .Where(p => p.EndUtc > startUtc && p.StartUtc < endUtc)
                .OrderBy(p => p.StartUtc)
                .ToList();
        }
    }

    public async Task ForceRefreshAsync(CancellationToken cancellationToken)
    {
        _lastRefreshUtc = DateTime.MinValue;
        await EnsureFreshAsync(cancellationToken).ConfigureAwait(false);
    }

    private void RebuildMergedIndexes(HashSet<string> enabledSourceIds)
    {
        // Drop removed/disabled sources
        foreach (var srcId in _channelsBySource.Keys.ToList())
        {
            if (!enabledSourceIds.Contains(srcId))
            {
                _channelsBySource.TryRemove(srcId, out _);
                _epgBySource.TryRemove(srcId, out _);
            }
        }

        var mergedChannels = new Dictionary<string, ParsedM3uChannel>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in _channelsBySource.Values)
        {
            foreach (var ch in list)
            {
                mergedChannels[ch.ChannelId] = ch;
            }
        }

        _channelsById.Clear();
        foreach (var kv in mergedChannels)
        {
            _channelsById[kv.Key] = kv.Value;
        }

        var mergedEpg = new Dictionary<string, List<XmlTvProgram>>(StringComparer.OrdinalIgnoreCase);
        foreach (var srcEpg in _epgBySource.Values)
        {
            foreach (var kv in srcEpg)
            {
                if (!mergedEpg.TryGetValue(kv.Key, out var targetList))
                {
                    targetList = new List<XmlTvProgram>();
                    mergedEpg[kv.Key] = targetList;
                }
                targetList.AddRange(kv.Value);
            }
        }

        _epgByKey.Clear();
        foreach (var kv in mergedEpg)
        {
            _epgByKey[kv.Key] = kv.Value;
        }
    }

    private async Task EnsureFreshAsync(CancellationToken cancellationToken)
    {
        if (DateTime.UtcNow - _lastRefreshUtc < TimeSpan.FromMinutes(15) && !_channelsById.IsEmpty)
        {
            return;
        }

        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (DateTime.UtcNow - _lastRefreshUtc < TimeSpan.FromMinutes(15) && !_channelsById.IsEmpty)
            {
                return;
            }

            var config = Plugin.Instance?.Configuration;
            if (config == null)
            {
                return;
            }

            var enabledSources = config.IptvSources
                .Where(s => s.Enabled && !string.IsNullOrWhiteSpace(s.M3uUrl))
                .ToList();
            var enabledIds = enabledSources.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var source in enabledSources)
            {
                try
                {
                    var m3uContent = await FetchTextAsync(source.M3uUrl, config.UserAgent, cancellationToken).ConfigureAwait(false);
                    var parsed = ParseM3u(m3uContent, source);
                    _channelsBySource[source.Id] = parsed;

                    if (!string.IsNullOrWhiteSpace(source.XmlTvUrl))
                    {
                        var wantedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var ch in parsed)
                        {
                            if (!string.IsNullOrWhiteSpace(ch.TvgId))
                            {
                                wantedIds.Add(ch.TvgId);
                                wantedIds.Add(NormalizeKey(ch.TvgId));
                            }
                            wantedIds.Add(ch.Name);
                            wantedIds.Add(NormalizeKey(ch.Name));
                        }

                        var srcEpg = new ConcurrentDictionary<string, List<XmlTvProgram>>(StringComparer.OrdinalIgnoreCase);
                        await FetchAndParseXmlTvAsync(source.XmlTvUrl, config.UserAgent, wantedIds, srcEpg, cancellationToken).ConfigureAwait(false);
                        _epgBySource[source.Id] = srcEpg;
                    }
                }
                catch (Exception ex)
                {
                    // Keep last-good cached data for this source instead of wiping channels!
                    _logger.LogWarning(ex, "DirectCastTV: Failed to refresh IPTV source {SourceName} (keeping last-good cache)", source.Name);
                    _haWebhook.RecordAndNotifyError("source_refresh_failed", source.Name, ex.Message);
                }
            }

            RebuildMergedIndexes(enabledIds);
            _lastRefreshUtc = DateTime.UtcNow;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<string> FetchTextAsync(string urlOrPath, string userAgent, CancellationToken cancellationToken)
    {
        if (File.Exists(urlOrPath))
        {
            return await File.ReadAllTextAsync(urlOrPath, cancellationToken).ConfigureAwait(false);
        }

        var client = _httpClientFactory.CreateClient("DirectCastTV");
        using var req = new HttpRequestMessage(HttpMethod.Get, urlOrPath);
        req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task FetchAndParseXmlTvAsync(
        string urlOrPath,
        string userAgent,
        HashSet<string> wantedIds,
        ConcurrentDictionary<string, List<XmlTvProgram>> target,
        CancellationToken cancellationToken)
    {
        Stream rawStream;
        HttpResponseMessage? resp = null;
        try
        {
            if (File.Exists(urlOrPath))
            {
                rawStream = File.OpenRead(urlOrPath);
            }
            else
            {
                var client = _httpClientFactory.CreateClient("DirectCastTV_EPG");
                using var req = new HttpRequestMessage(HttpMethod.Get, urlOrPath);
                req.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                rawStream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (rawStream.ConfigureAwait(false))
            {
                var header = new byte[2];
                int headerRead = 0;
                while (headerRead < 2)
                {
                    int n = await rawStream.ReadAsync(header.AsMemory(headerRead, 2 - headerRead), cancellationToken).ConfigureAwait(false);
                    if (n == 0) break;
                    headerRead += n;
                }

                Stream combined = new PrefixStream(header, headerRead, rawStream);
                bool isGzip = headerRead == 2 && header[0] == 0x1F && header[1] == 0x8B;
                Stream xmlStream = isGzip
                    ? new GZipStream(combined, CompressionMode.Decompress)
                    : combined;

                await using (xmlStream.ConfigureAwait(false))
                {
                    await ParseXmlTvStreamAsync(xmlStream, wantedIds, target, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            resp?.Dispose();
        }
    }

    private static async Task ParseXmlTvStreamAsync(
        Stream xmlStream,
        HashSet<string> wantedIds,
        ConcurrentDictionary<string, List<XmlTvProgram>> target,
        CancellationToken cancellationToken)
    {
        var settings = new XmlReaderSettings
        {
            Async = true,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            DtdProcessing = DtdProcessing.Ignore
        };

        using var reader = XmlReader.Create(xmlStream, settings);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element || !string.Equals(reader.Name, "programme", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var ch = reader.GetAttribute("channel");
            var startStr = reader.GetAttribute("start");
            var stopStr = reader.GetAttribute("stop");
            if (string.IsNullOrWhiteSpace(ch) || string.IsNullOrWhiteSpace(startStr) || string.IsNullOrWhiteSpace(stopStr))
            {
                continue;
            }

            var normCh = NormalizeKey(ch);
            if (wantedIds.Count > 0 && !wantedIds.Contains(ch) && !wantedIds.Contains(normCh))
            {
                continue;
            }

            if (!TryParseXmlTvTime(startStr, out var startUtc) || !TryParseXmlTvTime(stopStr, out var endUtc))
            {
                continue;
            }

            string title = "Live Program";
            string desc = string.Empty;
            string category = string.Empty;
            string iconUrl = string.Empty;

            if (!reader.IsEmptyElement)
            {
                using var sub = reader.ReadSubtree();
                while (await sub.ReadAsync().ConfigureAwait(false))
                {
                    if (sub.NodeType != XmlNodeType.Element) continue;
                    switch (sub.Name.ToLowerInvariant())
                    {
                        case "title":
                            title = await sub.ReadElementContentAsStringAsync().ConfigureAwait(false);
                            break;
                        case "desc":
                            desc = await sub.ReadElementContentAsStringAsync().ConfigureAwait(false);
                            break;
                        case "category":
                            if (string.IsNullOrEmpty(category))
                            {
                                category = await sub.ReadElementContentAsStringAsync().ConfigureAwait(false);
                            }
                            break;
                        case "icon":
                            iconUrl = sub.GetAttribute("src") ?? string.Empty;
                            break;
                    }
                }
            }

            var item = new XmlTvProgram
            {
                ChannelId = ch,
                Title = title,
                Description = desc,
                Category = category,
                StartUtc = startUtc,
                EndUtc = endUtc,
                IconUrl = iconUrl
            };

            var list = target.GetOrAdd(ch, _ => new List<XmlTvProgram>());
            lock (list) { list.Add(item); }

            if (!string.IsNullOrEmpty(normCh) && !string.Equals(normCh, ch, StringComparison.OrdinalIgnoreCase))
            {
                var normList = target.GetOrAdd(normCh, _ => new List<XmlTvProgram>());
                lock (normList) { normList.Add(item); }
            }
        }
    }

    private static List<ParsedM3uChannel> ParseM3u(string content, IptvSourceConfig source)
    {
        var result = new List<ParsedM3uChannel>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allowedGroups = string.IsNullOrWhiteSpace(source.GroupFilter)
            ? null
            : source.GroupFilter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        ParsedM3uChannel? pending = null;
        int autoNumber = 1;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in AttrRegex.Matches(line))
                {
                    attrs[m.Groups[1].Value] = m.Groups[2].Value.Trim('"');
                }

                var commaIdx = line.LastIndexOf(',');
                var displayName = commaIdx >= 0 && commaIdx + 1 < line.Length
                    ? line[(commaIdx + 1)..].Trim()
                    : attrs.GetValueOrDefault("tvg-name", "Channel");

                var group = attrs.GetValueOrDefault("group-title", string.Empty);
                if (allowedGroups != null && !allowedGroups.Contains(group))
                {
                    pending = null;
                    continue;
                }

                var rawNum = attrs.GetValueOrDefault("tvg-chno", string.Empty);
                var number = int.TryParse(rawNum, out var parsedNum)
                    ? (parsedNum + source.ChannelNumberOffset).ToString(CultureInfo.InvariantCulture)
                    : (autoNumber++ + source.ChannelNumberOffset).ToString(CultureInfo.InvariantCulture);

                var tvgId = attrs.GetValueOrDefault("tvg-id", string.Empty);
                pending = new ParsedM3uChannel
                {
                    SourceId = source.Id,
                    TvgId = tvgId,
                    Name = displayName,
                    Number = number,
                    GroupTitle = group,
                    LogoUrl = attrs.GetValueOrDefault("tvg-logo", string.Empty),
                    UseRelayProxy = source.UseRelayProxy
                };
            }
            else if (!line.StartsWith('#') && pending != null)
            {
                pending.StreamUrl = line;
                var chId = ComputeStableChannelId(source.Id, pending.TvgId, pending.Name, line);
                if (!seenIds.Add(chId))
                {
                    chId = ComputeStableChannelId(source.Id, pending.TvgId, pending.Name, line, forceFullUrl: true);
                    seenIds.Add(chId);
                }
                pending.ChannelId = chId;
                // HLS manifests cannot be copied verbatim through the raw byte relay
                if (line.Contains(".m3u8", StringComparison.OrdinalIgnoreCase) || line.Contains("jmp2.uk", StringComparison.OrdinalIgnoreCase))
                {
                    pending.UseRelayProxy = false;
                }
                result.Add(pending);
                pending = null;
            }
        }

        return result;
    }

    private static bool TryParseXmlTvTime(string raw, out DateTime utc)
    {
        raw = raw.Trim();
        var formats = new[] { "yyyyMMddHHmmss zzz", "yyyyMMddHHmmss z", "yyyyMMddHHmmss" };
        if (DateTimeOffset.TryParseExact(raw, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            utc = dto.UtcDateTime;
            return true;
        }

        utc = default;
        return false;
    }

    private sealed class PrefixStream : Stream
    {
        private readonly byte[] _prefix;
        private readonly int _prefixLen;
        private int _prefixPos;
        private readonly Stream _inner;

        public PrefixStream(byte[] prefix, int prefixLen, Stream inner)
        {
            _prefix = prefix;
            _prefixLen = prefixLen;
            _inner = inner;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_prefixPos < _prefixLen)
            {
                int copy = Math.Min(count, _prefixLen - _prefixPos);
                Buffer.BlockCopy(_prefix, _prefixPos, buffer, offset, copy);
                _prefixPos += copy;
                return copy;
            }
            return _inner.Read(buffer, offset, count);
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_prefixPos < _prefixLen)
            {
                int copy = Math.Min(buffer.Length, _prefixLen - _prefixPos);
                _prefix.AsMemory(_prefixPos, copy).CopyTo(buffer);
                _prefixPos += copy;
                return copy;
            }
            return await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
