using Api.BoundedContexts.GameManagement.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// Classifies text chunks from board game manuals into <see cref="GameBookRole"/> tags
/// (Tutorial, RulesReference, Narrative, Encounter, Lore, Setup). Multi-label allowed.
/// Heading-based heuristics first; LLM fallback for ambiguous chunks (D3).
/// </summary>
public interface IRoleClassifierService
{
    /// <summary>
    /// The heading rules, then the model for the chunks no rule recognises: their heading and the first 200 characters
    /// of their text go to it, through the gateway, which picks an external provider. Only for a public PDF (#5477).
    /// </summary>
    Task<IReadOnlyList<GameBookRole>> ClassifyAsync(
        IReadOnlyList<ChunkInput> chunks,
        CancellationToken cancellationToken);

    /// <summary>
    /// The heading rules only: nothing of the chunks leaves the system. A chunk no rule recognises gets
    /// <see cref="GameBookRole.RulesReference"/>, the value a failure of the model gives it in
    /// <see cref="ClassifyAsync"/>. For the chunks of a PDF that is not public (#5477, ADR-101 §12). Asynchronous like
    /// <see cref="ClassifyAsync"/>, so a caller treats the two alike.
    /// </summary>
    Task<IReadOnlyList<GameBookRole>> ClassifyByHeadingsAsync(
        IReadOnlyList<ChunkInput> chunks,
        CancellationToken cancellationToken);
}

/// <summary>
/// Input to role classification: heading breadcrumb (e.g. "Combat > Magic Combat")
/// and the chunk body text.
/// </summary>
public sealed record ChunkInput(string HeadingPath, string BodyText);
