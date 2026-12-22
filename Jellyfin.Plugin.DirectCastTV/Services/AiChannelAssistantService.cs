using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DirectCastTV.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.DirectCastTV.Services;

public class AiTestResult
{
    public bool Ok { get; set; }
    public string ChatUrl { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public long LatencyMs { get; set; }
    public List<string> AvailableModels { get; set; } = new();
}

public class AiChannelAssistantService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly VirtualScheduleService _virtualSchedule;
    private readonly ILogger<AiChannelAssistantService> _logger;

    public AiChannelAssistantService(
        IHttpClientFactory httpClientFactory,
        VirtualScheduleService virtualSchedule,
        ILogger<AiChannelAssistantService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _virtualSchedule = virtualSchedule;
        _logger = logger;
    }

    private static string ResolveChatUrl(string endpoint)
    {
        endpoint = (endpoint ?? string.Empty).Trim().TrimEnd('/');
        if (endpoint.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return endpoint;
        }
        if (endpoint.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            return $"{endpoint}/chat/completions";
        }
        return $"{endpoint}/v1/chat/completions";
    }

    private static string ResolveBaseUrl(string endpoint)
    {
        endpoint = (endpoint ?? string.Empty).Trim().TrimEnd('/');
        if (endpoint.EndsWith("/v1/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return endpoint[..^"/v1/chat/completions".Length];
        }
        if (endpoint.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return endpoint[..^"/chat/completions".Length];
        }
        if (endpoint.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
        {
            return endpoint[..^"/v1".Length];
        }
        return endpoint;
    }

    public async Task<AiTestResult> TestConnectionAsync(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("Plugin configuration not initialized.");

        var baseUrl = ResolveBaseUrl(config.AiEndpointUrl);
        var chatUrl = ResolveChatUrl(config.AiEndpointUrl);
        var model = string.IsNullOrWhiteSpace(config.AiModel) ? "llama3.2" : config.AiModel.Trim();
        var result = new AiTestResult { ChatUrl = chatUrl, Model = model };

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            result.Message = "Endpoint URL is empty.";
            return result;
        }

        var client = _httpClientFactory.CreateClient("DirectCastTV_AI");
        var sw = Stopwatch.StartNew();

        // 1. Try listing models from /v1/models (works for LiteLLM and Ollama OpenAI compat)
        try
        {
            using var modelsReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/v1/models");
            if (!string.IsNullOrWhiteSpace(config.AiApiKey))
            {
                modelsReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.AiApiKey.Trim());
            }

            using var modelsResp = await client.SendAsync(modelsReq, cancellationToken).ConfigureAwait(false);
            if (modelsResp.IsSuccessStatusCode)
            {
                var body = await modelsResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (var m in data.EnumerateArray())
                    {
                        if (m.TryGetProperty("id", out var idProp))
                        {
                            var id = idProp.GetString();
                            if (!string.IsNullOrWhiteSpace(id)) result.AvailableModels.Add(id);
                        }
                    }
                }
            }
        }
        catch
        {
            // Continue to chat test
        }

        // 2. Send a tiny chat completion test
        try
        {
            var payload = new
            {
                model,
                temperature = 0,
                max_tokens = 12,
                messages = new[] { new { role = "user", content = "Reply with OK only." } }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, chatUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            if (!string.IsNullOrWhiteSpace(config.AiApiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.AiApiKey.Trim());
            }

            using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
            var raw = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            sw.Stop();
            result.LatencyMs = sw.ElapsedMilliseconds;

            if (!resp.IsSuccessStatusCode)
            {
                result.Message = $"HTTP {(int)resp.StatusCode} from {chatUrl}: {(raw.Length > 300 ? raw[..300] : raw)}";
                return result;
            }

            using var doc = JsonDocument.Parse(raw);
            var reply = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString()?.Trim() ?? "(empty)";

            result.Ok = true;
            result.Message = $"Connected in {result.LatencyMs}ms. Model replied: \"{reply}\"";
            return result;
        }
        catch (Exception ex)
        {
            sw.Stop();
            result.LatencyMs = sw.ElapsedMilliseconds;
            result.Message = $"Failed connecting to {chatUrl}: {ex.Message}";
            return result;
        }
    }

    public async Task<VirtualChannelConfig> GenerateChannelAsync(string prompt, string nextChannelNumber, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("Plugin configuration not initialized.");

        if (!config.AiEnabled)
        {
            throw new InvalidOperationException("AI Channel Builder is disabled. Check 'Enable AI Channel Builder' first.");
        }

        var chatUrl = ResolveChatUrl(config.AiEndpointUrl);
        if (string.IsNullOrWhiteSpace(config.AiEndpointUrl))
        {
            throw new InvalidOperationException("AI Endpoint URL is empty.");
        }

        var collections = string.Join(", ", _virtualSchedule.GetAvailableCollections());
        var playlists = string.Join(", ", _virtualSchedule.GetAvailablePlaylists());
        var genres = string.Join(", ", _virtualSchedule.GetAvailableGenres());

        var systemPrompt =
            "You create Jellyfin Live TV virtual channel configurations. "
            + "Return ONLY a raw JSON object (no markdown fences, no commentary) with keys: "
            + "Name (string), SourceType (\"Auto\"|\"Collection\"|\"Playlist\"), SourceName (string), "
            + "IncludeItemTypes (\"Movie\"|\"Episode\"|\"Movie,Episode\"), GenreFilter (comma-separated string), "
            + "KeywordFilter (comma-separated string), SortOrder (\"Shuffle\"|\"DateCreatedDesc\"), "
            + "MinYear (int or null), MaxYear (int or null), EpisodeNumberFilter (int or null), LogoColor (hex like \"#2563eb\"). "
            + $"Available Collections: [{collections}]. "
            + $"Available Playlists: [{playlists}]. "
            + $"Available Genres: [{genres}].";

        var requestBody = new
        {
            model = string.IsNullOrWhiteSpace(config.AiModel) ? "llama3.2" : config.AiModel.Trim(),
            temperature = 0.2,
            messages = new[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = prompt }
            }
        };

        var client = _httpClientFactory.CreateClient("DirectCastTV_AI");
        using var req = new HttpRequestMessage(HttpMethod.Post, chatUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(requestBody), Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(config.AiApiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.AiApiKey.Trim());
        }

        using var resp = await client.SendAsync(req, cancellationToken).ConfigureAwait(false);
        var rawResponse = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("DirectCastTV AI call failed ({Status}): {Body}", resp.StatusCode, rawResponse);
            throw new InvalidOperationException($"AI endpoint returned {(int)resp.StatusCode} from {chatUrl}: {(rawResponse.Length > 300 ? rawResponse[..300] : rawResponse)}");
        }

        using var doc = JsonDocument.Parse(rawResponse);
        var content = doc.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message")
            .GetProperty("content")
            .GetString() ?? "{}";

        // Extract JSON object even if the model wrapped it in text or fences
        var firstBrace = content.IndexOf('{');
        var lastBrace = content.LastIndexOf('}');
        if (firstBrace >= 0 && lastBrace > firstBrace)
        {
            content = content[firstBrace..(lastBrace + 1)];
        }

        var generated = JsonSerializer.Deserialize<VirtualChannelConfig>(content, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? new VirtualChannelConfig();

        generated.Id = $"ch_ai_{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
        generated.ChannelNumber = nextChannelNumber;
        generated.Enabled = true;
        generated.ShuffleDeterministic = !string.Equals(generated.SortOrder, "DateCreatedDesc", StringComparison.OrdinalIgnoreCase);
        generated.RandomSeed = new Random().Next(1, 9999);
        if (string.IsNullOrWhiteSpace(generated.Name)) generated.Name = "AI Channel";
        if (string.IsNullOrWhiteSpace(generated.LogoColor)) generated.LogoColor = "#7c3aed";

        return generated;
    }
}
