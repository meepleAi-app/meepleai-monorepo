using Api.BoundedContexts.GameManagement.Application.Queries.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.GameNight;

/// <summary>
/// #2633 Slice A: the night-live read model projects the night header + its session progression
/// (status/order/winner/timing) so the FE can wire NightLiveClientView off fixtures.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public class GetGameNightLiveQueryHandlerTests : IDisposable
{
    private readonly Mock<IGameNightEventRepository> _repo = new();
    private readonly MeepleAiDbContext _db;
    private readonly GetGameNightLiveQueryHandler _handler;

    public GetGameNightLiveQueryHandlerTests()
    {
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new MeepleAiDbContext(
            options, new Mock<IMediator>().Object, new Mock<IDomainEventCollector>().Object);
        _repo.Setup(r => r.GetAcceptedGuestsWithoutAccountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<AcceptedGuestWithoutAccount>()); // #4780: no guests without an account unless a test says so
        _handler = new GetGameNightLiveQueryHandler(_repo.Object, _db);
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    // #3188 Slice 6 (D4): seed a tracking Session row (session_tracking_sessions) so the handler's
    // canonical liveness read (Session.IsLive = started_at != null && finalized_at == null) has a
    // row to resolve. A live session sets startedAt with finalizedAt == null.
    private async Task SeedTrackingSessionAsync(Guid sessionId, DateTime? startedAt, DateTime? finalizedAt = null)
    {
        _db.SessionTrackingSessions.Add(new Api.Infrastructure.Entities.SessionTracking.SessionEntity
        {
            Id = sessionId,
            UserId = Guid.NewGuid(),
            GameId = Guid.NewGuid(),
            SessionCode = sessionId.ToString("N")[..6],
            SessionType = "Standard",
            Status = "Active",
            SessionDate = DateTime.UtcNow,
            StartedAt = startedAt,
            FinalizedAt = finalizedAt,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = Guid.NewGuid(),
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Handle_ProjectsSessions_OrderedByPlayOrderWithStatuses()
    {
        var evt = GameNightEvent.Create(
            Guid.NewGuid(), "Serata da Marco", DateTimeOffset.UtcNow.AddHours(1),
            gameIds: [Guid.NewGuid(), Guid.NewGuid()]);
        evt.Publish([]);
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        evt.AddSession(s1, evt.GameIds[0], "Brass: Birmingham"); // PlayOrder 1
        evt.AddSession(s2, evt.GameIds[1], "Spirit Island"); // PlayOrder 2
        evt.StartCurrentSession(); // s1 → InProgress
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, evt.OrganizerId!.Value), TestContext.Current.CancellationToken);

        result.Id.Should().Be(evt.Id);
        result.Title.Should().Be("Serata da Marco");
        result.Status.Should().Be(GameNightStatus.Published);
        result.Sessions.Should().HaveCount(2);

        result.Sessions[0].PlayOrder.Should().Be(1);
        result.Sessions[0].SessionId.Should().Be(s1);
        result.Sessions[0].GameTitle.Should().Be("Brass: Birmingham");
        result.Sessions[0].Status.Should().Be(GameNightSessionStatus.InProgress);
        result.Sessions[0].StartedAt.Should().NotBeNull();

        result.Sessions[1].PlayOrder.Should().Be(2);
        result.Sessions[1].GameTitle.Should().Be("Spirit Island");
        result.Sessions[1].Status.Should().Be(GameNightSessionStatus.Pending);
        result.Sessions[1].StartedAt.Should().BeNull();
    }

    // WS1 DEC-9: the read model exposes whether the viewer is the organizer, so the FE
    // renders the organizer-only "Avvia prossimo gioco" CTA only for them.
    [Fact]
    public async Task Handle_ViewerIsOrganizer_IsViewerOrganizerTrue()
    {
        var evt = GameNightEvent.Create(
            Guid.NewGuid(), "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, evt.OrganizerId!.Value), TestContext.Current.CancellationToken);

        result.IsViewerOrganizer.Should().BeTrue();
    }

    [Fact]
    public async Task Handle_ViewerIsInvitedNonOrganizer_IsViewerOrganizerFalse()
    {
        var invitedUserId = Guid.NewGuid();
        var evt = GameNightEvent.Create(
            Guid.NewGuid(), "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([invitedUserId]); // creates an RSVP → invited participant
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, invitedUserId), TestContext.Current.CancellationToken);

        result.IsViewerOrganizer.Should().BeFalse();
    }

    // WS1 DEC-9: the read model exposes the un-started planned games (with titles) so the
    // organizer CTA knows which game to start next.
    [Fact]
    public async Task Handle_ExposesUnstartedPlannedLineupWithTitles()
    {
        var g1 = Guid.NewGuid();
        var g2 = Guid.NewGuid();
        _db.SharedGames.Add(new Api.Infrastructure.Entities.SharedGameCatalog.SharedGameEntity { Id = g1, Title = "Brass" });
        _db.SharedGames.Add(new Api.Infrastructure.Entities.SharedGameCatalog.SharedGameEntity { Id = g2, Title = "Catan" });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var evt = GameNightEvent.Create(
            Guid.NewGuid(), "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [g1, g2]);
        evt.Publish([]);
        evt.AddSession(Guid.NewGuid(), g1, "Brass"); // g1 started; g2 remains un-started
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, evt.OrganizerId!.Value), TestContext.Current.CancellationToken);

        result.PlannedLineup.Should().ContainSingle();
        result.PlannedLineup[0].GameId.Should().Be(g2);
        result.PlannedLineup[0].GameTitle.Should().Be("Catan");
    }

    [Fact]
    public async Task Handle_NoSessions_ReturnsEmptyList()
    {
        var evt = GameNightEvent.Create(
            Guid.NewGuid(), "Serata vuota", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, evt.OrganizerId!.Value), TestContext.Current.CancellationToken);

        result.Sessions.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_NonParticipant_ThrowsForbidden()
    {
        var evt = GameNightEvent.Create(
            Guid.NewGuid(), "Serata privata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        // A random authenticated user who is neither the organizer nor invited.
        var act = () => _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, Guid.NewGuid()), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<ForbiddenException>();
    }

    [Fact]
    public async Task Handle_NotFound_ThrowsNotFound()
    {
        _repo.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GameNightEvent?)null);

        var act = () => _handler.Handle(
            new GetGameNightLiveQuery(Guid.NewGuid(), Guid.NewGuid()), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    // #2634 C4: resolve GameNightSession.WinnerId (a tracking Participant.Id) to a display name,
    // scoped by (SessionId, WinnerId) so a foreign id fails closed to null.
    [Fact]
    public async Task Handle_ResolvesWinnerNameScopedBySession_AndNullsForeignIds()
    {
        var organizerId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var winnerId = Guid.NewGuid();
        _db.SessionTrackingParticipants.Add(new Api.Infrastructure.Entities.SessionTracking.ParticipantEntity
        {
            Id = winnerId, SessionId = sessionId, DisplayName = "Alice", UserId = Guid.NewGuid(), JoinOrder = 1
        });
        // A participant with the SAME id but a DIFFERENT session must NOT resolve (scoping).
        _db.SessionTrackingParticipants.Add(new Api.Infrastructure.Entities.SessionTracking.ParticipantEntity
        {
            Id = Guid.NewGuid(), SessionId = Guid.NewGuid(), DisplayName = "Bob", UserId = Guid.NewGuid(), JoinOrder = 1
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(sessionId, evt.GameIds[0], "Catan");
        evt.StartCurrentSession();
        evt.CompleteCurrentSession(winnerId); // Completed with winner
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Sessions[0].WinnerId.Should().Be(winnerId);
        result.Sessions[0].WinnerName.Should().Be("Alice");
    }

    [Fact]
    public async Task Handle_ForeignWinnerId_ResolvesToNullName()
    {
        var organizerId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(sessionId, evt.GameIds[0], "Catan");
        evt.StartCurrentSession();
        evt.CompleteCurrentSession(Guid.NewGuid()); // winner id with NO matching participant row
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Sessions[0].WinnerName.Should().BeNull();
    }

    // #2634 C4: the in-progress session's participants feed the winner picker off this guarded read.
    [Fact]
    public async Task Handle_ExposesInProgressSessionRoster()
    {
        var organizerId = Guid.NewGuid();
        var liveSessionId = Guid.NewGuid();
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        _db.SessionTrackingParticipants.Add(new Api.Infrastructure.Entities.SessionTracking.ParticipantEntity
        {
            Id = p1, SessionId = liveSessionId, DisplayName = "Host", UserId = organizerId, IsOwner = true, JoinOrder = 1
        });
        _db.SessionTrackingParticipants.Add(new Api.Infrastructure.Entities.SessionTracking.ParticipantEntity
        {
            Id = p2, SessionId = liveSessionId, DisplayName = "Guest Gina", UserId = null, JoinOrder = 2
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        // #3188 Slice 6 (D4): the roster's live session is now resolved via the canonical
        // Session.IsLive — seed the tracking Session as live (started, not finalized).
        await SeedTrackingSessionAsync(liveSessionId, startedAt: DateTime.UtcNow);

        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(liveSessionId, evt.GameIds[0], "Catan");
        evt.StartCurrentSession(); // InProgress
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        // #4780 PR 4: a guest plays, but the winner of a night is a player with an account — not a candidate.
        result.CurrentSessionRoster.Should().ContainSingle(m => m.ParticipantId == p1 && m.DisplayName == "Host");
        result.CurrentSessionRoster.Should().NotContain(m => m.ParticipantId == p2, "Guest Gina has no account");
        result.Sessions.Should().ContainSingle(s => s.SessionId == liveSessionId && s.IsLive);
    }

    [Fact]
    public async Task Handle_NoLiveSession_RosterIsEmpty()
    {
        var organizerId = Guid.NewGuid();
        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]); // no session started
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.CurrentSessionRoster.Should().BeEmpty();
    }

    // #3188 Slice 1 (deploy-first forward-compat guard): a night whose session links are ALL Pending
    // — with no InProgress sibling — is a valid *draft* night. The live read must return 200 (project
    // the sessions, empty roster, night status passed through) instead of erroring. This pins the
    // tolerance as a baseline so later slices (3/6, which flip the direct-create path to be born
    // Pending) cannot silently regress it.
    [Fact]
    public async Task Handle_AllPendingLinks_ReturnsDraftNightWithoutError()
    {
        var evt = GameNightEvent.Create(
            Guid.NewGuid(), "Serata bozza", DateTimeOffset.UtcNow.AddHours(1),
            gameIds: [Guid.NewGuid(), Guid.NewGuid()]);
        evt.Publish([]);
        var s1 = Guid.NewGuid();
        var s2 = Guid.NewGuid();
        evt.AddSession(s1, evt.GameIds[0], "Brass: Birmingham"); // Pending
        evt.AddSession(s2, evt.GameIds[1], "Spirit Island"); // Pending — none started, no InProgress sibling
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var act = () => _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, evt.OrganizerId!.Value), TestContext.Current.CancellationToken);

        var dto = (await act.Should().NotThrowAsync()).Subject;
        dto.Status.Should().Be(GameNightStatus.Published); // night status passed through unchanged
        dto.Sessions.Should().HaveCount(2);
        dto.Sessions.Should().OnlyContain(s => s.Status == GameNightSessionStatus.Pending);
        dto.CurrentSessionRoster.Should().BeEmpty();
    }

    // #3188 Slice 1: with a mixed night (some Pending + exactly one InProgress) the winner-picker
    // roster must be isolated to the single live session — a Pending session's participants never
    // leak in.
    [Fact]
    public async Task Handle_MixedPendingAndInProgress_RosterIsolatedToLiveSession()
    {
        var organizerId = Guid.NewGuid();
        var liveSessionId = Guid.NewGuid();
        var pendingSessionId = Guid.NewGuid();
        var liveP1 = Guid.NewGuid();
        var liveP2 = Guid.NewGuid();
        var pendingP = Guid.NewGuid();

        // Participants split across the live and the still-Pending session; only the live roster surfaces.
        _db.SessionTrackingParticipants.Add(new Api.Infrastructure.Entities.SessionTracking.ParticipantEntity
        {
            Id = liveP1, SessionId = liveSessionId, DisplayName = "Host", UserId = organizerId, IsOwner = true, JoinOrder = 1
        });
        _db.SessionTrackingParticipants.Add(new Api.Infrastructure.Entities.SessionTracking.ParticipantEntity
        {
            Id = liveP2, SessionId = liveSessionId, DisplayName = "Guest Gina", UserId = null, JoinOrder = 2
        });
        _db.SessionTrackingParticipants.Add(new Api.Infrastructure.Entities.SessionTracking.ParticipantEntity
        {
            Id = pendingP, SessionId = pendingSessionId, DisplayName = "Not Yet", UserId = null, JoinOrder = 1
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        // #3188 Slice 6 (D4): only the live sitting has a live tracking Session; the still-Pending
        // one is either absent or not-started, so it can never be the canonical live session.
        await SeedTrackingSessionAsync(liveSessionId, startedAt: DateTime.UtcNow);
        await SeedTrackingSessionAsync(pendingSessionId, startedAt: null);

        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1),
            gameIds: [Guid.NewGuid(), Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(liveSessionId, evt.GameIds[0], "Catan"); // PlayOrder 1
        evt.AddSession(pendingSessionId, evt.GameIds[1], "Azul"); // PlayOrder 2 — stays Pending
        evt.StartCurrentSession(); // lowest PlayOrder (liveSessionId) → InProgress
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        // #4780 PR 4: the live session's guest (liveP2, no account) is not a winner candidate either.
        result.CurrentSessionRoster.Should().ContainSingle(m => m.ParticipantId == liveP1);
        result.CurrentSessionRoster.Should().NotContain(m => m.ParticipantId == liveP2 || m.ParticipantId == pendingP);
        // sanity: the InProgress + Pending mix is faithfully reflected in the projection.
        result.Sessions.Should().Contain(s => s.SessionId == liveSessionId && s.Status == GameNightSessionStatus.InProgress);
        result.Sessions.Should().Contain(s => s.SessionId == pendingSessionId && s.Status == GameNightSessionStatus.Pending);
        // #3188 Slice 6 (D4): canonical liveness — only the started tracking Session is live.
        result.Sessions.Should().Contain(s => s.SessionId == liveSessionId && s.IsLive);
        result.Sessions.Should().Contain(s => s.SessionId == pendingSessionId && !s.IsLive);
    }

    // #3188 Slice 6 (D4): the canonical liveness signal is the tracking Session's live state
    // (Session.IsLive = started_at != null && finalized_at == null). A session whose tracking
    // Session is live surfaces IsLive == true on the DTO AND is the winner-picker's live session.
    [Fact]
    public async Task Handle_TrackingSessionLive_SessionIsLiveTrue_AndSurfacesRoster()
    {
        var organizerId = Guid.NewGuid();
        var liveSessionId = Guid.NewGuid();
        var participantId = Guid.NewGuid();
        _db.SessionTrackingParticipants.Add(new Api.Infrastructure.Entities.SessionTracking.ParticipantEntity
        {
            Id = participantId, SessionId = liveSessionId, DisplayName = "Host", UserId = organizerId, IsOwner = true, JoinOrder = 1
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await SeedTrackingSessionAsync(liveSessionId, startedAt: DateTime.UtcNow); // started, not finalized → live

        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(liveSessionId, evt.GameIds[0], "Catan");
        evt.StartCurrentSession();
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Sessions.Should().ContainSingle(s => s.SessionId == liveSessionId && s.IsLive);
        result.CurrentSessionRoster.Should().ContainSingle(m => m.ParticipantId == participantId);
    }

    // #3188 Slice 6 (D4): a Pending draft — the tracking Session exists but has never started
    // (started_at == null) — is NOT live: IsLive == false, empty roster.
    [Fact]
    public async Task Handle_TrackingSessionNotStarted_SessionIsLiveFalse()
    {
        var organizerId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        await SeedTrackingSessionAsync(sessionId, startedAt: null); // draft: created but never started

        var evt = GameNightEvent.Create(
            organizerId, "Serata bozza", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(sessionId, evt.GameIds[0], "Catan"); // link stays Pending (never started)
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Sessions.Should().ContainSingle(s => s.SessionId == sessionId && !s.IsLive);
        result.CurrentSessionRoster.Should().BeEmpty();
    }

    // #3188 Slice 6 (D4): split-brain — the game_night_sessions link is InProgress but its tracking
    // Session never went live (started_at == null). The CANONICAL Session.IsLive wins: IsLive ==
    // false and the session is NOT treated as the live one, so its participants never leak into the
    // winner-picker roster. Proves the read no longer trusts the raw link Status.
    [Fact]
    public async Task Handle_SplitBrainLinkInProgressButTrackingNotStarted_CanonicalIsLiveWins()
    {
        var organizerId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var participantId = Guid.NewGuid();
        _db.SessionTrackingParticipants.Add(new Api.Infrastructure.Entities.SessionTracking.ParticipantEntity
        {
            Id = participantId, SessionId = sessionId, DisplayName = "Host", UserId = organizerId, IsOwner = true, JoinOrder = 1
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        // Tracking Session exists but was never started → not canonically live, despite the link.
        await SeedTrackingSessionAsync(sessionId, startedAt: null);

        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(sessionId, evt.GameIds[0], "Catan");
        evt.StartCurrentSession(); // link → InProgress (the split-brain: link says live, tracking does not)
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        // The link is InProgress...
        result.Sessions.Should().ContainSingle(s => s.SessionId == sessionId && s.Status == GameNightSessionStatus.InProgress);
        // ...but the canonical signal says NOT live, and the roster stays empty (canonical wins).
        result.Sessions.Should().OnlyContain(s => !s.IsLive);
        result.CurrentSessionRoster.Should().BeEmpty();
    }

    // #4752 (the night → live game bridge): the live game is reached from the tracking Session the
    // link points at (LiveGameSession.TrackingSessionId), so the FE can link «Current game» to
    // /sessions/{LiveSessionId}/live without a new column on the night.
    private async Task SeedLiveGameAsync(Guid liveId, Guid? trackingSessionId, DateTime createdAt, Guid? createdBy = null)
    {
        _db.LiveGameSessions.Add(new Api.Infrastructure.Entities.GameManagement.LiveGameSessionEntity
        {
            Id = liveId,
            SessionCode = liveId.ToString("N")[..6].ToUpperInvariant(),
            GameName = "Catan",
            CreatedByUserId = createdBy ?? Guid.NewGuid(),
            ScoringConfigJson = "{}",
            TrackingSessionId = trackingSessionId,
            CreatedAt = createdAt,
            UpdatedAt = createdAt,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Handle_ASittingWithALiveGame_ExposesItsLiveSessionId_AndOnlyThatOne()
    {
        var organizerId = Guid.NewGuid();
        var withLive = Guid.NewGuid();
        var withoutLive = Guid.NewGuid();
        var liveId = Guid.NewGuid();
        await SeedLiveGameAsync(liveId, withLive, DateTime.UtcNow);
        // A live game of someone else's night, and one with no companion: neither may leak in.
        await SeedLiveGameAsync(Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow);
        await SeedLiveGameAsync(Guid.NewGuid(), null, DateTime.UtcNow);

        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid(), Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(withLive, evt.GameIds[0], "Catan");
        evt.AddSession(withoutLive, evt.GameIds[1], "Dixit");
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Sessions.Single(s => s.SessionId == withLive).LiveSessionId.Should().Be(liveId);
        result.Sessions.Single(s => s.SessionId == withoutLive).LiveSessionId.Should().BeNull();
    }

    [Fact]
    public async Task Handle_TwoLiveGamesOnOneTrackingSession_TheOldestWins()
    {
        // The bridge never creates two, but the read must be stable if the data ever holds them: the
        // same rule as ILiveSessionRepository.GetByTrackingSessionIdAsync.
        var organizerId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var older = Guid.NewGuid();
        await SeedLiveGameAsync(Guid.NewGuid(), sessionId, DateTime.UtcNow);
        await SeedLiveGameAsync(older, sessionId, DateTime.UtcNow.AddMinutes(-10));

        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(sessionId, evt.GameIds[0], "Catan");
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Sessions.Should().ContainSingle().Which.LiveSessionId.Should().Be(older);
    }

    /// <summary>
    /// #4780 — «Apri sessione live» was offered to every reader of the night, and the live page answered 403 to
    /// an invitee who is not at the table. The night now says whether the caller may open the game, by the rule of
    /// that page's gate (<c>LiveGameSession.IsAuthorizedParticipant</c>): its creator, or an active player seated
    /// under the caller's account.
    /// </summary>
    [Theory]
    [Trait("Issue", "4780")]
    [InlineData(true, null, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, null, false)]
    public async Task Handle_SaysWhetherTheCallerMayOpenTheLiveGame(bool callerCreatedIt, bool? callerSeatedActive, bool canOpen)
    {
        var organizerId = Guid.NewGuid();
        var trackingId = Guid.NewGuid();
        var liveId = Guid.NewGuid();
        await SeedLiveGameAsync(liveId, trackingId, DateTime.UtcNow, createdBy: callerCreatedIt ? organizerId : Guid.NewGuid());
        _db.Set<Api.Infrastructure.Entities.GameManagement.SessionPlayerEntity>().Add(Player(liveId, userId: Guid.NewGuid(), active: true));
        if (callerSeatedActive is { } active)
            _db.Set<Api.Infrastructure.Entities.GameManagement.SessionPlayerEntity>().Add(Player(liveId, organizerId, active));
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(trackingId, evt.GameIds[0], "Catan");
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        var session = result.Sessions.Should().ContainSingle().Which;
        session.LiveSessionId.Should().Be(liveId);
        session.CanOpenLiveGame.Should().Be(canOpen);
    }

    [Fact]
    [Trait("Issue", "4780")]
    public async Task Handle_ASittingWithoutALiveGame_CannotBeOpened()
    {
        var organizerId = Guid.NewGuid();
        var evt = GameNightEvent.Create(
            organizerId, "Serata", DateTimeOffset.UtcNow.AddHours(1), gameIds: [Guid.NewGuid()]);
        evt.Publish([]);
        evt.AddSession(Guid.NewGuid(), evt.GameIds[0], "Catan");
        _repo.Setup(r => r.GetByIdAsync(evt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(evt);

        var result = await _handler.Handle(
            new GetGameNightLiveQuery(evt.Id, organizerId), TestContext.Current.CancellationToken);

        result.Sessions.Should().ContainSingle().Which.CanOpenLiveGame.Should().BeFalse();
    }

    private static Api.Infrastructure.Entities.GameManagement.SessionPlayerEntity Player(Guid liveId, Guid userId, bool active) => new()
    {
        Id = Guid.NewGuid(),
        LiveGameSessionId = liveId,
        UserId = userId,
        DisplayName = $"Player {userId:N}"[..14],
        Color = "Red",
        Role = "Player",
        JoinedAt = DateTime.UtcNow,
        IsActive = active,
    };
}
