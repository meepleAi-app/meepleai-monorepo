using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using MediatR;

namespace Api.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// Query to retrieve ledger state change history for a game session.
/// Issue #2405 - Ledger Mode state tracking
///
/// <para>🔴 Issue #5236: <paramref name="RequesterId"/> is positional with no default and comes from
/// the authenticated session. Only the session creator reads the history; for anyone else the
/// session is not found, like an unknown one.</para>
/// </summary>
/// <param name="SessionId">Game session ID</param>
/// <param name="RequesterId">Authenticated caller — must be the session creator.</param>
/// <param name="Limit">Maximum number of history entries to return (default 50)</param>
internal sealed record GetLedgerHistoryQuery(
    Guid SessionId,
    Guid RequesterId,
    int Limit = 50
) : IRequest<LedgerHistoryDto>;
