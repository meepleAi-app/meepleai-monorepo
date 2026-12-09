using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetGameDocuments;

/// <summary>
/// Query to retrieve KB documents linked to a specific game.
/// Returns documents ordered by CreatedAt descending. <c>UserIsAdmin</c> lists every PDF of the game, for the
/// admin KB explorer (#5281); anyone else gets the PDFs they may read.
/// </summary>
internal sealed record GetGameDocumentsQuery(
    Guid GameId,
    Guid UserId,
    bool UserIsAdmin
) : IQuery<IReadOnlyList<GameDocumentDto>>;
