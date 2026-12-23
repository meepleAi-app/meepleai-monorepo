using System.Collections.Generic;

namespace Api.Services.LlmClients;

/// <summary>
/// Abstraction for LLM provider clients (OpenRouter, Ollama, etc.)
/// ISSUE-958: Hybrid LLM architecture with provider abstraction
/// </summary>
internal interface ILlmClient
{
    /// <summary>
    /// Get the name of this LLM provider (e.g., "OpenRouter", "Ollama")
    /// </summary>
    string ProviderName { get; }

    /// <summary>
    /// #5466: whether the provider runs on machines we control. The gateway replaces what <c>PiiDetector</c> matches in
    /// the text it sends to every client that is not local (<c>HybridLlmService.RedactsFor</c>), so each client has to
    /// say which it is.
    /// There is no default body: a default would decide for a new client. <c>LlmClientLocalityTests</c> holds the value
    /// of every client.
    /// </summary>
    bool IsLocal { get; }

    /// <summary>
    /// #5476 D1: whether the provider is used only when something names it. <c>LlmProviderSelector</c> never adds such a
    /// provider by itself: it leaves it out of the registered clients it appends to the retry fallback after the catalog
    /// and <c>AI:FallbackChain</c>, and out of the other clients it tries when a circuit is open and no chain is
    /// configured.
    /// What still names it: the routing decision or a model id; in the retry fallback, an active catalog row or
    /// <c>AI:FallbackChain</c>; with a circuit open, <c>AI:FallbackChain</c>. A chain entry needs its own
    /// <c>AI:Providers</c> section, or validation fails at startup. The emergency pick of the first registered
    /// client (Ollama, in <c>KnowledgeBaseServiceExtensions</c>) does not look at it.
    /// No default body, as for <see cref="IsLocal"/>: <c>LlmClientExplicitChoiceTests</c> holds the value of every client.
    /// </summary>
    bool RequiresExplicitChoice { get; }

    /// <summary>
    /// Generate a chat completion response from this provider
    /// </summary>
    /// <param name="model">Model identifier (e.g., "openai/gpt-4o-mini", "llama3:8b")</param>
    /// <param name="systemPrompt">System-level instructions</param>
    /// <param name="userPrompt">User's input prompt</param>
    /// <param name="temperature">Sampling temperature (0.0-2.0)</param>
    /// <param name="maxTokens">Maximum tokens to generate</param>
    /// <param name="ct">Cancellation token</param>
    /// <returns>Completion result with response and usage metrics</returns>
    Task<LlmCompletionResult> GenerateCompletionAsync(
        string model,
        string systemPrompt,
        string userPrompt,
        double temperature,
        int maxTokens,
        CancellationToken ct = default);

    /// <summary>
    /// Generate a streaming chat completion response from this provider
    /// ISSUE-1725: Enhanced to return StreamChunk with usage metadata in final chunk
    /// </summary>
    /// <param name="model">Model identifier</param>
    /// <param name="systemPrompt">System-level instructions</param>
    /// <param name="userPrompt">User's input prompt</param>
    /// <param name="temperature">Sampling temperature</param>
    /// <param name="maxTokens">Maximum tokens to generate</param>
    /// <param name="ct">Cancellation token</param>
    /// <returns>Async stream of StreamChunks (content + optional usage metadata in final chunk)</returns>
    IAsyncEnumerable<StreamChunk> GenerateCompletionStreamAsync(
        string model,
        string systemPrompt,
        string userPrompt,
        double temperature,
        int maxTokens,
        CancellationToken ct = default);

    /// <summary>
    /// Check if this provider supports the specified model
    /// </summary>
    /// <param name="modelId">Model identifier to check</param>
    /// <returns>True if model is supported by this provider</returns>
    bool SupportsModel(string modelId);

    /// <summary>
    /// Lightweight reachability check using a metadata endpoint (no LLM inference).
    /// Ollama: GET /api/tags — OpenRouter: GET /api/v1/models
    /// </summary>
    Task<bool> CheckHealthAsync(CancellationToken ct = default);

    /// <summary>
    /// Whether this provider supports vision (image) content in messages.
    /// </summary>
    bool SupportsVision { get; }

    /// <summary>
    /// Generate a chat completion from multimodal messages (text + images).
    /// </summary>
    Task<LlmCompletionResult> GenerateCompletionAsync(
        string model,
        IReadOnlyList<LlmMessage> messages,
        double temperature,
        int maxTokens,
        CancellationToken ct = default);

    /// <summary>
    /// Generate a streaming chat completion from multimodal messages (text + images).
    /// </summary>
    IAsyncEnumerable<StreamChunk> GenerateCompletionStreamAsync(
        string model,
        IReadOnlyList<LlmMessage> messages,
        double temperature,
        int maxTokens,
        CancellationToken ct = default);

    /// <summary>
    /// ADR-097: una chiamata di chat con strumenti, non in streaming. Il risultato porta il testo
    /// (vuoto se il modello chiede solo strumenti) e le chiamate in <see cref="LlmCompletionResult.ToolCalls"/>.
    /// </summary>
    Task<LlmCompletionResult> ChatAsync(
        string model,
        IReadOnlyList<LlmChatMessage> messages,
        IReadOnlyList<LlmToolDefinition> tools,
        double temperature,
        int maxTokens,
        CancellationToken ct = default);
}
