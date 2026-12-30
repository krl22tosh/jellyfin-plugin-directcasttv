using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DirectCastTV.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DirectCastTV.Services;

/// <summary>
/// Pure text helpers for the Morning Briefing channel and Weather Station
/// narration. No I/O, so they can be unit-tested without Jellyfin or a network.
/// </summary>
public static class BriefingText
{
    /// <summary>Word-wrap text to at most <paramref name="maxLines"/> lines.</summary>
    public static List<string> Wrap(string? text, int width = 58, int maxLines = 4)
    {
        var lines = new List<string>();
        if (string.IsNullOrWhiteSpace(text) || width < 8 || maxLines < 1)
        {
            return lines;
        }

        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var current = string.Empty;
            foreach (var word in words)
            {
                if (current.Length == 0)
                {
                    current = word;
                }
                else if (current.Length + 1 + word.Length <= width)
                {
                    current += " " + word;
                }
                else
                {
                    lines.Add(current);
                    if (lines.Count >= maxLines) return lines;
                    current = word;
                }
            }

            if (current.Length > 0)
            {
                lines.Add(current);
                if (lines.Count >= maxLines) return lines;
            }
        }

        return lines;
    }

    /// <summary>
    /// Validate/clean model-written narration. Returns null when the output is
    /// unusable (too short, contains a URL, meta AI talk) so callers fall back.
    /// </summary>
    public static string? CleanNarration(string? raw, int maxChars = 420)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var text = raw.Trim();
        text = Regex.Replace(text, @"^```[a-zA-Z]*\s*", string.Empty);
        text = Regex.Replace(text, @"\s*```$", string.Empty);
        text = text.Replace("**", string.Empty).Replace("__", string.Empty);
        text = Regex.Replace(text, @"^#{1,6}\s*", string.Empty, RegexOptions.Multiline);
        text = Regex.Replace(text, @"\s+", " ").Trim().Trim('"');

        if (text.Length < 20
            || text.Contains("http://", StringComparison.OrdinalIgnoreCase)
            || text.Contains("https://", StringComparison.OrdinalIgnoreCase)
            || text.Contains("as an ai", StringComparison.OrdinalIgnoreCase)
            || text.Contains("language model", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (text.Length > maxChars)
        {
            var cut = text[..maxChars];
            var lastStop = cut.LastIndexOfAny(new[] { '.', '!', '?' });
            text = lastStop > maxChars / 2 ? cut[..(lastStop + 1)] : cut.TrimEnd() + "...";
        }

        return text;
    }

    /// <summary>Deterministic narration used when Hermes/LiteLLM is unavailable.</summary>
    public static string FallbackNarration(PwsReading? wx, string location, DateTime localNow)
    {
        var place = string.IsNullOrWhiteSpace(location) ? "Local" : location.Trim();
        if (wx == null)
        {
            return $"{place} weather is updating. Live radar and satellite maps follow; check the conditions card for the latest reading.";
        }

        var alerts = wx.ExtremeEvents != null && wx.ExtremeEvents.Count > 0
            ? $" Active alert: {wx.ExtremeEvents[0]}."
            : " No extreme or severe alerts are active.";
        return $"{place} at {localNow:h:mm tt}: {wx.Temperature}, humidity {wx.Humidity}, wind {wx.Wind}, pressure {wx.Pressure}, rain {wx.Precip}.{alerts} Radar and satellite maps follow.";
    }

    /// <summary>
    /// Bounded fact block handed to the model. Only supplied facts, hard-capped,
    /// no free-form user text, so the prompt can never grow unbounded.
    /// </summary>
    public static string BuildNarrationFacts(PwsReading wx, string location, DateTime localNow)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Location: {(string.IsNullOrWhiteSpace(location) ? wx.StationName : location.Trim())}");
        sb.AppendLine($"Local time: {localNow:dddd, MMMM d, h:mm tt}");
        sb.AppendLine($"Condition: {wx.Condition}");
        sb.AppendLine($"Temperature: {wx.Temperature}");
        sb.AppendLine($"Humidity: {wx.Humidity}");
        sb.AppendLine($"Wind: {wx.Wind}");
        sb.AppendLine($"Pressure: {wx.Pressure}");
        sb.AppendLine($"Precipitation: {wx.Precip}");
        if (wx.ExtremeEvents != null && wx.ExtremeEvents.Count > 0)
        {
            sb.AppendLine("Active NWS alerts: " + string.Join("; ", wx.ExtremeEvents.Take(3)));
        }
        else
        {
            sb.AppendLine("Active NWS alerts: none extreme/severe");
        }

        var facts = sb.ToString();
        return facts.Length <= 900 ? facts : facts[..900];
    }

    public const string NarrationSystemPrompt =
        "You write a short hyper-local weather narration script for a TV weather channel. " +
        "Use ONLY the facts supplied; never invent temperatures, forecasts, or alerts. " +
        "Write 2-3 plain sentences, at most 55 words, friendly and specific to the place and time of day. " +
        "Mention alerts only if listed. No markdown, no headings, no URLs, no sign-off.";

    /// <summary>One parsed calendar event in local time.</summary>
    public sealed class CalendarEvent
    {
        public string Title { get; set; } = string.Empty;
        public DateTime StartLocal { get; set; }
        public DateTime EndLocal { get; set; }
        public bool AllDay { get; set; }
    }

    /// <summary>
    /// Parse an iCalendar (ICS) feed and expand simple recurrences
    /// (DAILY/WEEKLY with INTERVAL/COUNT/UNTIL/BYDAY, EXDATE honored)
    /// into the [windowStart, windowEnd) local window. Bounded work:
    /// at most 500 source events and 400 expansion steps per event.
    /// </summary>
    public static List<CalendarEvent> ParseIcs(string ics, DateTime windowStart, DateTime windowEnd)
    {
        var results = new List<CalendarEvent>();
        if (string.IsNullOrWhiteSpace(ics))
        {
            return results;
        }

        // Unfold continuation lines (RFC 5545: CRLF + single space/tab).
        var unfolded = Regex.Replace(ics.Replace("\r\n", "\n"), @"\n[ \t]", string.Empty);
        var blocks = unfolded.Split("BEGIN:VEVENT", StringSplitOptions.RemoveEmptyEntries);
        var seen = 0;
        foreach (var block in blocks.Skip(1))
        {
            if (++seen > 500) break;
            var body = block.Split("END:VEVENT")[0];
            string? summary = null;
            string? dtStartRaw = null, dtStartParams = string.Empty;
            string? dtEndRaw = null, dtEndParams = string.Empty;
            string? rrule = null;
            var exDates = new HashSet<DateTime>();

            foreach (var line in body.Split('\n'))
            {
                var colon = line.IndexOf(':');
                if (colon < 0) continue;
                var nameAndParams = line[..colon];
                var value = line[(colon + 1)..].Trim();
                var semi = nameAndParams.IndexOf(';');
                var name = (semi < 0 ? nameAndParams : nameAndParams[..semi]).Trim().ToUpperInvariant();
                var parms = semi < 0 ? string.Empty : nameAndParams[(semi + 1)..];
                switch (name)
                {
                    case "SUMMARY": summary = UnescapeIcs(value); break;
                    case "DTSTART": dtStartRaw = value; dtStartParams = parms; break;
                    case "DTEND": dtEndRaw = value; dtEndParams = parms; break;
                    case "RRULE": rrule = value; break;
                    case "EXDATE":
                        foreach (var part in value.Split(','))
                        {
                            if (TryParseIcsDate(part.Trim(), parms, out var ex, out _)) exDates.Add(ex.Date);
                        }
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(summary) || dtStartRaw == null
                || !TryParseIcsDate(dtStartRaw, dtStartParams, out var start, out var allDay))
            {
                continue;
            }

            var duration = TimeSpan.FromHours(1);
            if (dtEndRaw != null && TryParseIcsDate(dtEndRaw, dtEndParams, out var end, out _))
            {
                duration = end > start ? end - start : TimeSpan.FromHours(1);
            }
            else if (allDay)
            {
                duration = TimeSpan.FromDays(1);
            }

            foreach (var occurrence in ExpandOccurrences(start, rrule, windowStart, windowEnd))
            {
                if (exDates.Contains(occurrence.Date)) continue;
                var occEnd = occurrence + duration;
                if (occEnd <= windowStart || occurrence >= windowEnd) continue;
                results.Add(new CalendarEvent
                {
                    Title = summary.Trim(),
                    StartLocal = occurrence,
                    EndLocal = occEnd,
                    AllDay = allDay
                });
            }
        }

        return results
            .OrderBy(e => e.StartLocal)
            .ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static IEnumerable<DateTime> ExpandOccurrences(DateTime start, string? rrule, DateTime windowStart, DateTime windowEnd)
    {
        if (string.IsNullOrWhiteSpace(rrule))
        {
            yield return start;
            yield break;
        }

        var parts = rrule.Split(';')
            .Select(p => p.Split('=', 2))
            .Where(p => p.Length == 2)
            .ToDictionary(p => p[0].Trim().ToUpperInvariant(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
        var freq = parts.TryGetValue("FREQ", out var f) ? f.ToUpperInvariant() : string.Empty;
        if (freq is not ("DAILY" or "WEEKLY"))
        {
            yield return start;
            yield break;
        }

        var interval = parts.TryGetValue("INTERVAL", out var iv) && int.TryParse(iv, out var ivn) && ivn > 0 ? ivn : 1;
        var count = parts.TryGetValue("COUNT", out var cv) && int.TryParse(cv, out var cn) ? cn : int.MaxValue;
        var until = DateTime.MaxValue;
        if (parts.TryGetValue("UNTIL", out var uv) && TryParseIcsDate(uv, string.Empty, out var untilParsed, out _))
        {
            until = untilParsed;
        }

        var byDay = new HashSet<DayOfWeek>();
        if (freq == "WEEKLY" && parts.TryGetValue("BYDAY", out var bd))
        {
            foreach (var code in bd.Split(','))
            {
                var day = code.Trim().ToUpperInvariant() switch
                {
                    "SU" => DayOfWeek.Sunday,
                    "MO" => DayOfWeek.Monday,
                    "TU" => DayOfWeek.Tuesday,
                    "WE" => DayOfWeek.Wednesday,
                    "TH" => DayOfWeek.Thursday,
                    "FR" => DayOfWeek.Friday,
                    "SA" => DayOfWeek.Saturday,
                    _ => (DayOfWeek?)null
                };
                if (day.HasValue) byDay.Add(day.Value);
            }
        }

        var emitted = 0;
        if (freq == "DAILY" || byDay.Count == 0)
        {
            var stepDays = freq == "DAILY" ? interval : 7 * interval;
            var current = start;
            for (var i = 0; i < 400 && emitted < count && current <= until && current < windowEnd; i++)
            {
                yield return current;
                emitted++;
                current = current.AddDays(stepDays);
            }
        }
        else
        {
            // Weekly BYDAY: walk day by day from the start week, honoring interval weeks.
            var firstWeekStart = start.Date.AddDays(-(int)start.DayOfWeek);
            var current = start;
            for (var i = 0; i < 400 && emitted < count && current <= until && current < windowEnd; i++)
            {
                var weekIndex = (int)((current.Date - firstWeekStart).TotalDays / 7);
                if (current >= start && byDay.Contains(current.DayOfWeek) && weekIndex % interval == 0)
                {
                    yield return current;
                    emitted++;
                }
                current = current.AddDays(1);
            }
        }
    }

    private static bool TryParseIcsDate(string value, string parms, out DateTime local, out bool allDay)
    {
        local = default;
        allDay = false;
        value = value.Trim();
        if (Regex.IsMatch(value, @"^\d{8}$"))
        {
            allDay = true;
            return DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out local);
        }

        var isUtc = value.EndsWith("Z", StringComparison.OrdinalIgnoreCase);
        var core = isUtc ? value[..^1] : value;
        if (!DateTime.TryParseExact(core, "yyyyMMddTHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        if (isUtc)
        {
            local = DateTime.SpecifyKind(parsed, DateTimeKind.Utc).ToLocalTime();
            return true;
        }

        var tzMatch = Regex.Match(parms ?? string.Empty, @"TZID=([^;:]+)", RegexOptions.IgnoreCase);
        if (tzMatch.Success)
        {
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(tzMatch.Groups[1].Value.Trim().Trim('"'));
                var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified), tz);
                local = utc.ToLocalTime();
                return true;
            }
            catch
            {
                // Unknown TZID: fall through and treat as local wall time.
            }
        }

        local = parsed;
        return true;
    }

    private static string UnescapeIcs(string value) => value
        .Replace("\\n", " ", StringComparison.OrdinalIgnoreCase)
        .Replace("\\,", ",")
        .Replace("\\;", ";")
        .Replace("\\\\", "\\")
        .Trim();
}

public sealed class NarrationResult
{
    public string Text { get; set; } = string.Empty;
    public List<string> Lines { get; set; } = new();
    /// <summary>hermes | cache | stale | fallback</summary>
    public string Source { get; set; } = "fallback";
    public DateTime GeneratedUtc { get; set; } = DateTime.UtcNow;
    public string Model { get; set; } = string.Empty;
}

/// <summary>
/// Weather narration scripts written by Hermes' free model route
/// (LiteLLM gemini-flash-lite-latest by default; endpoint is configurable
/// to the Hermes API server). Bounded prompt, disk+memory cache with TTL,
/// stale-on-error, deterministic fallback text when the model is down.
/// Never blocks a stream for long and never throws.
/// </summary>
public class WeatherNarrationService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<WeatherNarrationService> _logger;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private NarrationResult? _cached;
    private bool _diskCacheLoaded;
    private DateTime _lastFallbackUtc = DateTime.MinValue;
    private int _refreshInFlight;

    public WeatherNarrationService(IHttpClientFactory httpClientFactory, ILogger<WeatherNarrationService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static string CacheFile => Path.Combine(Path.GetTempPath(), "directcasttv-narration", "narration.json");

    private TimeSpan CacheTtl
    {
        get
        {
            var minutes = Plugin.Instance?.Configuration.NarrationCacheMinutes ?? 180;
            return TimeSpan.FromMinutes(Math.Clamp(minutes, 15, 1440));
        }
    }

    /// <summary>Cached narration only; never triggers a model call (guide-safe).</summary>
    public NarrationResult? TryGetCached()
    {
        LoadDiskCacheOnce();
        return _cached;
    }

    public async Task<NarrationResult> GetNarrationAsync(PwsReading? wx, CancellationToken ct = default, bool forceRefresh = false)
    {
        var cfg = Plugin.Instance?.Configuration;
        var location = cfg?.NarrationLocation ?? "Concord, California";
        LoadDiskCacheOnce();

        if (cfg?.NarrationEnabled != true || wx == null)
        {
            return Fallback(wx, location);
        }

        var fresh = _cached != null && DateTime.UtcNow - _cached.GeneratedUtc < CacheTtl;
        if (fresh && !forceRefresh)
        {
            return WithSource(_cached!, "cache");
        }

        if (_cached != null && !forceRefresh)
        {
            // Stale cache: serve it now, refresh in the background (cron does
            // the same via GET /DirectCastTV/narration). Stream never waits.
            if (Interlocked.Exchange(ref _refreshInFlight, 1) == 0)
            {
                _ = Task.Run(async () =>
                {
                    try { await RefreshAsync(wx, CancellationToken.None).ConfigureAwait(false); }
                    catch { /* fallback already served */ }
                    finally { Interlocked.Exchange(ref _refreshInFlight, 0); }
                });
            }
            return WithSource(_cached, "stale");
        }

        // No cache (or forced): one bounded attempt, then fallback. A recent
        // fallback suppresses retries for 15 minutes so a down model is not
        // hammered by every tune-in.
        if (!forceRefresh && DateTime.UtcNow - _lastFallbackUtc < TimeSpan.FromMinutes(15))
        {
            return Fallback(wx, location);
        }

        var refreshed = await RefreshAsync(wx, ct).ConfigureAwait(false);
        return refreshed ?? Fallback(wx, location);
    }

    private NarrationResult Fallback(PwsReading? wx, string location)
    {
        _lastFallbackUtc = DateTime.UtcNow;
        var text = BriefingText.FallbackNarration(wx, location, DateTime.Now);
        return new NarrationResult
        {
            Text = text,
            Lines = BriefingText.Wrap(text, 58, 4),
            Source = "fallback",
            GeneratedUtc = DateTime.UtcNow,
            Model = string.Empty
        };
    }

    private static NarrationResult WithSource(NarrationResult result, string source) => new()
    {
        Text = result.Text,
        Lines = result.Lines,
        Source = source,
        GeneratedUtc = result.GeneratedUtc,
        Model = result.Model
    };

    private async Task<NarrationResult?> RefreshAsync(PwsReading wx, CancellationToken ct)
    {
        if (!await _refreshLock.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return _cached;
        }

        try
        {
            var cfg = Plugin.Instance?.Configuration;
            var endpoint = FirstNonEmpty(cfg?.NarrationEndpointUrl, cfg?.AiEndpointUrl);
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                return null;
            }

            var model = FirstNonEmpty(cfg?.NarrationModel, "gemini-flash-lite-latest") ?? "gemini-flash-lite-latest";
            var apiKey = FirstNonEmpty(cfg?.NarrationApiKey, cfg?.AiApiKey);
            var location = cfg?.NarrationLocation ?? "Concord, California";
            var facts = BriefingText.BuildNarrationFacts(wx, location, DateTime.Now);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));

            var payload = JsonSerializer.Serialize(new
            {
                model,
                temperature = 0.4,
                max_tokens = 180,
                messages = new[]
                {
                    new { role = "system", content = BriefingText.NarrationSystemPrompt },
                    new { role = "user", content = "Facts:\n" + facts }
                }
            });

            var client = _httpClientFactory.CreateClient("DirectCastTV_AI");
            using var req = new HttpRequestMessage(HttpMethod.Post, ResolveChatUrl(endpoint))
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            }

            using var resp = await client.SendAsync(req, timeout.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogDebug("DirectCastTV: narration model returned {Status}", (int)resp.StatusCode);
                return null;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            var raw = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();
            var clean = BriefingText.CleanNarration(raw);
            if (clean == null)
            {
                _logger.LogDebug("DirectCastTV: narration output rejected by validation");
                return null;
            }

            var result = new NarrationResult
            {
                Text = clean,
                Lines = BriefingText.Wrap(clean, 58, 4),
                Source = "hermes",
                GeneratedUtc = DateTime.UtcNow,
                Model = model
            };
            _cached = result;
            SaveDiskCache(result);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DirectCastTV: narration refresh failed, fallback applies");
            return null;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private static string? FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    internal static string ResolveChatUrl(string endpoint)
    {
        var url = endpoint.Trim().TrimEnd('/');
        if (url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return url;
        if (url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) return url + "/chat/completions";
        return url + "/v1/chat/completions";
    }

    private void LoadDiskCacheOnce()
    {
        if (_diskCacheLoaded) return;
        _diskCacheLoaded = true;
        try
        {
            if (!File.Exists(CacheFile)) return;
            var json = File.ReadAllText(CacheFile);
            var saved = JsonSerializer.Deserialize<NarrationResult>(json);
            if (saved != null && !string.IsNullOrWhiteSpace(saved.Text)
                && DateTime.UtcNow - saved.GeneratedUtc < TimeSpan.FromHours(12))
            {
                saved.Lines = BriefingText.Wrap(saved.Text, 58, 4);
                _cached = saved;
            }
        }
        catch
        {
            // Corrupt cache is ignored; fallback/regeneration covers it.
        }
    }

    private void SaveDiskCache(NarrationResult result)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            var tmp = CacheFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(result));
            File.Move(tmp, CacheFile, overwrite: true);
        }
        catch
        {
            // Disk cache is best-effort only.
        }
    }
}

/// <summary>
/// Builds the Morning Briefing slide deck: title/narration, calendar
/// (today + tomorrow from an ICS feed), weather conditions + alerts,
/// Home Assistant house status, FreshRSS headlines when enabled, and the
/// first weather-map images. Every source is optional and failure-isolated:
/// a missing/down source becomes an honest "not configured/unavailable"
/// slide instead of breaking the channel.
/// </summary>
public class MorningBriefingService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly PwsWeatherService _pwsWeather;
    private readonly FreshRssService _freshRss;
    private readonly WeatherNarrationService _narration;
    private readonly ILogger<MorningBriefingService> _logger;

    private List<BriefingText.CalendarEvent>? _calendarCache;
    private DateTime _calendarCacheUtc = DateTime.MinValue;
    private List<string>? _houseCache;
    private DateTime _houseCacheUtc = DateTime.MinValue;

    public MorningBriefingService(
        IHttpClientFactory httpClientFactory,
        PwsWeatherService pwsWeather,
        FreshRssService freshRss,
        WeatherNarrationService narration,
        ILogger<MorningBriefingService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _pwsWeather = pwsWeather;
        _freshRss = freshRss;
        _narration = narration;
        _logger = logger;
    }

    public async Task<IReadOnlyList<SlideCard>> BuildDeckAsync(CancellationToken ct = default)
    {
        var cfg = Plugin.Instance?.Configuration;
        var now = DateTime.Now;
        var deck = new List<SlideCard>();

        PwsReading? wx = null;
        try { wx = await _pwsWeather.GetReadingAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch { /* weather slide reports unavailable */ }

        var narration = await _narration.GetNarrationAsync(wx, ct).ConfigureAwait(false);

        deck.Add(new SlideCard
        {
            Header = $"Good {(now.Hour < 12 ? "Morning" : now.Hour < 18 ? "Afternoon" : "Evening")} — {now:dddd, MMMM d}",
            Lines = new List<string> { now.ToString("h:mm tt", CultureInfo.InvariantCulture) }
                .Concat(narration.Lines)
                .ToList()
        });

        var events = await GetCalendarEventsAsync(ct).ConfigureAwait(false);
        deck.Add(CalendarSlide("Today", events, now.Date, cfg));
        deck.Add(CalendarSlide("Tomorrow", events, now.Date.AddDays(1), cfg));

        deck.Add(WeatherSlide(wx, narration));

        deck.Add(new SlideCard
        {
            Header = "House Status",
            Lines = await GetHouseLinesAsync(ct).ConfigureAwait(false)
        });

        if (cfg?.FreshRssEnabled == true)
        {
            try
            {
                var headlines = await _freshRss.GetHeadlinesAsync(ct).ConfigureAwait(false);
                if (headlines.Count > 0)
                {
                    deck.Add(new SlideCard
                    {
                        Header = "Headlines",
                        Lines = headlines.Take(6)
                            .SelectMany(h => BriefingText.Wrap("• " + h.Title, 62, 2))
                            .Take(8)
                            .ToList()
                    });
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* headlines are a bonus slide */ }
        }

        if (cfg?.BriefingIncludeWeatherMaps != false && cfg?.PwsMapSlides != null)
        {
            foreach (var slide in cfg.PwsMapSlides
                         .Where(s => !string.IsNullOrWhiteSpace(s.Url)
                                     && !s.Url.StartsWith("card:", StringComparison.OrdinalIgnoreCase))
                         .Take(2))
            {
                deck.Add(new SlideCard
                {
                    Header = string.IsNullOrWhiteSpace(slide.Label) ? "Weather Map" : slide.Label,
                    ImageSlideLabel = slide.Label,
                    ImageSlideUrl = slide.Url,
                    ImageCacheMinutes = slide.CacheMinutes,
                    Footer = narration.Lines.FirstOrDefault() ?? string.Empty
                });
            }
        }

        return deck;
    }

    private static SlideCard CalendarSlide(string label, List<BriefingText.CalendarEvent>? events, DateTime day,
        Configuration.PluginConfiguration? cfg)
    {
        var header = $"{label} — {day:ddd MMM d}";
        if (events == null)
        {
            return new SlideCard
            {
                Header = header,
                Lines = new List<string>
                {
                    string.IsNullOrWhiteSpace(cfg?.BriefingCalendarIcsUrl)
                        ? "No calendar configured."
                        : "Calendar unavailable right now.",
                    "Add a secret iCal (ICS) URL in DirectCastTV",
                    "settings to show events here."
                }
            };
        }

        var dayEvents = events
            .Where(e => e.StartLocal.Date == day.Date
                        || (e.AllDay && e.StartLocal.Date <= day.Date && e.EndLocal.Date > day.Date))
            .Take(7)
            .ToList();
        if (dayEvents.Count == 0)
        {
            return new SlideCard { Header = header, Lines = new List<string> { "Nothing on the calendar. Enjoy it." } };
        }

        return new SlideCard
        {
            Header = header,
            Lines = dayEvents
                .Select(e => e.AllDay
                    ? $"All day  {Truncate(e.Title, 52)}"
                    : $"{e.StartLocal:h:mm tt}  {Truncate(e.Title, 50)}")
                .ToList()
        };
    }

    private static SlideCard WeatherSlide(PwsReading? wx, NarrationResult narration)
    {
        if (wx == null)
        {
            return new SlideCard
            {
                Header = "Weather",
                Lines = new List<string> { "Weather data unavailable. Check the PWS feed." }
                    .Concat(narration.Lines.Take(3)).ToList()
            };
        }

        var lines = new List<string>
        {
            $"{wx.StationName}: {wx.Temperature}  |  Humidity {wx.Humidity}",
            $"Wind {wx.Wind}  |  Pressure {wx.Pressure}  |  Rain {wx.Precip}"
        };
        lines.AddRange(narration.Lines.Take(3));
        if (wx.ExtremeEvents != null && wx.ExtremeEvents.Count > 0)
        {
            lines.AddRange(wx.ExtremeEvents.Take(2).Select(e => "ALERT: " + Truncate(e, 56)));
        }
        else
        {
            lines.Add("No active Extreme/Severe NWS alerts.");
        }

        return new SlideCard { Header = "Weather", Lines = lines.Take(8).ToList() };
    }

    private async Task<List<BriefingText.CalendarEvent>?> GetCalendarEventsAsync(CancellationToken ct)
    {
        var url = Plugin.Instance?.Configuration.BriefingCalendarIcsUrl?.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (_calendarCache != null && DateTime.UtcNow - _calendarCacheUtc < TimeSpan.FromMinutes(15))
        {
            return _calendarCache;
        }

        try
        {
            var client = _httpClientFactory.CreateClient("DirectCastTV_Ext");
            using var resp = await client.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return _calendarCache;
            }

            var ics = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (ics.Length > 2_000_000)
            {
                ics = ics[..2_000_000];
            }

            var today = DateTime.Now.Date;
            _calendarCache = BriefingText.ParseIcs(ics, today, today.AddDays(2));
            _calendarCacheUtc = DateTime.UtcNow;
            return _calendarCache;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DirectCastTV: briefing calendar fetch failed");
            return _calendarCache;
        }
    }

    private async Task<List<string>> GetHouseLinesAsync(CancellationToken ct)
    {
        var cfg = Plugin.Instance?.Configuration;
        var baseUrl = cfg?.BriefingHaBaseUrl?.Trim().TrimEnd('/');
        var token = cfg?.BriefingHaToken?.Trim();
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(token))
        {
            return new List<string>
            {
                "Home Assistant not configured.",
                "Add HA URL + long-lived token in",
                "DirectCastTV settings for house status."
            };
        }

        if (_houseCache != null && DateTime.UtcNow - _houseCacheUtc < TimeSpan.FromMinutes(2))
        {
            return _houseCache;
        }

        try
        {
            var client = _httpClientFactory.CreateClient("DirectCastTV_Ext");
            using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + "/api/states");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return _houseCache ?? new List<string> { $"Home Assistant returned {(int)resp.StatusCode}." };
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var lines = FormatHouseStates(doc.RootElement, cfg?.BriefingHaEntities);
            _houseCache = lines;
            _houseCacheUtc = DateTime.UtcNow;
            return lines;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "DirectCastTV: briefing HA fetch failed");
            return _houseCache ?? new List<string> { "House status unavailable right now." };
        }
    }

    /// <summary>
    /// Format HA /api/states into at most 8 display lines. An explicit entity
    /// list wins; otherwise people, weather, climate, alarm, sun, lights-on
    /// and unavailable counts are summarized.
    /// </summary>
    public static List<string> FormatHouseStates(JsonElement states, string? entityFilter)
    {
        var lines = new List<string>();
        if (states.ValueKind != JsonValueKind.Array)
        {
            return new List<string> { "House status unavailable right now." };
        }

        var byId = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in states.EnumerateArray())
        {
            if (entity.TryGetProperty("entity_id", out var id) && id.ValueKind == JsonValueKind.String)
            {
                byId[id.GetString()!] = entity;
            }
        }

        string Friendly(JsonElement entity, string fallback)
        {
            if (entity.TryGetProperty("attributes", out var attrs)
                && attrs.TryGetProperty("friendly_name", out var fn)
                && fn.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(fn.GetString()))
            {
                return fn.GetString()!;
            }
            return fallback;
        }

        string State(JsonElement entity)
            => entity.TryGetProperty("state", out var s) ? s.ToString() : "?";

        var wanted = (entityFilter ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (wanted.Length > 0)
        {
            foreach (var id in wanted.Take(8))
            {
                lines.Add(byId.TryGetValue(id, out var entity)
                    ? $"{Friendly(entity, id)}: {State(entity)}"
                    : $"{id}: not found");
            }
            return lines;
        }

        foreach (var (id, entity) in byId.Where(kv => kv.Key.StartsWith("person.", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(kv => kv.Key).Take(3))
        {
            lines.Add($"{Friendly(entity, id)}: {(State(entity) == "home" ? "home" : State(entity))}");
        }

        foreach (var (id, entity) in byId.Where(kv => kv.Key.StartsWith("weather.", StringComparison.OrdinalIgnoreCase)).Take(1))
        {
            var temp = string.Empty;
            if (entity.TryGetProperty("attributes", out var attrs)
                && attrs.TryGetProperty("temperature", out var t))
            {
                temp = $", {t}°";
            }
            lines.Add($"Outside: {State(entity)}{temp}");
        }

        foreach (var (id, entity) in byId.Where(kv => kv.Key.StartsWith("climate.", StringComparison.OrdinalIgnoreCase)).Take(1))
        {
            var current = string.Empty;
            if (entity.TryGetProperty("attributes", out var attrs)
                && attrs.TryGetProperty("current_temperature", out var t))
            {
                current = $", {t}° inside";
            }
            lines.Add($"{Friendly(entity, id)}: {State(entity)}{current}");
        }

        foreach (var (id, entity) in byId.Where(kv => kv.Key.StartsWith("alarm_control_panel.", StringComparison.OrdinalIgnoreCase)).Take(1))
        {
            lines.Add($"Alarm: {State(entity)}");
        }

        if (byId.TryGetValue("sun.sun", out var sun))
        {
            lines.Add(State(sun) == "above_horizon" ? "Sun is up." : "Sun is down.");
        }

        var lightsOn = byId.Count(kv => kv.Key.StartsWith("light.", StringComparison.OrdinalIgnoreCase)
                                         && State(kv.Value) == "on");
        lines.Add($"Lights on: {lightsOn}");
        var unavailable = byId.Count(kv => State(kv.Value) is "unavailable" or "unknown");
        if (unavailable > 0)
        {
            lines.Add($"Unavailable entities: {unavailable}");
        }

        return lines.Count == 0
            ? new List<string> { "House status unavailable right now." }
            : lines.Take(8).ToList();
    }

    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..(max - 3)].TrimEnd() + "...";
}
