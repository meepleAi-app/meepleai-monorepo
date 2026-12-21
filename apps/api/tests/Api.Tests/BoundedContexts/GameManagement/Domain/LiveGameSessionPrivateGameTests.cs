using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.SharedKernel.Domain.Exceptions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Domain;

/// <summary>
/// #5315 — una partita live può essere giocata su un gioco privato.
/// </summary>
/// <remarks>
/// Il gioco privato ha la sua colonna, <c>private_game_id</c>, e non passa mai per <c>GameId</c>: quella
/// punta a <c>shared_games</c>, e il companion di tracciamento (ADR-083) cercherebbe nel catalogo un id che
/// non c'è. Le due colonne sono quindi esclusive; una partita senza nessuna delle due resta quella a nome
/// libero di oggi.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5315")]
public sealed class LiveGameSessionPrivateGameTests
{
    [Fact]
    public void Create_WithBothGameIdAndPrivateGameId_ThrowsValidationException()
    {
        var act = () => LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "Terraforming Mars",
            gameId: Guid.NewGuid(),
            privateGameId: Guid.NewGuid());

        act.Should().Throw<ValidationException>(
            "un gioco del catalogo e uno privato insieme non dicono quale gioco si sta giocando");
    }

    [Fact]
    public void Create_WithOnlyPrivateGameId_SetsPrivateGameId_AndLeavesGameIdNull()
    {
        var privateGameId = Guid.NewGuid();

        var session = LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "Il gioco di casa",
            privateGameId: privateGameId);

        session.PrivateGameId.Should().Be(privateGameId);
        session.GameId.Should().BeNull("l'id di un gioco privato non va mai nella colonna del catalogo");
    }

    [Fact]
    public void Create_WithOnlyGameId_LeavesPrivateGameIdNull()
    {
        var gameId = Guid.NewGuid();

        var session = LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "Wingspan",
            gameId: gameId);

        session.GameId.Should().Be(gameId);
        session.PrivateGameId.Should().BeNull();
    }

    [Fact]
    public void Create_WithEmptyPrivateGameId_ThrowsValidationException()
    {
        // Guid.Empty non è un gioco: salvato, la chiave esterna verso private_games lo rifiuterebbe solo al
        // SaveChanges, con un 500 invece di un errore di validazione.
        var act = () => LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: Guid.NewGuid(),
            gameName: "Il gioco di casa",
            privateGameId: Guid.Empty);

        act.Should().Throw<ValidationException>();
    }
}
