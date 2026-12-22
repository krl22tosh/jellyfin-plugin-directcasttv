using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DirectCastTV.Services;

public class HaWebhookService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<HaWebhookService> _logger;
    private readonly object _stateLock = new();

    private string? _lastError;
    private DateTime? _lastErrorUtc;
    private DateTime? _lastGuideRefreshUtc;
    private DateTime? _lastChronolistsSyncUtc;

    public HaWebhookService(IHttpClientFactory httpClientFactory, ILogger<HaWebhookService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public string? LastError { get { lock (_stateLock) { return _lastError; } } }
    public DateTime? LastErrorUtc { get { lock (_stateLock) { return _lastErrorUtc; } } }
    public DateTime? LastGuideRefreshUtc { get { lock (_stateLock) { return _lastGuideRefreshUtc; } } }
    public DateTime? LastChronolistsSyncUtc { get { lock (_stateLock) { return _lastChronolistsSyncUtc; } } }

    public void RecordGuideRefresh()
    {
        var now = DateTime.UtcNow;
        lock (_stateLock)
        {
            _lastGuideRefreshUtc = now;
        }

        FireAndForget(new
        {
            @event = "guide_refreshed",
            timestampUtc = now
        });
    }

    public void RecordChronolistsSync(int universeCount)
    {
        var now = DateTime.UtcNow;
        lock (_stateLock)
        {
            _lastChronolistsSyncUtc = now;
        }

        FireAndForget(new
        {
            @event = "chronolists_synced",
            universeCount,
            timestampUtc = now
        });
    }

    public void RecordAndNotifyError(string eventType, string sourceName, string message)
    {
        var now = DateTime.UtcNow;
        lock (_stateLock)
        {
            _lastError = $"{sourceName}: {message}";
            _lastErrorUtc = now;
        }

        FireAndForget(new
        {
            @event = eventType,
            sourceName,
            message,
            timestampUtc = now
        });
    }

    public void NotifyChannelStarted(
        string channelId,
        string channelName,
        string channelNumber,
        string channelType,
        string? programTitle,
        string? seriesName,
        string? genre)
    {
        FireAndForget(new
        {
            @event = "channel_started",
            channelId,
            channelName,
            channelNumber,
            channelType,
            programTitle,
            seriesName,
            genre,
            timestampUtc = DateTime.UtcNow
        });
    }

    public void NotifyChannelStopped(
        string channelId,
        string channelName,
        string channelNumber,
        string channelType,
        string? programTitle,
        string? seriesName,
        string? genre)
    {
        FireAndForget(new
        {
            @event = "channel_stopped",
            channelId,
            channelName,
            channelNumber,
            channelType,
            programTitle,
            seriesName,
            genre,
            timestampUtc = DateTime.UtcNow
        });
    }

    private void FireAndForget(object payload)
    {
        var config = Plugin.Instance?.Configuration;
        if (config == null || !config.HaWebhookEnabled || string.IsNullOrWhiteSpace(config.HaWebhookUrl))
        {
            return;
        }

        var url = config.HaWebhookUrl.Trim();
        _ = Task.Run(async () =>
        {
            try
            {
                var client = _httpClientFactory.CreateClient("DirectCastTV_HA");
                var json = JsonSerializer.Serialize(payload);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var resp = await client.PostAsync(url, content).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    _logger.LogDebug("DirectCastTV: HA webhook returned HTTP {StatusCode}", (int)resp.StatusCode);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "DirectCastTV: HA webhook POST failed (ignored to avoid stalling streams)");
            }
        });
    }
}
