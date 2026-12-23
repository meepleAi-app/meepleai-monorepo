using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.Helpers;
using Api.Infrastructure.Security;

#pragma warning disable MA0048 // File name must match type name - Contains Interface with supporting types
namespace Api.Services.LlmClients;

/// <summary>
/// LLM client for Ollama local models (default: http://ollama:11434)
/// ISSUE-958: Hybrid LLM architecture - Ollama provider for cost-effective inference
/// </summary>
/// <remarks>
/// Ollama provides OpenAI-compatible API format for local model inference.
/// Supports models like llama3:8b, llama3.1:8b, mistral, etc.
/// Used for anonymous/low-tier users or A/B testing traffic routing.
/// </remarks>
internal class OllamaLlmClient : ILlmClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<OllamaLlmClient> _logger;
    private readonly ILlmCostCalculator _costCalculator;

    // Hardcoded defaults for Ollama
    private const int DefaultTimeoutSeconds = 120; // Higher timeout for cold-start model loading

    public string ProviderName => "Ollama";

    /// <summary>
    /// #5466: local, so the gateway sends it the text as written. This assumes that <c>OLLAMA_URL</c> (or
    /// <c>OllamaUrl</c>) points at an Ollama we run, as the default <c>http://ollama:11434</c> of the compose stack
    /// does: no configuration in the repository points it at an external host. It also assumes that the models run
    /// there: an Ollama cloud model (a tag ending in <c>-cloud</c>, or the bare tag <c>:cloud</c>) runs on ollama.com,
    /// and nothing here stops one from being configured. An Ollama run by someone else, or a cloud model, would
    /// receive personal data unredacted.
    /// </summary>
    public bool IsLocal => true;

    public bool RequiresExplicitChoice => false;

    public OllamaLlmClient(
        IHttpClientFactory httpClientFactory,
        IConfiguration config,
        ILlmCostCalculator costCalculator,
        ILogger<OllamaLlmClient> logger)
    {
        _httpClient = httpClientFactory.CreateClient("Ollama");
        _logger = logger;
        _costCalculator = costCalculator;

        // S1075: Default Ollama URL extracted to const
#pragma warning disable S1075 // URIs should not be hardcoded - Default/Fallback value
        const string DefaultOllamaUrl = "http://ollama:11434";
#pragma warning restore S1075

        // Configure Ollama endpoint - check multiple config keys for flexibility
        // Docker uses OLLAMA_URL env var, appsettings.json may use OllamaUrl
        var ollamaUrl = config["OLLAMA_URL"] ?? config["OllamaUrl"] ?? DefaultOllamaUrl;
        _httpClient.BaseAddress = new Uri(ollamaUrl);
        _httpClient.Timeout = TimeSpan.FromSeconds(DefaultTimeoutSeconds);

        _logger.LogInformation("OllamaLlmClient initialized with endpoint: {OllamaUrl} (zero cost - self-hosted)", ollamaUrl);
    }

    /// <inheritdoc/>
    public bool SupportsModel(string modelId)
    {
        // Ollama models don't have provider prefix (e.g., "llama3:8b", not "ollama/llama3:8b")
        // Exclude IDs with explicit provider prefix ("openai/...", etc.) and known native IDs of
        // other providers (e.g., "deepseek-chat") so the FirstOrDefault routing in
        // HybridLlmService / LlmProviderFactory does not misroute to Ollama.
        if (modelId.Contains('/'))
        {
            return false;
        }
        if (modelId.StartsWith("deepseek-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        // Reject bare cloud-provider model ids (e.g. "claude-haiku-4-5-20251001", "gpt-4o").
        // Without this, an agent misconfigured with an unprefixed Anthropic/OpenAI model id
        // silently routes here (catch-all) and returns an empty completion, so the caller
        // falls back to dumping raw retrieved chunks. Rejecting makes GetClientForModel raise
        // a loud "no client supports model" error that surfaces the misconfiguration instead.
        // Shared with the agent-definition validators so routing rules cannot drift.
        foreach (var prefix in LlmModelRouting.BareCloudProviderPrefixes)
        {
            if (modelId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    /// <inheritdoc/>
    public async Task<LlmCompletionResult> GenerateCompletionAsync(
        string model,
        string systemPrompt,
        string userPrompt,
        double temperature,
        int maxTokens,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userPrompt))
        {
            return LlmCompletionResult.CreateFailure("No user prompt provided");
        }

        try
        {
            using var httpRequest = CreateChatRequest(model, systemPrompt, userPrompt, temperature, maxTokens, stream: false);

            _logger.LogInformation("Generating Ollama completion using {Model} (temp={Temperature}, max_tokens={MaxTokens})",
                model, temperature, maxTokens);

            using var response = await _httpClient.SendAsync(httpRequest, ct).ConfigureAwait(false);
            return await HandleCompletionResponseAsync(response, model, systemPrompt, userPrompt, ct).ConfigureAwait(false);
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogError(ex, "Ollama completion timed out");
            return LlmCompletionResult.CreateFailure("Request timed out");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP request failed during Ollama completion");
            return LlmCompletionResult.CreateFailure($"HTTP error: {ex.Message}");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to deserialize Ollama response");
            return LlmCompletionResult.CreateFailure("Invalid response format");
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // SERVICE BOUNDARY: Wraps unexpected Ollama API errors into domain-friendly LlmCompletionResult
#pragma warning restore S125
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error during Ollama completion");
            return LlmCompletionResult.CreateFailure($"Error: {ex.Message}");
        }
#pragma warning restore CA1031
    }

    private HttpRequestMessage CreateChatRequest(
        string model,
        string systemPrompt,
        string userPrompt,
        double temperature,
        int maxTokens,
        bool stream)
    {
        var messages = new List<object>();

        if (!string.IsNullOrWhiteSpace(systemPrompt))
        {
            messages.Add(new { role = "system", content = systemPrompt });
        }

        messages.Add(new { role = "user", content = userPrompt });

        var requestPayload = new
        {
            model = model,
            messages = messages,
            options = new
            {
                temperature = temperature,
                num_predict = maxTokens
            },
            stream = stream
        };

        var json = JsonSerializer.Serialize(requestPayload);
        return new HttpRequestMessage(HttpMethod.Post, "api/chat")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private async Task<LlmCompletionResult> HandleCompletionResponseAsync(
        HttpResponseMessage response,
        string model,
        string systemPrompt,
        string userPrompt,
        CancellationToken ct)
    {
        // CodeQL: cs/cleartext-storage-of-sensitive-information — response body is read for
        // deserialization and error logging (masked via DataMasking.MaskResponseBody). Suppressing as by-design.
        var responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            // Explicit detection: model not found (HTTP 404 with "model" mentioned in body).
            // Surface a distinctive error guiding operators to pull the missing model so the
            // RAG pipeline does not return silent empty responses.
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound
                && responseBody.Contains("model", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogError(
                    "Ollama model '{Model}' not found on server. Install with: ollama pull {Model}",
                    model, model);
                return LlmCompletionResult.CreateFailure(
                    $"LLM model '{model}' is not available on the Ollama server. Run 'ollama pull {model}' on the server.");
            }

            _logger.LogError("Ollama API error: {Status} - {Body}", response.StatusCode, DataMasking.MaskResponseBody(responseBody));
            return LlmCompletionResult.CreateFailure($"Ollama API error: {(int)response.StatusCode} ({response.StatusCode})");
        }

        var chatResponse = JsonSerializer.Deserialize<OllamaChatResponse>(responseBody);

        if (chatResponse?.Message == null)
        {
            return LlmCompletionResult.CreateFailure("No response returned from Ollama");
        }

        var assistantMessage = chatResponse.Message.Content ?? string.Empty;
        var estimatedPromptTokens = EstimateTokenCount(systemPrompt + userPrompt);
        var estimatedCompletionTokens = EstimateTokenCount(assistantMessage);

        var usage = new LlmUsage(
            estimatedPromptTokens,
            estimatedCompletionTokens,
            estimatedPromptTokens + estimatedCompletionTokens);

        var costCalculation = _costCalculator.CalculateCost(
            model,
            ProviderName,
            usage.PromptTokens,
            usage.CompletionTokens);

        var cost = new LlmCost
        {
            InputCost = costCalculation.InputCost,
            OutputCost = costCalculation.OutputCost,
            ModelId = model,
            Provider = ProviderName,
            PricingStatus = costCalculation.PricingStatus
        };

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["model"] = chatResponse.Model ?? model,
            ["provider"] = "Ollama",
            ["cost_usd"] = "0.000000"
        };

        if (!string.IsNullOrWhiteSpace(chatResponse.DoneReason))
        {
            metadata["finish_reason"] = chatResponse.DoneReason;
        }

        _logger.LogInformation("Successfully generated Ollama completion (cost: $0 - self-hosted)");

        return LlmCompletionResult.CreateSuccess(assistantMessage, usage, cost, metadata);
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<StreamChunk> GenerateCompletionStreamAsync(
        string model,
        string systemPrompt,
        string userPrompt,
        double temperature,
        int maxTokens,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userPrompt))
        {
            _logger.LogWarning("Empty user prompt provided for Ollama streaming completion");
            yield break;
        }

        using var httpRequest = CreateChatRequest(model, systemPrompt, userPrompt, temperature, maxTokens, stream: true);

        _logger.LogInformation("Starting Ollama streaming completion using {Model} (temp={Temperature}, max_tokens={MaxTokens})",
            model, temperature, maxTokens);

        HttpResponseMessage? response = null;

        try
        {
            response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                // CodeQL: cs/cleartext-storage-of-sensitive-information — error body is masked before logging
                var errorBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                _logger.LogError("Ollama streaming API error: {Status} - {Body}", response.StatusCode, DataMasking.MaskResponseBody(errorBody));
                response.Dispose();
                yield break;
            }
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP request failed initiating Ollama streaming");
            response?.Dispose();
            yield break;
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogError(ex, "Ollama streaming request timed out");
            response?.Dispose();
            yield break;
        }
#pragma warning disable CA1031 // Do not catch general exception types
#pragma warning disable S125 // Sections of code should not be commented out
        // SERVICE BOUNDARY: Streaming generator boundary - must handle all errors gracefully
#pragma warning restore S125
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error initiating Ollama streaming");
            response?.Dispose();
            yield break;
        }
#pragma warning restore CA1031

        await foreach (var chunk in ProcessStreamResponseAsync(response, model, ct).ConfigureAwait(false))
        {
            yield return chunk;
        }
    }

    private async IAsyncEnumerable<StreamChunk> ProcessStreamResponseAsync(
        HttpResponseMessage response,
        string model,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using (response)
        {
            using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var reader = new StreamReader(stream);

            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);

                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                // Ollama streams JSON objects line-by-line (not SSE format)
                OllamaStreamChunk? chunk = null;
                try
                {
                    chunk = JsonSerializer.Deserialize<OllamaStreamChunk>(line);
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Failed to parse Ollama streaming chunk: {Data}", LogSanitizer.Sanitize(line));
                    continue;
                }

                // Regular content chunk (process first, even if done=true)
                var delta = chunk?.Message?.Content;
                var hasContent = !string.IsNullOrEmpty(delta);

                if (hasContent)
                {
                    yield return new StreamChunk(Content: delta);
                }

                // ISSUE-1725: Check if this is the final chunk (done=true)
                if (chunk?.Done is true)
                {
                    // Final chunk - may contain usage metadata
                    if (chunk.PromptEvalCount.HasValue && chunk.EvalCount.HasValue)
                    {
                        var totalTokens = chunk.PromptEvalCount.Value + chunk.EvalCount.Value;
                        var usage = new LlmUsage(
                            chunk.PromptEvalCount.Value,
                            chunk.EvalCount.Value,
                            totalTokens);

                        var cost = _costCalculator.CalculateCost(
                            chunk.Model ?? model,
                            ProviderName,
                            usage.PromptTokens,
                            usage.CompletionTokens);

                        var llmCost = new LlmCost
                        {
                            InputCost = cost.InputCost,
                            OutputCost = cost.OutputCost,
                            ModelId = chunk.Model ?? model,
                            Provider = ProviderName,
                            PricingStatus = cost.PricingStatus
                        };

                        _logger.LogInformation(
                            "Ollama streaming usage: {PromptTokens}p + {CompletionTokens}c = {TotalTokens}t (${TotalCost:F6})",
                            usage.PromptTokens, usage.CompletionTokens, usage.TotalTokens, llmCost.TotalCost);

                        yield return new StreamChunk(
                            Content: null,
                            Usage: usage,
                            Cost: llmCost,
                            IsFinal: true,
                            FinishReason: "stop");
                    }
                    else
                    {
                        // Done but no usage metadata (fallback)
                        _logger.LogWarning("Ollama streaming finished without usage metadata");
                    }

                    _logger.LogInformation("Ollama streaming completion finished");
                    break; // Exit after processing final chunk
                }
            }
        }
    }

    /// <inheritdoc/>
    public bool SupportsVision => false;

    /// <inheritdoc/>
    public Task<LlmCompletionResult> GenerateCompletionAsync(
        string model,
        IReadOnlyList<LlmMessage> messages,
        double temperature,
        int maxTokens,
        CancellationToken ct = default)
    {
        return Task.FromResult(LlmCompletionResult.CreateFailure("Ollama provider does not support multimodal (vision) messages"));
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<StreamChunk> GenerateCompletionStreamAsync(
        string model,
        IReadOnlyList<LlmMessage> messages,
        double temperature,
        int maxTokens,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        yield return new StreamChunk(null, Usage: LlmUsage.Empty, IsFinal: true);
        await Task.CompletedTask.ConfigureAwait(false); // Ollama does not support vision streaming
    }

    /// <inheritdoc/>
    public async Task<LlmCompletionResult> ChatAsync(
        string model,
        IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolDefinition> tools,
        double temperature,
        int maxTokens,
        CancellationToken ct = default)
    {
        if (messages.Count == 0)
        {
            return LlmCompletionResult.CreateFailure("No messages provided");
        }

        try
        {
            var payload = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["model"] = model,
                ["messages"] = messages.Select(OllamaMessagePayload).ToList(),
                ["options"] = new { temperature, num_predict = maxTokens },
                ["stream"] = false,
            };
            if (tools.Count > 0)
            {
                payload["tools"] = tools.Select(t => (object)new
                {
                    type = "function",
                    function = new { name = t.Name, description = t.Description, parameters = SingleTypeSchema(t.ParametersSchema) },
                }).ToList();
            }

            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "api/chat")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            };
            using var response = await _httpClient.SendAsync(httpRequest, ct).ConfigureAwait(false);
            var responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("Ollama tool chat error: {Status} - {Body}", response.StatusCode, DataMasking.MaskResponseBody(responseBody));
                return LlmCompletionResult.CreateFailure($"Ollama API error: {(int)response.StatusCode} ({response.StatusCode})");
            }

            var chatResponse = JsonSerializer.Deserialize<OllamaChatResponse>(responseBody);
            if (chatResponse?.Message == null)
            {
                return LlmCompletionResult.CreateFailure("No response returned from Ollama");
            }

            var text = chatResponse.Message.Content ?? string.Empty;
            var calls = (chatResponse.Message.ToolCalls ?? [])
                .Where(c => c.Function is not null && !string.IsNullOrWhiteSpace(c.Function.Name))
                .Select(c => new LlmToolCall(
                    // Ollama non dà id: uno univoco per chiamata, così due giri non si confondono.
                    $"call_{Guid.NewGuid():N}",
                    c.Function!.Name,
                    c.Function.Arguments.ValueKind == JsonValueKind.Object ? c.Function.Arguments.GetRawText() : "{}"))
                .ToList();

            var promptTokens = EstimateTokenCount(string.Join(' ', messages.Select(m => m.Content ?? string.Empty)));
            var completionTokens = EstimateTokenCount(text) + calls.Sum(c => EstimateTokenCount(c.ArgumentsJson));
            var cost = _costCalculator.CalculateCost(model, ProviderName, promptTokens, completionTokens);

            return LlmCompletionResult.CreateSuccess(
                text,
                new LlmUsage(promptTokens, completionTokens, promptTokens + completionTokens),
                new LlmCost
                {
                    InputCost = cost.InputCost,
                    OutputCost = cost.OutputCost,
                    ModelId = model,
                    Provider = ProviderName,
                    PricingStatus = cost.PricingStatus,
                },
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["model"] = chatResponse.Model ?? model,
                    ["provider"] = "Ollama",
                    ["cost_usd"] = "0.000000",
                }) with { ToolCalls = calls };
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogError(ex, "Ollama tool chat timed out");
            return LlmCompletionResult.CreateFailure("Request timed out");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "HTTP request failed during Ollama tool chat");
            return LlmCompletionResult.CreateFailure($"HTTP error: {ex.Message}");
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "Failed to deserialize Ollama tool chat response");
            return LlmCompletionResult.CreateFailure("Invalid response format");
        }
    }

    /// <summary>
    /// Ollama vuole gli argomenti come oggetto e il nome dello strumento sul messaggio del risultato,
    /// non l'id della chiamata.
    /// </summary>
    private static Dictionary<string, object?> OllamaMessagePayload(LlmChatMessage message)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["role"] = message.Role,
            ["content"] = message.Content ?? string.Empty,
        };

        if (string.Equals(message.Role, LlmChatRoles.Tool, StringComparison.Ordinal) && message.ToolName is not null)
        {
            payload["tool_name"] = message.ToolName;
        }

        if (message.ToolCalls is { Count: > 0 } calls)
        {
            payload["tool_calls"] = calls.Select(c => new
            {
                function = new { name = c.Name, arguments = ParseArguments(c.ArgumentsJson) },
            }).ToList();
        }

        return payload;
    }

    private static readonly JsonElement EmptyArguments = CreateEmptyArguments();

    private static JsonElement CreateEmptyArguments()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Ollama legge il `type` di un parametro come stringa. L'array con cui JSON Schema descrive un parametro
    /// opzionale (`["string","null"]`, quello che M.E.AI genera per un `string?`) gli fa rifiutare l'intera
    /// richiesta con 400. Di ogni array resta il primo tipo non nullo: l'opzionalità sta già in `required`.
    /// </summary>
    private static JsonNode? SingleTypeSchema(JsonElement schema)
    {
        var node = JsonNode.Parse(schema.GetRawText());
        CollapseTypeArrays(node);
        return node;
    }

    private static void CollapseTypeArrays(JsonNode? node)
    {
        if (node is JsonArray items)
        {
            foreach (var item in items)
            {
                CollapseTypeArrays(item);
            }

            return;
        }

        if (node is not JsonObject schema)
        {
            return;
        }

        if (schema["type"] is JsonArray types)
        {
            schema["type"] = types
                .Select(t => t is JsonValue value && value.TryGetValue<string>(out var name) ? name : null)
                .FirstOrDefault(name => name is not null && !string.Equals(name, "null", StringComparison.Ordinal))
                ?? "string";
        }

        foreach (var child in schema.Select(property => property.Value).ToList())
        {
            CollapseTypeArrays(child);
        }
    }

    private static JsonElement ParseArguments(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return EmptyArguments;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : EmptyArguments;
        }
        catch (JsonException)
        {
            return EmptyArguments;
        }
    }

    /// <inheritdoc/>
    public async Task<bool> CheckHealthAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync("api/tags", ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Ollama health check failed");
            return false;
        }
    }

    /// <summary>
    /// Estimate token count using word-based heuristic (~0.75 tokens per word)
    /// </summary>
    private static int EstimateTokenCount(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        var wordCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return (int)(wordCount * 0.75);
    }
}

// Ollama API response models
internal record OllamaChatResponse
{
    [JsonPropertyName("model")]
    public string? Model { get; init; }

    [JsonPropertyName("message")]
    public OllamaMessage? Message { get; init; }

    [JsonPropertyName("done_reason")]
    public string? DoneReason { get; init; }

    [JsonPropertyName("done")]
    public bool Done { get; init; }
}

internal record OllamaMessage
{
    [JsonPropertyName("role")]
    public string? Role { get; init; }

    [JsonPropertyName("content")]
    public string? Content { get; init; }

    [JsonPropertyName("tool_calls")]
    public List<OllamaToolCall>? ToolCalls { get; init; }
}

internal record OllamaToolCall
{
    [JsonPropertyName("function")]
    public OllamaToolFunction? Function { get; init; }
}

internal record OllamaToolFunction
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("arguments")]
    public JsonElement Arguments { get; init; }
}

// Streaming response models
internal record OllamaStreamChunk
{
    [JsonPropertyName("model")]
    public string? Model { get; init; }

    [JsonPropertyName("message")]
    public OllamaMessage? Message { get; init; }

    [JsonPropertyName("done")]
    public bool Done { get; init; }

    /// <summary>
    /// ISSUE-1725: Usage metadata in final chunk (when done=true)
    /// Ollama provides eval_count (completion), prompt_eval_count (prompt)
    /// </summary>
    [JsonPropertyName("prompt_eval_count")]
    public int? PromptEvalCount { get; init; }

    [JsonPropertyName("eval_count")]
    public int? EvalCount { get; init; }
}
