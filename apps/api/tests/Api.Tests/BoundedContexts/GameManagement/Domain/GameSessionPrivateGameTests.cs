using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Domain;

/// <summary>
/// #5315 — il <c>GameSession</c> correlato (quota e storico, ADR-083) può riguardare un gioco privato.
/// </summary>
/// <remarks>
/// Le partite sui giochi privati contano nella quota e nello storico come le altre (decisione dell'utente
/// del 2026-12-10), quindi il loro <c>GameSession</c> esiste: con <c>PrivateGameId</c> e <c>GameId</c>
/// nullo. Esattamente uno dei due, perché una riga di quota senza gioco, o con due giochi, non si legge.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5315")]
public sealed class GameSessionPrivateGameTests
{
    private static List<SessionPlayer> OnePlayer() => [new SessionPlayer("Alice", 1)];

    [Fact]
    public void Constructor_WithBothGameIdAndPrivateGameId_ThrowsArgumentException()
    {
        var act = () => new GameSession(
            Guid.NewGuid(), Guid.NewGuid(), OnePlayer(), Guid.NewGuid(), privateGameId: Guid.NewGuid());

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_WithNeitherGameIdNorPrivateGameId_ThrowsArgumentException()
    {
        var act = () => new GameSession(
            Guid.NewGuid(), gameId: null, OnePlayer(), Guid.NewGuid(), privateGameId: null);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_WithOnlyPrivateGameId_IsValid_AndLeavesGameIdNull()
    {
        var privateGameId = Guid.NewGuid();

        var session = new GameSession(
            Guid.NewGuid(), gameId: null, OnePlayer(), Guid.NewGuid(), privateGameId: privateGameId);

        session.PrivateGameId.Should().Be(privateGameId);
        session.GameId.Should().BeNull();
    }

    [Fact]
    public void Constructor_WithOnlyGameId_LeavesPrivateGameIdNull()
    {
        var gameId = Guid.NewGuid();

        var session = new GameSession(Guid.NewGuid(), gameId, OnePlayer(), Guid.NewGuid());

        session.GameId.Should().Be(gameId);
        session.PrivateGameId.Should().BeNull();
    }

    [Fact]
    public void Reconstitute_CarriesPrivateGameId()
    {
        var privateGameId = Guid.NewGuid();
        var startedAt = new DateTime(2026, 12, 10, 18, 0, 0, DateTimeKind.Utc);

        var session = GameSession.Reconstitute(
            Guid.NewGuid(), null, Guid.NewGuid(), SessionStatus.InProgress, startedAt, null, null, null,
            OnePlayer(), privateGameId: privateGameId);

        session.PrivateGameId.Should().Be(privateGameId);
        session.GameId.Should().BeNull();
    }
}
