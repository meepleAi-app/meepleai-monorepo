using Api.BoundedContexts.Authentication.Application.Queries;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.UserLibrary.Application.Queries.PrivateGames;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;

/// <summary>
/// Handles live session creation.
/// Issue #4749: CQRS commands for live sessions.
/// </summary>
internal class CreateLiveSessionCommandHandler : ICommandHandler<CreateLiveSessionCommand, Guid>
{
    private readonly ILiveSessionRepository _sessionRepository;
    private readonly TimeProvider _timeProvider;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICompanionSessionService _companionSessionService;
    private readonly IGameNightEventRepository _gameNightRepository;
    private readonly IMediator _mediator;
    private readonly ILogger<CreateLiveSessionCommandHandler> _logger;

    public CreateLiveSessionCommandHandler(
        ILiveSessionRepository sessionRepository,
        TimeProvider timeProvider,
        IUnitOfWork unitOfWork,
        ICompanionSessionService companionSessionService,
        IGameNightEventRepository gameNightRepository,
        IMediator mediator,
        ILogger<CreateLiveSessionCommandHandler> logger)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _companionSessionService = companionSessionService ?? throw new ArgumentNullException(nameof(companionSessionService));
        _gameNightRepository = gameNightRepository ?? throw new ArgumentNullException(nameof(gameNightRepository));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Guid> Handle(CreateLiveSessionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // #5315: creazione e avvio in una richiesta sola (il foglio «Chi gioca?»). L'avvio rilegge la partita dal
        // database, quindi la creazione si salva prima di lui: senza una transazione, un avvio rifiutato (la quota)
        // lascerebbe la partita Created e il suo companion, e il client non ha una DELETE per toglierli. Le serate
        // (chi adotta una sessione di tracciamento) chiamano già dentro la loro ExecuteInTransactionAsync, che non
        // si annida: lì la transazione resta la loro. Su un errore transitorio il delegato rigira da capo, con un id
        // nuovo, e la UoW riporta il tracker a com'era prima del primo tentativo (#5145).
        if (command.StartImmediately && command.ExistingTrackingSessionId is null)
        {
            return await _unitOfWork
                .ExecuteInTransactionAsync(ct => CreateAsync(command, ct), cancellationToken)
                .ConfigureAwait(false);
        }

        return await CreateAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Guid> CreateAsync(CreateLiveSessionCommand command, CancellationToken cancellationToken)
    {
        SessionScoringConfig scoringConfig;
        if (command.ScoringDimensions != null && command.ScoringDimensions.Count > 0)
        {
            scoringConfig = new SessionScoringConfig(
                command.ScoringDimensions,
                command.DimensionUnits);
        }
        else
        {
            scoringConfig = SessionScoringConfig.CreateDefault();
        }

        Guid? trackingSessionId = null;
        if (command.ExistingTrackingSessionId is { } existingTrackingSessionId)
        {
            // #4752: defence in depth. Only the two night handlers pass this, and each has already checked
            // that the caller is the organizer — but adopting a tracking Session (or, by the idempotency
            // below, being handed the live game of ANY tracking id) must not rest on every future caller
            // remembering that check.
            await EnsureCallerMayAdoptAsync(existingTrackingSessionId, command.UserId, cancellationToken)
                .ConfigureAwait(false);

            // The caller (a game night) already owns the tracking Session. Idempotent by that id: a retry,
            // or a go-live after a start that already created the live session, gets the same live session
            // back instead of a second one on the same companion.
            var existing = await _sessionRepository
                .GetByTrackingSessionIdAsync(existingTrackingSessionId, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null)
                return existing.Id;

            trackingSessionId = existingTrackingSessionId;
        }

        // #5368: gli account altrui del roster diventano proposte, e il controllo viene prima di ogni scrittura.
        var seatsNeedConsent = SeatsNeedConsent(command);
        if (seatsNeedConsent)
        {
            await SeatProposals.EnsureProposableAsync(
                    _mediator, command.UserId, OtherAccounts(command), cancellationToken)
                .ConfigureAwait(false);
        }

        // #5315: il titolo di un gioco privato si legge sul server, non dalla richiesta.
        var gameName = command.PrivateGameId is { } privateGameId
            ? await ReadPrivateGameTitleAsync(privateGameId, command.UserId, cancellationToken).ConfigureAwait(false)
            : command.GameName;

        var session = LiveGameSession.Create(
            Guid.NewGuid(),
            command.UserId,
            gameName,
            _timeProvider,
            command.GameId,
            command.Visibility,
            command.GroupId,
            scoringConfig,
            command.AgentMode,
            trackingSessionId: trackingSessionId,
            privateGameId: command.PrivateGameId);

        SeedInitialPlayers(session, command, trackingSessionId, seatsNeedConsent);

        if (trackingSessionId is null && command.GameId is { } gameId)
        {
            // ADR-083 SP0: create the SessionTracking.Session companion at-creation (Saga).
            // Add-only (no SaveChanges here): the single SaveChangesAsync below commits the
            // companion and the LiveGameSession atomically in one EF transaction — a companion
            // failure rolls back the LiveGameSession, so no orphan is ever persisted.
            // #4780: after the seats, so that the companion names its owner as the table does.
            // #5315: a game on a private game has no GameId, hence no companion: its game_id is a key to
            // shared_games, and a private game is not there.
            var creatorsSeat = session.Players.FirstOrDefault(p => p.UserId == command.UserId);
            trackingSessionId = await _companionSessionService
                .CreateCompanionAsync(command.UserId, gameId, creatorsSeat?.DisplayName, cancellationToken)
                .ConfigureAwait(false);
            session.SetTrackingSessionId(trackingSessionId.Value);
        }

        // The start needs a player: with an empty roster the game stays Created, which is all the domain
        // allows. The caller's tier and role are read BEFORE anything is staged, so an unknown caller
        // fails with nothing written.
        (UserTier Tier, Role Role)? startAs = command.StartImmediately && session.HasPlayers
            ? await ResolveStarterAsync(command.UserId, cancellationToken).ConfigureAwait(false)
            : null;
        if (command.StartImmediately && startAs is null)
        {
            _logger.LogInformation(
                "Live game {LiveSessionId} (tracking session {TrackingSessionId}) has no players and stays Created",
                session.Id, trackingSessionId);
        }

        await _sessionRepository.AddAsync(session, cancellationToken).ConfigureAwait(false);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (SeatProposals.IsSeatOfAnAccountThatIsGone(ex))
        {
            // #5315: a seat for an account deleted in the meantime (the sheet's list of companions is a cache).
            // #5368: the same for a proposed seat whose account went between the check above and this save.
            // Nothing was written: one SaveChanges is one transaction, and the sheet's start runs in another.
            throw new UnprocessableEntityException(
                PlayerNotFoundErrorCode, "A player of the roster no longer has an account.");
        }

        if (startAs is { } starter)
        {
            // THE start command, not a copy of its rules (quota by tier and role, creator-only guard,
            // correlated GameSession): it reads the live game back from the database, hence the save above.
            await _mediator.Send(
                new StartLiveSessionCommand(session.Id, command.UserId, starter.Tier, starter.Role),
                cancellationToken).ConfigureAwait(false);
        }

        return session.Id;
    }

    /// <summary>
    /// #5315: the error code of a roster seat whose account no longer exists. The sheet recognizes it and reads its
    /// list of recent companions again. #5368: also the code of an account that cannot be proposed.
    /// </summary>
    internal const string PlayerNotFoundErrorCode = SeatProposals.PlayerNotFoundErrorCode;

    /// <summary>
    /// #5368: whether the accounts of the roster other than the caller's become proposals. They do on
    /// <c>POST /live-sessions</c>, the «Chi gioca?» sheet's route, and on any caller that does not say otherwise. They do
    /// not for a game night, the only caller that adopts a tracking session (<see cref="CreateLiveSessionCommand.ExistingTrackingSessionId"/>,
    /// never on the HTTP request): its roster is the night's, and who may sit at a night is the night's rule (#5497), not
    /// this one.
    /// </summary>
    private static bool SeatsNeedConsent(CreateLiveSessionCommand command) => command.ExistingTrackingSessionId is null;

    /// <summary>The accounts of the roster that are not the caller's.</summary>
    private static List<Guid> OtherAccounts(CreateLiveSessionCommand command) =>
        (command.InitialPlayers ?? [])
            .Select(p => p.UserId)
            .OfType<Guid>()
            .Where(id => id != command.UserId)
            .Distinct()
            .ToList();

    /// <summary>
    /// #5315: il gioco privato deve essere del chiamante. <c>GetPrivateGameQuery</c> risponde 403 per il gioco di
    /// un altro utente; qui diventa un 404, come per un gioco che non esiste, così la risposta non dice che
    /// quell'id esiste. Nessuna scrittura è ancora avvenuta.
    /// </summary>
    private async Task<string> ReadPrivateGameTitleAsync(
        Guid privateGameId, Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            var privateGame = await _mediator.Send(new GetPrivateGameQuery(privateGameId, userId), cancellationToken)
                .ConfigureAwait(false);
            return privateGame.Title;
        }
        catch (ForbiddenException)
        {
            throw new NotFoundException("PrivateGame", privateGameId.ToString());
        }
    }

    private async Task<(UserTier Tier, Role Role)> ResolveStarterAsync(Guid userId, CancellationToken cancellationToken)
    {
        var user = await _mediator.Send(new GetUserByIdQuery(userId), cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException("User", userId.ToString());

        return (UserTier.Parse(user.Tier), Role.Parse(user.Role));
    }

    /// <summary>
    /// The tracking Session to adopt must be the caller's own (the night start creates it a moment earlier,
    /// in the same transaction) or a sitting of a night the caller organizes (a go-live of a draft that
    /// someone else planned). Anything else is refused: another user's tracking Session is not theirs to
    /// take, and neither is the live game that hangs off it.
    /// </summary>
    private async Task EnsureCallerMayAdoptAsync(
        Guid trackingSessionId, Guid userId, CancellationToken cancellationToken)
    {
        if (await _companionSessionService.IsOwnedByAsync(trackingSessionId, userId, cancellationToken)
                .ConfigureAwait(false))
            return;

        var night = await _gameNightRepository.GetByLinkedSessionIdAsync(trackingSessionId, cancellationToken)
            .ConfigureAwait(false);
        if (night is not null && night.OrganizerId == userId)
            return;

        throw new ForbiddenException("Only the owner of a tracking session, or the organizer of its night, can open its live game.");
    }

    /// <summary>
    /// Adds the roster in table order. The palette is the real cap on a table (one colour per active
    /// player, and there are fewer colours than <c>MaxPlayers</c>), so a longer roster is truncated
    /// rather than failing the whole creation — and says so in the log, with the counts and no names; a
    /// user already seated is skipped; a display name that collides (case-insensitively) gets a numeric
    /// suffix, because the domain rejects duplicates.
    /// <para>#5368: with <paramref name="seatsNeedConsent"/>, an account that is not the caller's gets a proposal, not
    /// the seat: a guest with the name of the roster until it accepts. The caller's own account is linked at once.</para>
    /// </summary>
    private void SeedInitialPlayers(
        LiveGameSession session, CreateLiveSessionCommand command, Guid? trackingSessionId, bool seatsNeedConsent)
    {
        var players = command.InitialPlayers;
        if (players is null || players.Count == 0)
            return;

        var colors = Enum.GetValues<PlayerColor>();
        var seatedUsers = new HashSet<Guid>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var colorIndex = 0;
        var excluded = 0;

        foreach (var player in players)
        {
            if (colorIndex >= colors.Length)
            {
                excluded++;
                continue;
            }

            if (player.UserId is { } userId && !seatedUsers.Add(userId))
                continue;

            var name = RosterDisplayNames.Unique(player.DisplayName, usedNames);
            if (seatsNeedConsent && player.UserId is { } other && other != command.UserId)
                session.AddProposedPlayer(other, name, colors[colorIndex++], _timeProvider);
            else
                // #5447: the caller's own account is linked with its consent; another account, only on the internal
                // path (a night that starts), is linked without it.
                session.AddPlayer(
                    player.UserId, name, colors[colorIndex++], _timeProvider,
                    linkedByTheAccount: player.UserId is { } own && own == command.UserId);
        }

        if (excluded > 0)
        {
            _logger.LogWarning(
                "Live game {LiveSessionId} (tracking session {TrackingSessionId}): {Requested} players asked, {Seated} seated, {Excluded} left out for want of a colour",
                session.Id, trackingSessionId, players.Count, colorIndex, excluded);
        }
    }

}
