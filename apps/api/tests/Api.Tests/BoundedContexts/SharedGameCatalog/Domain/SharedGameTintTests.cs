using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.SharedKernel.Domain.Covers;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Domain;

/// <summary>
/// #5305: la tinta scelta da un admin per un gioco del catalogo. <c>null</c> vuol dire «automatica»:
/// vale la tinta calcolata dalla copertina.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
public sealed class SharedGameTintTests
{
    [Fact]
    public void A_new_game_has_no_tint_chosen_by_hand()
    {
        CreateSharedGame().TintOverride.Should().BeNull();
    }

    [Fact]
    public void SetTintOverride_sets_the_tint_and_touches_ModifiedAt()
    {
        var game = CreateSharedGame();
        var before = game.ModifiedAt;

        game.SetTintOverride(GameTint.Notte);

        game.TintOverride.Should().Be(GameTint.Notte);
        game.ModifiedAt.Should().NotBe(before);
        game.ModifiedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void SetTintOverride_null_goes_back_to_automatic()
    {
        var game = CreateSharedGame();
        game.SetTintOverride(GameTint.Sabbia);

        game.SetTintOverride(null);

        game.TintOverride.Should().BeNull();
    }

    [Fact]
    public void SetTintOverride_refuses_a_tint_outside_the_list()
    {
        var game = CreateSharedGame();
        game.SetTintOverride(GameTint.Bosco);

        var act = () => game.SetTintOverride((GameTint)42);

        act.Should().Throw<Api.SharedKernel.Domain.Exceptions.ValidationException>();
        game.TintOverride.Should().Be(GameTint.Bosco, "una tinta rifiutata non cambia niente");
    }

    private static SharedGame CreateSharedGame() =>
        SharedGame.Create(
            title: "Test Game",
            yearPublished: 2024,
            description: "A test game for tint tests",
            minPlayers: 2,
            maxPlayers: 4,
            playingTimeMinutes: 60,
            minAge: 10,
            complexityRating: 2.5m,
            averageRating: 7.0m,
            imageUrl: "https://example.com/test.jpg",
            thumbnailUrl: "https://example.com/test-thumb.jpg",
            rules: GameRules.Create("Test rules", "en"),
            createdBy: Guid.NewGuid());
}
