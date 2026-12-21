using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Persistence;
using Api.SharedKernel.Application;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries;

/// <summary>
/// Handles get game details query with extended metadata and statistics.
/// Issue #1320 (P2c): Migrated from IGameRepository to IGameCoreDataProvider.
/// Issue #2243 (epic #2242) Block C: also looks up SharedGame.HasKnowledgeBase
/// and KbsCount so the detail page can render "agente pronto" + chunk stats.
/// </summary>
internal class GetGameDetailsQueryHandler : IQueryHandler<GetGameDetailsQuery, GameDetailsDto?>
{
    private readonly IGameCoreDataProvider _gameCoreData;
    private readonly IGameSessionRepository _sessionRepository;
    private readonly MeepleAiDbContext _db;

    public GetGameDetailsQueryHandler(
        IGameCoreDataProvider gameCoreData,
        IGameSessionRepository sessionRepository,
        MeepleAiDbContext db)
    {
        _gameCoreData = gameCoreData ?? throw new ArgumentNullException(nameof(gameCoreData));
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<GameDetailsDto?> Handle(GetGameDetailsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // Guid.Empty short-circuits to null (→ HTTP 404) instead of letting
        // GameRef.Shared(Guid.Empty) throw ArgumentException (→ HTTP 400), matching
        // the sibling GetGameByIdQueryHandler + the endpoint's 404 contract. (#3263)
        if (query.GameId == Guid.Empty)
        {
            return null;
        }

        var coreData = await _gameCoreData
            .GetCoreDataAsync(GameRef.Shared(query.GameId), cancellationToken)
            .ConfigureAwait(false);

        if (coreData == null)
            return null;

        // Get play statistics from sessions
        var sessions = await _sessionRepository.FindByGameIdAsync(query.GameId, cancellationToken).ConfigureAwait(false);
        var completedSessions = sessions
            .Where(s => s.Status == SessionStatus.Completed)
            .ToList();

        var totalSessionsPlayed = completedSessions.Count;
        var lastPlayedAt = completedSessions
            .OrderByDescending(s => s.CompletedAt)
            .Select(s => s.CompletedAt)
            .FirstOrDefault();

        // Issue #2243 Block C: load KB flag + KB count for the detail page. #5288: the count is the flag's rule, the
        // PDFs that answer everyone (KbIndex.PublicCatalogPdfs): the query carries no user, and the flag is public.
        var publicKbPdfs = KbIndex.PublicCatalogPdfs(_db);
        var kbInfo = await _db.SharedGames
            .AsNoTracking()
            .Where(g => g.Id == query.GameId)
            .Select(g => new
            {
                g.HasKnowledgeBase,
                KbsCount = publicKbPdfs.Count(p => p.SharedGameId == g.Id)
            })
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return MapToDetailsDto(
            query.GameId,
            coreData,
            totalSessionsPlayed > 0 ? totalSessionsPlayed : null,
            lastPlayedAt,
            kbInfo?.HasKnowledgeBase ?? false,
            kbInfo?.KbsCount ?? 0);
    }

    private static GameDetailsDto MapToDetailsDto(
        Guid id,
        GameCoreData coreData,
        int? totalSessions,
        DateTime? lastPlayed,
        bool hasKnowledgeBase,
        int kbsCount)
    {
        return new GameDetailsDto(
            Id: id,
            Title: coreData.Title,
            Publisher: null,
            YearPublished: coreData.YearPublished,
            MinPlayers: coreData.MinPlayers,
            MaxPlayers: coreData.MaxPlayers,
            MinPlayTimeMinutes: coreData.PlayingTimeMinutes,
            MaxPlayTimeMinutes: coreData.PlayingTimeMinutes,
            BggId: coreData.BggId,
            BggMetadata: null,
            CreatedAt: DateTime.UtcNow,
            SupportsSolo: coreData.MinPlayers == 1,
            TotalSessionsPlayed: totalSessions,
            LastPlayedAt: lastPlayed,
            ImageUrl: coreData.ImageUrl,
            HasKnowledgeBase: hasKnowledgeBase,
            KbsCount: kbsCount
        );
    }
}
