using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.SharedKernel.Infrastructure.Persistence;

namespace Api.BoundedContexts.GameManagement.Domain.Repositories;

/// <summary>
/// Repository interface for GameSession aggregate.
/// </summary>
internal interface IGameSessionRepository : IRepository<GameSession, Guid>
{
    /// <summary>
    /// Finds the OWNER'S active sessions (Setup, InProgress, Paused) on a specific game.
    ///
    /// <para>🔴 Issue #5230: <paramref name="ownerUserId"/> is required and has no default, as on
    /// <see cref="FindActiveAsync"/> (#4080). Without it <c>GET /api/v1/games/{gameId}/sessions/active</c>
    /// handed every user's active sessions on that game to anyone authenticated. Sessions whose
    /// <c>CreatedByUserId</c> is NULL belong to nobody and are returned to nobody.</para>
    /// </summary>
    Task<IReadOnlyList<GameSession>> FindActiveByGameIdAsync(Guid ownerUserId, Guid gameId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds EVERY user's sessions on a specific game.
    ///
    /// <para>⚠️ Issue #5230: this read is NOT scoped to a caller. Its one caller is
    /// <c>GetGameDetailsQueryHandler</c>, which reduces the rows to a play count and a last-played
    /// date for the catalog page. It must not back a list returned to a user: for that use
    /// <see cref="FindByOwnerAndGameIdAsync"/>, which is what <c>GET /api/v1/games/{id}/sessions</c>
    /// now does.</para>
    /// </summary>
    Task<IReadOnlyList<GameSession>> FindByGameIdAsync(Guid gameId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the OWNER'S sessions on a specific game, in every status.
    ///
    /// <para>🔴 Issue #5230: <paramref name="ownerUserId"/> is required and has no default, as on
    /// <see cref="FindActiveAsync"/> (#4080). Ownership is <c>CreatedByUserId</c>; sessions where it
    /// is NULL belong to nobody and are returned to nobody.</para>
    /// </summary>
    Task<IReadOnlyList<GameSession>> FindByOwnerAndGameIdAsync(Guid ownerUserId, Guid gameId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds sessions by player name.
    /// </summary>
    Task<IReadOnlyList<GameSession>> FindByPlayerNameAsync(string playerName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds the OWNER'S active sessions (Setup, InProgress, Paused) with pagination.
    ///
    /// <para>🔴 Issue #4080: <paramref name="ownerUserId"/> is required and has no default.
    /// This method used to take only pagination, so <c>GET /api/v1/sessions/active</c> handed
    /// every user's active sessions to anyone authenticated. An optional owner would restore
    /// that fail-open path for any caller that omits it.</para>
    ///
    /// <para>Ownership is <c>CreatedByUserId</c> — the only user link on this aggregate; see
    /// <c>GetActiveSessionsQuery</c> for why participation lives on <c>LiveGameSession</c>.
    /// Sessions whose <c>CreatedByUserId</c> is NULL (the column is nullable) belong to nobody
    /// and are therefore returned to nobody.</para>
    /// </summary>
    Task<IReadOnlyList<GameSession>> FindActiveAsync(Guid ownerUserId, int? limit = null, int? offset = null, CancellationToken cancellationToken = default);

    // #4080: the unscoped `CountActiveAsync()` was removed rather than given an owner
    // parameter. Its only caller was the paginated endpoint fixed in that issue, and an
    // unscoped count left in this interface is a fail-open waiting for its next caller —
    // it would both advertise unreachable pages and leak how many sessions exist overall.
    // Callers that need a per-user count use CountActiveByUserIdAsync below (#3070).

    /// <summary>
    /// Finds the OWNER'S session history (Completed, Abandoned) with filters and pagination.
    ///
    /// <para>🔴 Issue #5230: <paramref name="ownerUserId"/> is required and has no default, as on
    /// <see cref="FindActiveAsync"/> (#4080). This method used to take only filters and pagination,
    /// so <c>GET /api/v1/sessions/history</c> and <c>GET /api/v1/sessions/statistics</c> read every
    /// user's finished sessions. The owner filter is applied in SQL BEFORE <c>Skip</c>/<c>Take</c>:
    /// a page is a page of the owner's sessions, not a page of everyone's filtered afterwards.
    /// Sessions whose <c>CreatedByUserId</c> is NULL belong to nobody and are returned to nobody.</para>
    /// </summary>
    Task<IReadOnlyList<GameSession>> FindHistoryAsync(
        Guid ownerUserId,
        Guid? gameId = null,
        DateTime? startDate = null,
        DateTime? endDate = null,
        int? limit = null,
        int? offset = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts active sessions (Setup, InProgress, Paused) for a specific user.
    /// Issue #3070: Required for session quota enforcement.
    /// </summary>
    /// <param name="userId">The user ID to count sessions for</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Number of active sessions for the user</returns>
    Task<int> CountActiveByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds oldest active sessions for a specific user, ordered by StartedAt ascending.
    /// Issue #3671: Required for automatic session termination when quota exceeded.
    /// </summary>
    /// <param name="userId">The user ID to find sessions for</param>
    /// <param name="limit">Maximum number of sessions to return</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>List of oldest active sessions (tracked for updates, not AsNoTracking)</returns>
    Task<IReadOnlyList<GameSession>> FindOldestActiveByUserIdAsync(Guid userId, int limit, CancellationToken cancellationToken = default);
}
