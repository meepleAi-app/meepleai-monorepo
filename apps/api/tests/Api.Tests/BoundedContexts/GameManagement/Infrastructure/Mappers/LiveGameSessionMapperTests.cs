using System;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Models;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.GameManagement.Infrastructure.Persistence.Mappers;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Infrastructure.Mappers;

public class LiveGameSessionMapperTests
{
    [Fact]
    public void RoundTrip_NewlyCreatedSession_PreservesScalarsAndCollections()
    {
        // Arrange — start from a Domain aggregate created via factory
        var sessionId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var original = LiveGameSession.Create(
            id: sessionId,
            createdByUserId: userId,
            gameName: "Mage Knight",
            timeProvider: TimeProvider.System,
            gameId: null,
            visibility: PlayRecordVisibility.Private,
            groupId: null,
            scoringConfig: SessionScoringConfig.CreateDefault(),
            agentMode: AgentSessionMode.None,
            turnAdvancePolicy: TurnAdvancePolicy.Manual);
        original.AddPlayer(userId: userId, displayName: "Aaron", color: PlayerColor.Red);
        original.ConfigurePhases(new[] { "Movement", "Action", "End" });

        // Act — round-trip
        var entity = LiveGameSessionMapper.ToEntity(original);
        var roundTripped = LiveGameSessionMapper.ToDomain(entity);

        // Assert — scalars
        roundTripped.Id.Should().Be(original.Id);
        roundTripped.SessionCode.Should().Be(original.SessionCode);
        roundTripped.GameName.Should().Be("Mage Knight");
        roundTripped.Status.Should().Be(LiveSessionStatus.Created);
        roundTripped.PhaseNames.Should().BeEquivalentTo(new[] { "Movement", "Action", "End" });
        roundTripped.CurrentPhaseIndex.Should().Be(0);
        roundTripped.TurnAdvancePolicy.Should().Be(TurnAdvancePolicy.Manual);

        // Assert — child collections
        roundTripped.Players.Should().HaveCount(1);
        roundTripped.Players[0].DisplayName.Should().Be("Aaron");
        roundTripped.Players[0].Role.Should().Be(PlayerRole.Host, "first player is auto-host");
        roundTripped.TurnOrder.Should().ContainSingle(pid => pid == roundTripped.Players[0].Id);

        // Assert — domain events must be cleared after Reconstitute
        roundTripped.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void ToEntity_PreservesXmin_ForOptimisticConcurrency()
    {
        var session = LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "X");

        var entity = LiveGameSessionMapper.ToEntity(session);

        // Xmin is server-owned (Postgres assigns on INSERT/UPDATE). For a fresh domain
        // aggregate the value is 0; EF will overwrite it after SaveChangesAsync. The
        // contract here is that the mapper round-trips whatever value the domain currently
        // holds — not that the value is non-zero at this point.
        entity.Xmin.Should().Be(session.Xmin);
    }

    [Fact]
    public void Mapper_RoundTrips_TrackingSessionId()
    {
        var trackingId = Guid.NewGuid();
        var domain = LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "Mage Knight",
            timeProvider: TimeProvider.System,
            gameId: Guid.NewGuid(),
            trackingSessionId: trackingId);

        var entity = LiveGameSessionMapper.ToEntity(domain);
        entity.TrackingSessionId.Should().Be(trackingId);

        var back = LiveGameSessionMapper.ToDomain(entity);
        back.TrackingSessionId.Should().Be(trackingId);
    }

    [Fact]
    public void Mapper_RoundTrips_NullTrackingSessionId()
    {
        // #2552: explicit null round-trip — a free-form session (no GameId companion) must keep
        // TrackingSessionId null through ToEntity → ToDomain, never coalescing to Guid.Empty.
        var domain = LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "Mage Knight",
            timeProvider: TimeProvider.System,
            gameId: null,
            trackingSessionId: null);

        var entity = LiveGameSessionMapper.ToEntity(domain);
        entity.TrackingSessionId.Should().BeNull();

        var back = LiveGameSessionMapper.ToDomain(entity);
        back.TrackingSessionId.Should().BeNull();
    }

    // ── CorrelatedGameSessionId round-trips (#2587 Slice 1 Task 1) ──────────

    [Fact]
    public void Mapper_RoundTrips_CorrelatedGameSessionId()
    {
        // #2587: CorrelatedGameSessionId must survive ToEntity → ToDomain round-trip.
        var correlatedId = Guid.NewGuid();
        var domain = LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "Mage Knight",
            timeProvider: TimeProvider.System,
            gameId: Guid.NewGuid(),
            correlatedGameSessionId: correlatedId);

        var entity = LiveGameSessionMapper.ToEntity(domain);
        entity.CorrelatedGameSessionId.Should().Be(correlatedId);

        var back = LiveGameSessionMapper.ToDomain(entity);
        back.CorrelatedGameSessionId.Should().Be(correlatedId);
    }

    [Fact]
    public void Mapper_RoundTrips_NullCorrelatedGameSessionId()
    {
        // #2587: null CorrelatedGameSessionId (free-form / pre-Slice1 session) must remain null.
        var domain = LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "Mage Knight",
            timeProvider: TimeProvider.System,
            gameId: null,
            correlatedGameSessionId: null);

        var entity = LiveGameSessionMapper.ToEntity(domain);
        entity.CorrelatedGameSessionId.Should().BeNull();

        var back = LiveGameSessionMapper.ToDomain(entity);
        back.CorrelatedGameSessionId.Should().BeNull();
    }

    // ── PrivateGameId round-trips (#5315) ────────────────────────────────────

    [Fact]
    [Trait("Issue", "5315")]
    public void Mapper_RoundTrips_PrivateGameId()
    {
        // #5315: la partita su un gioco privato non perde il gioco passando per la riga.
        var privateGameId = Guid.NewGuid();
        var domain = LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "Il gioco di casa",
            privateGameId: privateGameId);

        var back = LiveGameSessionMapper.ToDomain(LiveGameSessionMapper.ToEntity(domain));

        back.PrivateGameId.Should().Be(privateGameId);
        back.GameId.Should().BeNull();
    }

    // ── Seat proposals round-trip (#5368) ────────────────────────────────────

    [Fact]
    [Trait("Issue", "5368")]
    public void Mapper_RoundTrips_ASeatProposal_AndNeverMakesItALink()
    {
        // #5368: the update writes every mapped column of a seat (SyncPlayersAsync), so a proposal the mapper dropped
        // would vanish at the next save, and one it put in user_id would hand the seat to an account that never accepted.
        var creator = Guid.NewGuid();
        var proposed = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero);
        var domain = LiveGameSession.Create(Guid.NewGuid(), creator, "Catan", new Microsoft.Extensions.Time.Testing.FakeTimeProvider(at));
        domain.AddPlayer(creator, "Anna", PlayerColor.Red);
        var seat = domain.AddProposedPlayer(proposed, "Luca", PlayerColor.Blue);
        var removed = domain.AddProposedPlayer(Guid.NewGuid(), "Tolto", PlayerColor.Green);
        domain.RemovePlayer(removed.Id);

        var entity = LiveGameSessionMapper.ToEntity(domain);
        var back = LiveGameSessionMapper.ToDomain(entity);

        var row = entity.Players.Single(p => p.Id == seat.Id);
        row.UserId.Should().BeNull();
        row.ProposedUserId.Should().Be(proposed);
        row.ProposedAt.Should().Be(seat.ProposedAt);
        var again = back.Players.Single(p => p.Id == seat.Id);
        again.UserId.Should().BeNull();
        again.ProposedUserId.Should().Be(proposed);
        again.ProposedAt.Should().Be(seat.ProposedAt);
        back.SeatProposedTo(proposed).Should().NotBeNull("the account can still answer after a reload");
        back.Players.Single(p => p.Id == removed.Id).ProposedUserId.Should().BeNull("a removed seat keeps no proposal");
    }

    [Fact]
    public void Mapper_RoundTrips_ADecline_AlsoOnARemovedSeat()
    {
        // #5368: the decline is what refuses a new proposal to the same account (409 seat_proposal_declined). Dropped by
        // the mapper, it would be forgotten at the next save, and the declined account asked again.
        var creator = Guid.NewGuid();
        var declinedBy = Guid.NewGuid();
        var domain = LiveGameSession.Create(Guid.NewGuid(), creator, "Catan");
        domain.AddPlayer(creator, "Anna", PlayerColor.Red);
        var seat = domain.AddProposedPlayer(declinedBy, "Luca", PlayerColor.Blue);
        domain.DeclineSeatProposal(declinedBy);
        domain.RemovePlayer(seat.Id);

        var entity = LiveGameSessionMapper.ToEntity(domain);
        var back = LiveGameSessionMapper.ToDomain(entity);

        entity.Players.Single(p => p.Id == seat.Id).DeclinedByUserId.Should().Be(declinedBy);
        var again = back.Players.Single(p => p.Id == seat.Id);
        again.DeclinedByUserId.Should().Be(declinedBy);
        again.ProposedUserId.Should().BeNull();
        again.UserId.Should().BeNull();
        FluentActions.Invoking(() => back.AddProposedPlayer(declinedBy, "Luca", PlayerColor.Green))
            .Should().Throw<Api.Middleware.Exceptions.ConflictException>()
            .Which.ErrorCode.Should().Be(LiveGameSession.SeatProposalDeclinedErrorCode);
    }

    [Fact]
    [Trait("Issue", "5447")]
    public void Mapper_RoundTrips_TheConsent_OfAnAcceptedSeat_AndOfTheAccountsOwnSeat()
    {
        // #5447: the update writes every mapped column of a seat (SyncPlayersAsync), so a consent the mapper dropped would
        // be written back as null at the next save of the session, and the user search would forget that the two played.
        var creator = Guid.NewGuid();
        var accepting = Guid.NewGuid();
        var linkedWithout = Guid.NewGuid();
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero));
        var domain = LiveGameSession.Create(Guid.NewGuid(), creator, "Catan", time);
        var own = domain.AddPlayer(creator, "Anna", PlayerColor.Red, time, linkedByTheAccount: true);
        domain.AddProposedPlayer(accepting, "Luca", PlayerColor.Blue, time);
        time.Advance(TimeSpan.FromMinutes(3));
        var accepted = domain.AcceptSeatProposal(accepting, "Luca", time);
        var linked = domain.AddPlayer(linkedWithout, "Paolo", PlayerColor.Green, time);

        var entity = LiveGameSessionMapper.ToEntity(domain);
        var back = LiveGameSessionMapper.ToDomain(entity);

        entity.Players.Single(p => p.Id == own.Id).ConsentedAt.Should().Be(own.ConsentedAt);
        entity.Players.Single(p => p.Id == accepted.Id).ConsentedAt.Should().Be(accepted.ConsentedAt);
        entity.Players.Single(p => p.Id == linked.Id).ConsentedAt.Should().BeNull();
        back.Players.Single(p => p.Id == own.Id).ConsentedAt.Should().Be(time.Start.UtcDateTime);
        back.Players.Single(p => p.Id == accepted.Id).ConsentedAt.Should().Be(time.GetUtcNow().UtcDateTime);
        back.Players.Single(p => p.Id == linked.Id).ConsentedAt.Should().BeNull("a seat linked by somebody else has no consent");
    }
}
