using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetGameDocuments;

/// <summary>
/// Query to retrieve KB documents linked to a specific game.
/// Returns documents ordered by CreatedAt descending. <c>UserIsAdmin</c> lists every PDF of the game, for the
/// admin KB explorer (#5281), with the status of each index as written; anyone else gets the PDFs they may read that are
/// active for RAG, <c>indexed</c> only when the index is searchable (#5288).
/// </summary>
internal sealed record GetGameDocumentsQuery(
    Guid GameId,
    Guid UserId,
    bool UserIsAdmin
) : IQuery<IReadOnlyList<GameDocumentDto>>;
