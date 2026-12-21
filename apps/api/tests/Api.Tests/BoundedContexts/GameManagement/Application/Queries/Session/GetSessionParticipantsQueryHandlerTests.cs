using Api.BoundedContexts.GameManagement.Application.Queries.Session;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Queries.Session;

/// <summary>
/// #4780 — every participant of a session reads the others' names, and a user without a usable one appeared under
/// their address (<c>User.DisplayName ?? User.Email</c>). A guest keeps the name they typed; a user is shown by name,
/// never by an address.
/// <para>
/// #5338 — the list links who joined to their account, and anyone signed in could read it for any game: now only who
/// is part of the game reads it, and anyone else gets the answer of a game that does not exist.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "4780")]
[Trait("Issue", "5338")]
public sealed class GetSessionParticipantsQueryHandlerTests : IDisposable
{
    private readonly MeepleAiDbContext _db;
    private readonly GetSessionParticipantsQueryHandler _handler;
    private readonly Guid _host = Guid.NewGuid(); // #5338: the creator of the game under test

    public GetSessionParticipantsQueryHandlerTests()
    {
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new MeepleAiDbContext(options, new Mock<IMediator>().Object, new Mock<IDomainEventCollector>().Object);
        _handler = new GetSessionParticipantsQueryHandler(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData(null, "Giocatore")]
    [InlineData("marta.rossi@example.com", "Giocatore")]
    [InlineData("Marta (marta.rossi@example.com)", "Giocatore")]
    [InlineData("marta@vecchio.it", "Giocatore")]
    [InlineData("Marta Rossi", "Marta Rossi")]
    public async Task Handle_AUserIsNeverShownByAnAddress(string? profileName, string shown)
    {
        var sessionId = Game(_host);
        var userId = Guid.NewGuid();
        _db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = "marta.rossi@example.com",
            DisplayName = profileName,
            Role = "user",
            Tier = "free",
            CreatedAt = DateTime.UtcNow,
        });
        _db.SessionParticipants.Add(Participant(sessionId, userId, guestName: null));
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await _handler.Handle(new GetSessionParticipantsQuery(sessionId, _host), TestContext.Current.CancellationToken);

        result.Should().ContainSingle().Which.DisplayName.Should().Be(shown);
    }

    [Fact]
    public async Task Handle_AGuestKeepsTheNameTheyTyped_InTheOrderTheyJoined()
    {
        var sessionId = Game(_host);
        var first = Participant(sessionId, userId: null, guestName: "Luca");
        var second = Participant(sessionId, userId: null, guestName: "Anna");
        second.JoinedAt = first.JoinedAt.AddMinutes(1);
        _db.SessionParticipants.AddRange(second, first);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await _handler.Handle(new GetSessionParticipantsQuery(sessionId, _host), TestContext.Current.CancellationToken);

        result.Select(p => p.DisplayName).Should().Equal("Luca", "Anna");
    }

    [Theory]
    [InlineData("its creator")]
    [InlineData("an account seated at it")]
    [InlineData("who joined it")]
    [InlineData("who joined it and left")]
    public async Task Handle_WhoIsPartOfTheGame_ReadsWhoJoinedIt(string reader)
    {
        var sessionId = Game(_host);
        var viewer = Guid.NewGuid();
        _db.SessionParticipants.Add(Participant(sessionId, userId: null, guestName: "Luca"));
        switch (reader)
        {
            case "its creator":
                viewer = _host;
                break;
            case "an account seated at it":
                Seat(sessionId, viewer, isActive: true);
                break;
            default:
                var joined = Participant(sessionId, viewer, guestName: null);
                joined.LeftAt = reader.EndsWith("left", StringComparison.Ordinal) ? DateTime.UtcNow : null;
                _db.SessionParticipants.Add(joined);
                break;
        }
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await _handler.Handle(new GetSessionParticipantsQuery(sessionId, viewer), TestContext.Current.CancellationToken);

        result.Should().Contain(p => p.GuestName == "Luca");
    }

    [Theory]
    [InlineData("a stranger")]
    [InlineData("a seat removed from the table")]
    [InlineData("the creator of another game")]
    [InlineData("an account seated at another game")]
    [InlineData("who joined another game")]
    [InlineData("anyone, for a game that does not exist")]
    public async Task Handle_AnyoneElse_GetsTheAnswerOfAGameThatDoesNotExist(string reader)
    {
        var sessionId = Game(_host);
        var other = Game(Guid.NewGuid());
        var viewer = Guid.NewGuid();
        _db.SessionParticipants.Add(Participant(sessionId, userId: null, guestName: "Luca"));
        switch (reader)
        {
            case "a seat removed from the table":
                Seat(sessionId, viewer, isActive: false);
                break;
            case "the creator of another game":
                viewer = _db.LiveGameSessions.Local.Single(s => s.Id == other).CreatedByUserId!.Value;
                break;
            case "an account seated at another game":
                Seat(other, viewer, isActive: true);
                break;
            case "who joined another game":
                _db.SessionParticipants.Add(Participant(other, viewer, guestName: null));
                break;
            case "anyone, for a game that does not exist":
                viewer = _host;
                sessionId = Guid.NewGuid();
                break;
        }
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var act = () => _handler.Handle(new GetSessionParticipantsQuery(sessionId, viewer), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    private Guid Game(Guid creatorId)
    {
        var id = Guid.NewGuid();
        _db.LiveGameSessions.Add(new LiveGameSessionEntity
        {
            Id = id,
            SessionCode = id.ToString("N")[..6],
            GameName = "Catan",
            CreatedByUserId = creatorId,
            ScoringConfigJson = "{}",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        return id;
    }

    private void Seat(Guid sessionId, Guid userId, bool isActive) => _db.SessionPlayers.Add(new SessionPlayerEntity
    {
        Id = Guid.NewGuid(),
        LiveGameSessionId = sessionId,
        UserId = userId,
        DisplayName = "Seduto",
        Color = "Red",
        Role = "Player",
        JoinedAt = DateTime.UtcNow,
        IsActive = isActive,
    });

    private static SessionParticipantEntity Participant(Guid sessionId, Guid? userId, string? guestName) => new()
    {
        Id = Guid.NewGuid(),
        SessionId = sessionId,
        UserId = userId,
        GuestName = guestName,
        Role = "Player",
        ConnectionToken = "123456",
        JoinedAt = DateTime.UtcNow,
    };
}
