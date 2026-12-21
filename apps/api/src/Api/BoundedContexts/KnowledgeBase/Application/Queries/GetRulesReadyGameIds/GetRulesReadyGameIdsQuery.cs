using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetRulesReadyGameIds;

/// <summary>
/// #5464: which of these games have their rules ready for the caller — the green dot of the library home. The answer is
/// the ids, among those asked, that <see cref="GetKnowledgeBaseStatusQueryHandler"/> would call ready for the same user
/// and role: the game page's band says «Regole pronte» when that handler answers non-null, with no
/// <c>ReadinessErrorCode</c> and at least one indexed PDF the caller can read.
/// </summary>
/// <remarks>
/// The catalog games and the caller's private games come apart because the two sit under different columns of a PDF
/// (<c>SharedGameId</c>, <c>PrivateGameId</c>) and have different access rules, and the caller already knows which is
/// which: the library holds both kinds.
/// </remarks>
/// <param name="UserId">The caller: whose own PDFs they may read, whose library and private games count.</param>
/// <param name="UserRole">The caller's role, as in <see cref="GetKnowledgeBaseStatusQuery"/>; unknown reads as a user.</param>
/// <param name="SharedGameIds">Catalog games asked about.</param>
/// <param name="PrivateGameIds">Private games asked about.</param>
internal sealed record GetRulesReadyGameIdsQuery(
    Guid UserId,
    string UserRole,
    IReadOnlyCollection<Guid> SharedGameIds,
    IReadOnlyCollection<Guid> PrivateGameIds)
    : IQuery<IReadOnlySet<Guid>>;
