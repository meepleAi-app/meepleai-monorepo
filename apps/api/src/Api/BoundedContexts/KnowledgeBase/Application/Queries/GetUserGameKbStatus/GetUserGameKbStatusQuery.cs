using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries.GetUserGameKbStatus;

/// <summary>
/// Query to retrieve the KB indexing status for a specific game as seen by a regular user.
/// KB-03: Returns document count, coverage score, coverage level, and suggested questions.
/// Issue #1529: Extended with chunk/embedding counts, last-reindex/RAPTOR timestamps,
/// and lifetime/last-7-days cost aggregates to power the KB Hub presentational components
/// that #1481 (PR #1528) wired only partially.
/// </summary>
/// <param name="GameId">The catalog game. A private game's id reveals nothing: the route checks no ownership (#4244).</param>
/// <param name="UserId">
/// Who asks (#5288): the KB is the PDFs the answers read for them — the public ones and theirs (#5281, ADR-101) — as for
/// the session gate (<c>GetKbReadinessQuery</c>), so the badge cannot say "KB available" when the session would refuse.
/// </param>
/// <param name="UserRole">
/// #5332: the role of who acts (the session's effective actor), for <see cref="UserGameKbStatusDto.CanReindex"/>.
/// </param>
internal sealed record GetUserGameKbStatusQuery(Guid GameId, Guid UserId, string? UserRole = null)
    : IQuery<UserGameKbStatusDto>;

/// <summary>
/// DTO representing the KB status for a game.
///
/// Issue #1529 deferred fields (additive, backward-compatible — never reorder or
/// rename pre-existing fields):
/// - <see cref="ChunksCount"/> / <see cref="EmbeddingsCount"/>: 0 when KB is not yet indexed.
///   Embeddings derive 1:1 from chunks via pgvector (every text chunk gets one embedding row).
/// - <see cref="LastReindexAt"/>: <c>null</c> when the requester has no searchable index for
///   this game; otherwise <c>MAX(VectorDocument.IndexedAt)</c> over those indexes.
/// - #5288: <see cref="IsIndexed"/>, <see cref="DocumentCount"/>, <see cref="ChunksCount"/>,
///   <see cref="EmbeddingsCount"/> and <see cref="LastReindexAt"/> describe the requester's searchable
///   indexes only — the PDFs the answers read for them (visible, active, completed, at least one chunk),
///   the set of the session gate.
/// - <see cref="RaptorLastRebuildAt"/>: <c>null</c> when RAPTOR tree has never been built;
///   otherwise <c>MAX(RaptorSummary.CreatedAt)</c> across all tree levels for the game.
/// - <see cref="LifetimeCostUsd"/>: <c>0.00m</c> placeholder. Per-game cost attribution does
///   not yet exist (LlmCostLogEntity has no GameId column); the field is wired as constant
///   <c>0.00m</c> so the FE Sparkline + KB cost card can be lit without a contract change
///   once attribution is added (tracked as a follow-up for a future BE iteration).
/// - <see cref="CostHistoryLast7Days"/>: empty array <c>[]</c> when no cost data exists for
///   this game (same root cause as <see cref="LifetimeCostUsd"/>). Per spec, <c>[]</c> means
///   "no data ever" while <c>[0,0,0,0,0,0,0]</c> would mean "KB used but zero cost in last 7
///   days" — we cannot currently distinguish, so we return <c>[]</c>.
/// - #5332: <see cref="CanReindex"/> says whether the requester may rebuild this KB, by the rule of
///   <c>POST /games/{id}/kb/reindex</c> (<c>KbReindexScope.MayReindexAsync</c>): the hub shows «Re-index all» only to
///   them, and does not copy the rule.
/// </summary>
internal sealed record UserGameKbStatusDto(
    Guid GameId,
    bool IsIndexed,
    int DocumentCount,
    int CoverageScore,
    string CoverageLevel,
    List<string> SuggestedQuestions,
    int ChunksCount,
    int EmbeddingsCount,
    DateTime? LastReindexAt,
    DateTime? RaptorLastRebuildAt,
    decimal LifetimeCostUsd,
    IReadOnlyList<decimal> CostHistoryLast7Days,
    bool CanReindex = false);
