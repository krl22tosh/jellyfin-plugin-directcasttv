using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Jellyfin.Plugin.DirectCastTV.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DirectCastTV.Services;

public class SubwaveService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<SubwaveService> _logger;
    private SubwaveNowPlaying? _cached;
    private DateTime _cachedUtc = DateTime.MinValue;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(10);

    public SubwaveService(IHttpClientFactory httpClientFactory, ILogger<SubwaveService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public string? GetStreamUrl()
    {
        var baseUrl = (Plugin.Instance?.Configuration.SubwaveBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return null;
        }
        return baseUrl.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
            || baseUrl.EndsWith(".aac", StringComparison.OrdinalIgnoreCase)
            || baseUrl.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/stream.mp3";
    }

    public async Task<SubwaveNowPlaying?> GetNowPlayingAsync(CancellationToken ct = default)
    {
        var cfg = Plugin.Instance?.Configuration;
        var baseUrl = (cfg?.SubwaveBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (cfg?.SubwaveEnabled != true || string.IsNullOrWhiteSpace(baseUrl))
        {
            return null;
        }

        if (_cached != null && DateTime.UtcNow - _cachedUtc < CacheTtl)
        {
            return _cached;
        }

        try
        {
            var client = _httpClientFactory.CreateClient("DirectCastTV_Ext");
            using var resp = await client.GetAsync($"{baseUrl}/api/now-playing", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return _cached;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var track = root.TryGetProperty("track", out var tEl) && tEl.ValueKind == JsonValueKind.Object ? tEl : root;

            static string? Str(JsonElement el, params string[] names)
            {
                foreach (var n in names)
                {
                    if (el.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
                    {
                        var s = v.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) return s;
                    }
                }
                return null;
            }

            var id = Str(track, "subsonicId", "songId", "id");
            var cover = Str(track, "coverUrl", "cover");
            if (string.IsNullOrWhiteSpace(cover) && !string.IsNullOrWhiteSpace(id))
            {
                cover = $"{baseUrl}/api/cover/{Uri.EscapeDataString(id)}";
            }

            _cached = new SubwaveNowPlaying
            {
                Title = Str(track, "title", "name") ?? cfg.SubwaveChannelName,
                Artist = Str(track, "artist") ?? string.Empty,
                Album = Str(track, "album") ?? string.Empty,
                Genre = Str(track, "genre") ?? "Radio",
                DjName = Str(root, "dj", "djName") ?? string.Empty,
                ShowName = Str(root, "show", "showName") ?? string.Empty,
                CoverUrl = cover
            };
            _cachedUtc = DateTime.UtcNow;
            return _cached;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DirectCastTV: SUB/WAVE now-playing poll failed");
            return _cached;
        }
    }
}

public class FreshRssService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<FreshRssService> _logger;
    private List<FreshRssItem> _cached = new();
    private DateTime _cachedUtc = DateTime.MinValue;
    private string? _authToken;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    public FreshRssService(IHttpClientFactory httpClientFactory, ILogger<FreshRssService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<IReadOnlyList<FreshRssItem>> GetHeadlinesAsync(CancellationToken ct = default)
    {
        var cfg = Plugin.Instance?.Configuration;
        var baseUrl = (cfg?.FreshRssBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (cfg?.FreshRssEnabled != true || string.IsNullOrWhiteSpace(baseUrl))
        {
            return Array.Empty<FreshRssItem>();
        }

        if (_cached.Count > 0 && DateTime.UtcNow - _cachedUtc < CacheTtl)
        {
            return _cached;
        }

        try
        {
            var client = _httpClientFactory.CreateClient("DirectCastTV_Ext");
            if (!string.IsNullOrWhiteSpace(cfg.FreshRssUser) && !string.IsNullOrWhiteSpace(cfg.FreshRssApiPassword))
            {
                var items = await FetchGoogleReaderApiAsync(client, baseUrl, cfg.FreshRssUser, cfg.FreshRssApiPassword, ct).ConfigureAwait(false);
                if (items.Count > 0)
                {
                    _cached = items;
                    _cachedUtc = DateTime.UtcNow;
                    return _cached;
                }
            }

            var xmlItems = await FetchRssXmlAsync(client, baseUrl, ct).ConfigureAwait(false);
            if (xmlItems.Count > 0)
            {
                _cached = xmlItems;
                _cachedUtc = DateTime.UtcNow;
            }
            return _cached;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DirectCastTV: FreshRSS poll failed");
            return _cached;
        }
    }

    private async Task<List<FreshRssItem>> FetchGoogleReaderApiAsync(
        HttpClient client,
        string baseUrl,
        string user,
        string apiPassword,
        CancellationToken ct)
    {
        var list = new List<FreshRssItem>();
        if (string.IsNullOrWhiteSpace(_authToken))
        {
            var loginUrl = $"{baseUrl}/api/greader.php/accounts/ClientLogin?Email={Uri.EscapeDataString(user)}&Passwd={Uri.EscapeDataString(apiPassword)}";
            using var loginResp = await client.GetAsync(loginUrl, ct).ConfigureAwait(false);
            if (!loginResp.IsSuccessStatusCode)
            {
                return list;
            }
            var body = await loginResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (line.StartsWith("Auth=", StringComparison.OrdinalIgnoreCase))
                {
                    _authToken = line[5..].Trim();
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(_authToken))
        {
            return list;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/greader.php/reader/api/0/stream/contents/reading-list?output=json&n=20");
        req.Headers.TryAddWithoutValidation("Authorization", $"GoogleLogin auth={_authToken}");
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            _authToken = null;
            return list;
        }
        if (!resp.IsSuccessStatusCode)
        {
            return list;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("items", out var itemsEl) && itemsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in itemsEl.EnumerateArray())
            {
                var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                var src = item.TryGetProperty("origin", out var o) && o.TryGetProperty("title", out var ot) ? ot.GetString() ?? "" : "";
                var summary = item.TryGetProperty("summary", out var s) && s.TryGetProperty("content", out var sc) ? StripHtml(sc.GetString() ?? "") : "";
                var pub = item.TryGetProperty("published", out var p) && p.TryGetInt64(out var unix)
                    ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime
                    : DateTime.UtcNow;

                if (!string.IsNullOrWhiteSpace(title))
                {
                    list.Add(new FreshRssItem
                    {
                        Title = title.Trim(),
                        Source = src.Trim(),
                        Summary = summary.Length > 260 ? summary[..257] + "..." : summary,
                        PublishedUtc = pub
                    });
                }
            }
        }
        return list;
    }

    private static async Task<List<FreshRssItem>> FetchRssXmlAsync(HttpClient client, string url, CancellationToken ct)
    {
        var list = new List<FreshRssItem>();
        using var resp = await client.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return list;
        }

        var xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var doc = XDocument.Parse(xml);
        foreach (var item in doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry").Take(20))
        {
            var title = item.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value?.Trim();
            var desc = item.Elements().FirstOrDefault(e => e.Name.LocalName is "description" or "summary" or "content")?.Value ?? "";
            var src = item.Elements().FirstOrDefault(e => e.Name.LocalName == "source")?.Value?.Trim() ?? "FreshRSS";
            var clean = StripHtml(desc);
            if (!string.IsNullOrWhiteSpace(title))
            {
                list.Add(new FreshRssItem
                {
                    Title = title,
                    Source = src,
                    Summary = clean.Length > 260 ? clean[..257] + "..." : clean,
                    PublishedUtc = DateTime.UtcNow
                });
            }
        }
        return list;
    }

    private static string StripHtml(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        var text = Regex.Replace(html, "<[^>]+>", " ");
        text = System.Net.WebUtility.HtmlDecode(text);
        return Regex.Replace(text, @"\s+", " ").Trim();
    }
}

public class PwsWeatherService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<PwsWeatherService> _logger;
    private PwsReading? _cached;
    private DateTime _cachedUtc = DateTime.MinValue;
    private List<string> _extremeCached = new();
    private DateTime _extremeCachedUtc = DateTime.MinValue;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ExtremeCacheTtl = TimeSpan.FromMinutes(10);

    public PwsWeatherService(IHttpClientFactory httpClientFactory, ILogger<PwsWeatherService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<PwsReading?> GetReadingAsync(CancellationToken ct = default)
    {
        var cfg = Plugin.Instance?.Configuration;
        var url = (cfg?.PwsFeedUrl ?? string.Empty).Trim();
        if (cfg?.PwsEnabled != true || string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (_cached != null && DateTime.UtcNow - _cachedUtc < CacheTtl)
        {
            return _cached;
        }

        try
        {
            var client = _httpClientFactory.CreateClient("DirectCastTV_Ext");
            using var resp = await client.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return _cached;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;
            var reading = new PwsReading
            {
                StationName = string.IsNullOrWhiteSpace(cfg.PwsStationName) ? "Local Weather" : cfg.PwsStationName,
                ObservedUtc = DateTime.UtcNow
            };

            // Weather Underground PWS JSON format
            if (root.TryGetProperty("observations", out var obsArr) && obsArr.ValueKind == JsonValueKind.Array && obsArr.GetArrayLength() > 0)
            {
                var o = obsArr[0];
                if (o.TryGetProperty("neighborhood", out var nb) && nb.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(nb.GetString()))
                {
                    reading.StationName = nb.GetString()!;
                }
                if (o.TryGetProperty("humidity", out var hum))
                {
                    reading.Humidity = $"{hum}%";
                }
                var units = o.TryGetProperty("imperial", out var imp) ? imp : (o.TryGetProperty("metric", out var met) ? met : o);
                var tempUnit = o.TryGetProperty("imperial", out _) ? "F" : "C";
                var speedUnit = o.TryGetProperty("imperial", out _) ? "mph" : "km/h";
                var pressUnit = o.TryGetProperty("imperial", out _) ? "inHg" : "hPa";
                var rainUnit = o.TryGetProperty("imperial", out _) ? "in" : "mm";

                if (units.TryGetProperty("temp", out var t)) reading.Temperature = $"{t} {tempUnit}";
                if (units.TryGetProperty("windSpeed", out var w)) reading.Wind = $"{w} {speedUnit}";
                if (units.TryGetProperty("pressure", out var p)) reading.Pressure = $"{p} {pressUnit}";
                if (units.TryGetProperty("precipTotal", out var r)) reading.Precip = $"{r} {rainUnit}";
                reading.Condition = "Personal Weather Station";
            }
            // Open-Meteo current weather format
            else if (root.TryGetProperty("current", out var cur) && cur.ValueKind == JsonValueKind.Object)
            {
                if (cur.TryGetProperty("temperature_2m", out var t)) reading.Temperature = $"{t} F";
                if (cur.TryGetProperty("relative_humidity_2m", out var h)) reading.Humidity = $"{h}%";
                if (cur.TryGetProperty("wind_speed_10m", out var w)) reading.Wind = $"{w} mph";
                if (cur.TryGetProperty("pressure_msl", out var p)) reading.Pressure = $"{p} hPa";
                if (cur.TryGetProperty("precipitation", out var r)) reading.Precip = $"{r} in";
                reading.Condition = "Live Forecast";
            }
            // Ambient Weather array format
            else if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].ValueKind == JsonValueKind.Object)
            {
                var a = root[0].TryGetProperty("lastData", out var ld) ? ld : root[0];
                if (a.TryGetProperty("tempf", out var tf)) reading.Temperature = $"{tf} F";
                if (a.TryGetProperty("humidity", out var h)) reading.Humidity = $"{h}%";
                if (a.TryGetProperty("windspeedmph", out var w)) reading.Wind = $"{w} mph";
                if (a.TryGetProperty("baromrelin", out var p)) reading.Pressure = $"{p} inHg";
                if (a.TryGetProperty("dailyrainin", out var r)) reading.Precip = $"{r} in";
                reading.Condition = "Ambient Weather Station";
            }
            // Generic flat JSON
            else if (root.ValueKind == JsonValueKind.Object)
            {
                if (TryGetNumberOrStr(root, out var t, "temp", "tempf", "temperature")) reading.Temperature = t;
                if (TryGetNumberOrStr(root, out var h, "humidity", "rh")) reading.Humidity = h.EndsWith("%", StringComparison.Ordinal) ? h : $"{h}%";
                if (TryGetNumberOrStr(root, out var w, "wind", "windSpeed", "windspeedmph")) reading.Wind = w;
                if (TryGetNumberOrStr(root, out var p, "pressure", "baromrelin", "barometer")) reading.Pressure = p;
                if (TryGetNumberOrStr(root, out var r, "precip", "rain", "dailyrainin")) reading.Precip = r;
                if (TryGetNumberOrStr(root, out var c, "condition", "weather", "summary")) reading.Condition = c;
            }

            reading.ExtremeEvents = await GetExtremeWeatherEventsAsync(ct).ConfigureAwait(false);
            _cached = reading;
            _cachedUtc = DateTime.UtcNow;
            return _cached;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DirectCastTV: PWS poll failed");
            if (_cached != null) return _cached;
            var fallbackEvents = await GetExtremeWeatherEventsAsync(ct).ConfigureAwait(false);
            return fallbackEvents.Count > 0 ? new PwsReading { StationName = cfg.PwsStationName, ExtremeEvents = fallbackEvents } : null;
        }
    }


    public async Task<List<string>> GetExtremeWeatherEventsAsync(CancellationToken ct = default)
    {
        if (_extremeCached.Count > 0 && DateTime.UtcNow - _extremeCachedUtc < ExtremeCacheTtl)
        {
            return _extremeCached;
        }

        try
        {
            var client = _httpClientFactory.CreateClient("DirectCastTV_Ext");
            var alertArea = (Plugin.Instance?.Configuration.PwsAlertArea ?? string.Empty).Trim();
            var alertsUrl = "https://api.weather.gov/alerts/active?severity=Extreme,Severe"
                + (string.IsNullOrWhiteSpace(alertArea) ? string.Empty : $"&area={Uri.EscapeDataString(alertArea)}");
            using var req = new HttpRequestMessage(HttpMethod.Get, alertsUrl);
            var ua = Plugin.Instance?.Configuration.UserAgent;
            req.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrWhiteSpace(ua) ? "DirectCastTV (Jellyfin)" : ua);
            req.Headers.TryAddWithoutValidation("Accept", "application/geo+json");

            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return _extremeCached;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var list = new List<string>();
            if (doc.RootElement.TryGetProperty("features", out var features) && features.ValueKind == JsonValueKind.Array)
            {
                foreach (var feat in features.EnumerateArray())
                {
                    if (!feat.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object) continue;
                    var ev = props.TryGetProperty("event", out var evEl) ? evEl.GetString() : null;
                    var area = props.TryGetProperty("areaDesc", out var aEl) ? aEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(ev))
                    {
                        var shortArea = !string.IsNullOrWhiteSpace(area) ? area.Split(';')[0].Trim() : string.Empty;
                        var line = string.IsNullOrWhiteSpace(shortArea) ? ev : $"{ev} - {shortArea}";
                        if (!list.Contains(line, StringComparer.OrdinalIgnoreCase))
                        {
                            list.Add(line);
                        }
                    }
                    if (list.Count >= 4) break;
                }
            }

            _extremeCached = list;
            _extremeCachedUtc = DateTime.UtcNow;
            return _extremeCached;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DirectCastTV: NWS extreme weather alert poll failed");
            return _extremeCached;
        }
    }

    private static bool TryGetNumberOrStr(JsonElement el, out string value, params string[] names)
    {
        foreach (var n in names)
        {
            if (el.TryGetProperty(n, out var v))
            {
                if (v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()))
                {
                    value = v.GetString()!;
                    return true;
                }
                if (v.ValueKind == JsonValueKind.Number)
                {
                    value = v.GetDouble().ToString("0.#", CultureInfo.InvariantCulture);
                    return true;
                }
            }
        }
        value = string.Empty;
        return false;
    }
}

/// <summary>
/// Fetches live weather / space-weather map images (free public sources, no API key)
/// into a local cache with per-source TTL. Stale-on-error: a failed refresh keeps the
/// last good image; a slide with no cached image is skipped by the caller, never fatal.
/// </summary>
public class WeatherMapService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<WeatherMapService> _logger;
    private readonly SemaphoreSlim _fetchLock = new(1, 1);
    private string? _kpCached;
    private DateTime _kpCachedUtc = DateTime.MinValue;

    public WeatherMapService(IHttpClientFactory httpClientFactory, ILogger<WeatherMapService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static string CacheDir => Path.Combine(Path.GetTempPath(), "directcasttv-weather");

    private static int InferCacheMinutes(string url)
    {
        if (url.Contains("radar.weather.gov", StringComparison.OrdinalIgnoreCase)) return 4;
        if (url.Contains("nesdis.noaa.gov", StringComparison.OrdinalIgnoreCase)) return 9;
        if (url.Contains("aurora", StringComparison.OrdinalIgnoreCase)) return 25;
        if (url.Contains("sdo.gsfc.nasa.gov", StringComparison.OrdinalIgnoreCase)) return 12;
        return 10;
    }

    /// <summary>Returns local cached image path for a slide, or null if unavailable.</summary>
    public async Task<string?> GetSlideImageAsync(Configuration.PwsMapSlideConfig slide, CancellationToken ct = default)
    {
        var url = (slide.Url ?? string.Empty).Trim().Replace("{utc}", DateTime.UtcNow.ToString("yyyyMMddTHHmm", CultureInfo.InvariantCulture));
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        var ext = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        if (ext is not (".gif" or ".jpg" or ".jpeg" or ".png")) ext = ".img";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16].ToLowerInvariant();
        var cachePath = Path.Combine(CacheDir, $"slide-{hash}{ext}");
        var ttl = TimeSpan.FromMinutes(slide.CacheMinutes > 0 ? slide.CacheMinutes : InferCacheMinutes(url));

        if (File.Exists(cachePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath) < ttl)
        {
            return cachePath;
        }

        await _fetchLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Re-check after acquiring lock; another stream may have refreshed it.
            if (File.Exists(cachePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath) < ttl)
            {
                return cachePath;
            }

            var client = _httpClientFactory.CreateClient("DirectCastTV_Ext");
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            var ua = Plugin.Instance?.Configuration.UserAgent;
            req.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrWhiteSpace(ua) ? "DirectCastTV (Jellyfin)" : ua);
            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogDebug("DirectCastTV: weather map fetch {Status} for {Label}", (int)resp.StatusCode, slide.Label);
                return File.Exists(cachePath) ? cachePath : null;
            }

            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.Length < 1024)
            {
                return File.Exists(cachePath) ? cachePath : null;
            }

            Directory.CreateDirectory(CacheDir);
            var tmpPath = cachePath + ".tmp";
            await File.WriteAllBytesAsync(tmpPath, bytes, ct).ConfigureAwait(false);
            File.Move(tmpPath, cachePath, overwrite: true);
            return cachePath;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DirectCastTV: weather map fetch failed for {Label}", slide.Label);
            return File.Exists(cachePath) ? cachePath : null;
        }
        finally
        {
            _fetchLock.Release();
        }
    }

    /// <summary>Text data-card slides (card:quakes / card:iss / card:moon). Null = skip.</summary>
    public async Task<IReadOnlyList<string>?> GetDataCardLinesAsync(string kind, CancellationToken ct = default)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("DirectCastTV_Ext");
            async Task<JsonDocument?> GetJson(string url)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "DirectCastTV (Jellyfin)");
                using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            }
            if (kind == "quakes")
            {
                using var doc = await GetJson("https://earthquake.usgs.gov/fdsnws/event/1/query?format=geojson&latitude=37.978&longitude=-122.031&maxradiuskm=500&minmagnitude=2.5&orderby=time&limit=6");
                if (doc == null) return null;
                var lines = new List<string> { "M2.5+ within 500 km of Concord, latest first:" };
                foreach (var f in doc.RootElement.GetProperty("features").EnumerateArray())
                {
                    var pr = f.GetProperty("properties");
                    var when = DateTimeOffset.FromUnixTimeMilliseconds(pr.GetProperty("time").GetInt64()).ToLocalTime();
                    lines.Add($"M{pr.GetProperty("mag").GetDouble():0.0}  {pr.GetProperty("place").GetString()}  ({when:MMM d h:mm tt})");
                }
                if (lines.Count == 1) lines.Add("No M2.5+ quakes recently. Quiet is good.");
                return lines;
            }
            if (kind == "iss")
            {
                using var doc = await GetJson("https://api.wheretheiss.at/v1/satellites/25544");
                if (doc == null) return null;
                var r = doc.RootElement;
                return new List<string>
                {
                    $"Latitude:  {r.GetProperty("latitude").GetDouble():0.00} deg",
                    $"Longitude: {r.GetProperty("longitude").GetDouble():0.00} deg",
                    $"Altitude:  {r.GetProperty("altitude").GetDouble():0} km",
                    $"Velocity:  {r.GetProperty("velocity").GetDouble():0} km/h",
                    $"Visibility: {r.GetProperty("visibility").GetString()}",
                    "Orbits Earth every ~93 minutes at 7.66 km/s"
                };
            }
            if (kind == "moon")
            {
                // Synodic approximation from known new moon 2026-01-29.
                var age = (DateTime.UtcNow - new DateTime(2026, 1, 29, 0, 0, 0, DateTimeKind.Utc)).TotalDays % 29.53058867;
                if (age < 0) age += 29.53058867;
                var illum = (1 - Math.Cos(2 * Math.PI * age / 29.53058867)) / 2 * 100;
                var names = new[] { "New Moon", "Waxing Crescent", "First Quarter", "Waxing Gibbous", "Full Moon", "Waning Gibbous", "Last Quarter", "Waning Crescent" };
                var name = names[(int)Math.Round(age / 29.53058867 * 8) % 8];
                return new List<string>
                {
                    $"Phase: {name}",
                    $"Illumination: {illum:0}% lit",
                    $"Moon age: {age:0.0} days",
                    $"Full moon in about {Math.Max(0, 14.77 - age):0} days (if waxing)",
                    "Source: synodic calculation, approx."
                };
            }
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    /// <summary>Latest planetary Kp index as text (e.g. "Kp 3.3"), or null. Cached 30 min.</summary>
    public async Task<string?> GetKpIndexAsync(CancellationToken ct = default)
    {
        if (_kpCached != null && DateTime.UtcNow - _kpCachedUtc < TimeSpan.FromMinutes(30))
        {
            return _kpCached;
        }

        try
        {
            var client = _httpClientFactory.CreateClient("DirectCastTV_Ext");
            using var req = new HttpRequestMessage(HttpMethod.Get,
                "https://services.swpc.noaa.gov/products/noaa-planetary-k-index.json");
            var ua = Plugin.Instance?.Configuration.UserAgent;
            req.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrWhiteSpace(ua) ? "DirectCastTV (Jellyfin)" : ua);
            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return _kpCached;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            // Format: [{"time_tag":...,"Kp":2.33,...}, ...] (older: header row + arrays)
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var last = doc.RootElement[doc.RootElement.GetArrayLength() - 1];
                string? kp = null;
                if (last.ValueKind == JsonValueKind.Object && last.TryGetProperty("Kp", out var kpEl))
                {
                    kp = kpEl.ValueKind == JsonValueKind.Number
                        ? kpEl.GetDouble().ToString("0.0", CultureInfo.InvariantCulture)
                        : kpEl.GetString();
                }
                else if (last.ValueKind == JsonValueKind.Array && last.GetArrayLength() > 1)
                {
                    kp = last[1].ValueKind == JsonValueKind.Number
                        ? last[1].GetDouble().ToString("0.0", CultureInfo.InvariantCulture)
                        : last[1].GetString();
                }
                if (!string.IsNullOrWhiteSpace(kp))
                {
                    _kpCached = $"Kp {kp}";
                    _kpCachedUtc = DateTime.UtcNow;
                }
            }
            return _kpCached;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DirectCastTV: Kp index fetch failed");
            return _kpCached;
        }
    }
}
