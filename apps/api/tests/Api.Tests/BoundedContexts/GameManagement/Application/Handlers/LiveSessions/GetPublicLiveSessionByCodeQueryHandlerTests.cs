using Api.BoundedContexts.GameManagement.Application.DTOs.LiveSessions;
using Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Handlers.LiveSessions;

/// <summary>
/// Unit tests for <see cref="GetPublicLiveSessionByCodeQueryHandler"/> — the narrow, code-as-capability
/// public lobby projection (#2590). Asserts unknown code → null and that the projected DTO type carries
/// no sensitive members (UserId / CreatedByUserId / Notes); and (#5323) that a seat name is shown only when
/// <c>PlayerDisplayNames.ForPublic</c> finds it fit against the linked user's address.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public sealed class GetPublicLiveSessionByCodeQueryHandlerTests : IDisposable
{
    private readonly Mock<ILiveSessionRepository> _repo = new();
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();

    private GetPublicLiveSessionByCodeQueryHandler Sut() => new(_repo.Object, _db);

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Handle_UnknownCode_ReturnsNull()
    {
        _repo.Setup(r => r.GetByCodeAsync("NOPE12", It.IsAny<CancellationToken>()))
             .ReturnsAsync((LiveGameSession?)null);

        var result = await Sut().Handle(new GetPublicLiveSessionByCodeQuery("NOPE12"), CancellationToken.None);

        result.Should().BeNull();
    }

    [Fact]
    public async Task Handle_KnownCode_ProjectsNarrowDto()
    {
        var session = LiveGameSession.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Catan", TimeProvider.System, gameId: Guid.NewGuid());
        session.AddPlayer(SeedUser("alice.bianchi@example.test", "Alice"), "Alice", PlayerColor.Red); // linked user
        _repo.Setup(r => r.GetByCodeAsync(session.SessionCode, It.IsAny<CancellationToken>()))
             .ReturnsAsync(session);

        var result = await Sut().Handle(
            new GetPublicLiveSessionByCodeQuery(session.SessionCode), CancellationToken.None);

        result.Should().NotBeNull();
        result!.Id.Should().Be(session.Id);
        result.SessionCode.Should().Be(session.SessionCode);
        result.GameName.Should().Be("Catan");
        result.GameSlug.Should().Be("catan");
        result.Players.Should().ContainSingle();
        result.Players[0].DisplayName.Should().Be("Alice");
        result.Players[0].Color.Should().Be(PlayerColor.Red);
    }

    [Theory]
    [InlineData("paolo.neri@example.test", "paolo.neri")]                          // the part before the @
    [InlineData("paolo.neri@example.test", "Paolo.Neri")]                          // ... in another case
    [InlineData("paolo.neri@example.test", "paolo.neri (2)")]                      // ... with a seat suffix
    [InlineData("marta+games@example.test", "martagames")]                        // ... as an invitation stores it
    [InlineData("marta.rossi@example.test", "marta.rossi@example.test")]           // the address
    [InlineData("luca.bianchi@example.test", "Luca (luca.bianchi@example.test)")]  // a name holding the address
    public async Task Handle_LinkedSeatWhoseProfileIsNamedAfterTheAddress_ShowsTheNeutralName(
        string email, string profileName)
    {
        var session = SessionWith((SeedUser(email, profileName), "Il Capitano"));

        var result = await Sut().Handle(
            new GetPublicLiveSessionByCodeQuery(session.SessionCode), CancellationToken.None);

        result!.Players.Should().ContainSingle()
            .Which.DisplayName.Should().Be("Giocatore", "#5323: an anonymous lobby shows neither the address nor its part before the @");
    }

    [Theory]
    [Trait("Issue", "5338")]
    [InlineData("paolo.neri")]    // the part of the account's address before the @
    [InlineData("Il Capitano")]   // any name
    [InlineData("Paolo")]         // the profile's own name
    public async Task Handle_LinkedSeat_ShowsTheProfileName_WhateverTheSeatSays(string seat)
    {
        // #5338: the host links any account and names the seat as they like; judged against the account's address,
        // the seat name made the lobby an oracle on the part before the @.
        var session = SessionWith((SeedUser("paolo.neri@example.test", "Paolo"), seat));

        var result = await Sut().Handle(
            new GetPublicLiveSessionByCodeQuery(session.SessionCode), CancellationToken.None);

        result!.Players.Should().ContainSingle().Which.DisplayName.Should().Be("Paolo");
    }

    [Fact]
    [Trait("Issue", "5338")]
    public async Task Handle_RemovedSeat_IsNotListed()
    {
        var session = SessionWith((null, "Anna"), (null, "Tolto"));
        var removed = session.Players[1].Id;
        session.RemovePlayer(removed, TimeProvider.System);

        var result = await Sut().Handle(
            new GetPublicLiveSessionByCodeQuery(session.SessionCode), CancellationToken.None);

        result!.Players.Select(p => p.DisplayName).Should().Equal(
            new[] { "Anna" }, "a seat taken away from the table has no place on a page anyone reads");
    }

    [Fact]
    public async Task Handle_GuestSeats_AreJudgedByShape()
    {
        var session = SessionWith(
            (null, "ospite.gialli@example.test"), (null, "Lia (lia.rosa@example.test)"), (null, "Ospite"));

        var result = await Sut().Handle(
            new GetPublicLiveSessionByCodeQuery(session.SessionCode), CancellationToken.None);

        result!.Players.Select(p => p.DisplayName).Should().Equal(
            new[] { "Giocatore", "Giocatore", "Ospite" },
            "a guest has no address to compare with: a name that is or holds an address goes, a plain one stays");
    }

    [Fact]
    public async Task Handle_LinkedSeatWithoutAUsersRow_ShowsTheNeutralName()
    {
        // No users row for this id: nothing to compare the seat with, so the lobby stays neutral (#5323). On Postgres
        // only a read racing the deletion of the user sees this: session_players.UserId is ON DELETE SET NULL, and a
        // deleted user's seat comes back as a guest's, judged by shape. The in-memory database has no foreign key.
        var session = SessionWith((Guid.NewGuid(), "paolo.neri"));

        var result = await Sut().Handle(
            new GetPublicLiveSessionByCodeQuery(session.SessionCode), CancellationToken.None);

        result!.Players.Should().ContainSingle().Which.DisplayName.Should().Be("Giocatore");
    }

    [Fact]
    public async Task Handle_KeepsEverySeat_AndOnlyTheUnfitNamesBecomeNeutral()
    {
        var session = SessionWith(
            (SeedUser("anna.verdi@example.test", "Anna"), "Anna"),
            (SeedUser("paolo.neri@example.test", "paolo.neri"), "paolo.neri"),
            (null, "Ospite"));

        var result = await Sut().Handle(
            new GetPublicLiveSessionByCodeQuery(session.SessionCode), CancellationToken.None);

        result!.Players.Select(p => (p.Id, p.DisplayName)).Should().Equal(
            new[]
            {
                (session.Players[0].Id, "Anna"),
                (session.Players[1].Id, "Giocatore"),
                (session.Players[2].Id, "Ospite"),
            },
            "nobody leaves the scoreboard and each seat keeps its id");
    }

    [Fact]
    public void PublicDto_HasNoSensitiveMembers()
    {
        // Compile-time + reflection guard: the public projection must never expose identity/private fields.
        typeof(PublicLiveSessionPlayerDto).GetProperty("UserId").Should().BeNull();
        typeof(PublicLiveSessionDto).GetProperty("CreatedByUserId").Should().BeNull();
        typeof(PublicLiveSessionDto).GetProperty("Notes").Should().BeNull();
        typeof(PublicLiveSessionDto).GetProperty("RoundScores").Should().BeNull();
        typeof(PublicLiveSessionDto).GetProperty("Teams").Should().BeNull();
        typeof(PublicLiveSessionDto).GetProperty("Visibility").Should().BeNull();
    }

    /// <summary>A users row with <paramref name="email"/> and <paramref name="displayName"/>; returns its id.</summary>
    private Guid SeedUser(string email, string displayName)
    {
        var id = Guid.NewGuid();
        _db.Users.Add(new UserEntity
        {
            Id = id,
            Email = email,
            DisplayName = displayName,
            Role = "user",
            CreatedAt = DateTime.UtcNow,
        });
        _db.SaveChanges();
        return id;
    }

    /// <summary>A session with the given seats, in order, returned by the repository for its code.</summary>
    private LiveGameSession SessionWith(params (Guid? UserId, string Seat)[] seats)
    {
        var session = LiveGameSession.Create(
            Guid.NewGuid(), Guid.NewGuid(), "Catan", TimeProvider.System, gameId: Guid.NewGuid());
        var colors = Enum.GetValues<PlayerColor>();
        for (var i = 0; i < seats.Length; i++)
        {
            session.AddPlayer(seats[i].UserId, seats[i].Seat, colors[i]);
        }
        _repo.Setup(r => r.GetByCodeAsync(session.SessionCode, It.IsAny<CancellationToken>()))
             .ReturnsAsync(session);
        return session;
    }
}
