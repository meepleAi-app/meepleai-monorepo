using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// Command to rebuild the RAPTOR (Recursive Abstractive Processing for Tree-Organized Retrieval)
/// hierarchical summary tree for the PDFs of a game's KB (<c>KbReindexScope.Pdfs</c>).
///
/// Two gates, in this order:
/// - #5341: who may rebuild the game's KB, the rule of the reindex (<c>KbReindexScope.MayReindexAsync</c>): its owner
///   for a private game, the staff (editor or above) for a catalog game. Anyone else: 403 Forbidden.
/// - The plan: a plan without the rebuild gets 403 with error code "TIER_FEATURE_LOCKED".
///
/// Implementation note: Synchronous execution in the request pipeline (#5341: no page calls it yet, #5268).
///
/// Issue #903: SG2 — KB lifecycle con re-index smoke test.
/// </summary>
/// <param name="GameId">The ID of the game whose RAPTOR tree should be rebuilt.</param>
/// <param name="UserId">The ID of the user triggering the rebuild: the owner a private game asks for, and whose plan is checked.</param>
/// <param name="UserRole">The role of who acts (the session's effective actor): the staff a catalog game asks for.</param>
internal record RebuildRaptorCommand(Guid GameId, Guid UserId, string? UserRole = null)
    : ICommand<KbJobResponse>;
