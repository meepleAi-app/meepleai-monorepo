

#pragma warning disable MA0048 // File name must match type name - Contains Interface with supporting types
namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders;

/// <summary>
/// Supported embedding provider types per ADR-016 Phase 2. All of them are local (#5469).
/// </summary>
/// <remarks>
/// #5469 removed the external providers (<c>OpenRouterLarge</c> = 0, <c>OpenRouterSmall</c> = 1, <c>HuggingFaceBgeM3</c>
/// = 4). The numbers of the members left are fixed, so that a configuration that writes the provider as a number keeps
/// the same provider, and the numbers of the removed ones are never reused: <c>Embedding:Provider</c> is validated at
/// startup, and a number that no member carries stops it.
/// </remarks>
public enum EmbeddingProviderType
{
    /// <summary>
    /// Ollama with nomic-embed-text (768 dimensions, 8K context)
    /// Local development, free
    /// </summary>
    OllamaNomic = 2,

    /// <summary>
    /// Ollama with mxbai-embed-large (1024 dimensions, 512 context)
    /// Fallback option, free
    /// </summary>
    OllamaMxbai = 3,

    /// <summary>
    /// External embedding service (Python microservice)
    /// Offloads embedding generation to avoid OOM in API container
    /// Model: the service's own EMBEDDING_MODEL; the compose files run intfloat/multilingual-e5-base (768 dimensions),
    /// as GetModelName and GetDimensions say. HttpEmbeddingProvider still falls back to e5-large and 1024 when
    /// Embedding:Model and Embedding:Dimensions are unset (#5597).
    /// </summary>
    External = 5,
}

/// <summary>
/// Extension methods for EmbeddingProviderType
/// </summary>
public static class EmbeddingProviderTypeExtensions
{
    /// <summary>
    /// Get the model name for a provider type
    /// </summary>
    public static string GetModelName(this EmbeddingProviderType type) => type switch
    {
        EmbeddingProviderType.OllamaNomic => "nomic-embed-text",
        EmbeddingProviderType.OllamaMxbai => "mxbai-embed-large",
        EmbeddingProviderType.External => "intfloat/multilingual-e5-base",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown provider type")
    };

    /// <summary>
    /// Get the vector dimensions for a provider type
    /// </summary>
    public static int GetDimensions(this EmbeddingProviderType type) => type switch
    {
        EmbeddingProviderType.OllamaNomic => 768,
        EmbeddingProviderType.OllamaMxbai => 1024,
        EmbeddingProviderType.External => 768,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown provider type")
    };

    /// <summary>
    /// Get the maximum context tokens for a provider type
    /// </summary>
    public static int GetMaxContextTokens(this EmbeddingProviderType type) => type switch
    {
        EmbeddingProviderType.OllamaNomic => 8192,
        EmbeddingProviderType.OllamaMxbai => 512,
        EmbeddingProviderType.External => 8192,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown provider type")
    };

    /// <summary>
    /// Parse a string to EmbeddingProviderType
    /// </summary>
    public static EmbeddingProviderType? TryParse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.ToUpperInvariant() switch
        {
            "OLLAMANOMIC" or "OLLAMA_NOMIC" or "OLLAMA-NOMIC" or "OLLAMA" => EmbeddingProviderType.OllamaNomic,
            "OLLAMAMXBAI" or "OLLAMA_MXBAI" or "OLLAMA-MXBAI" => EmbeddingProviderType.OllamaMxbai,
            "EXTERNAL" or "EXTERNAL_SERVICE" or "PYTHON_SERVICE" => EmbeddingProviderType.External,
            _ => null
        };
    }
}
