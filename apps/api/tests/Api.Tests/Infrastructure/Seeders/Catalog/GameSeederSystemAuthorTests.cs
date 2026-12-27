using Api.Infrastructure.Seeders;
using Api.Infrastructure.Seeders.Catalog;
using Api.Models;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Infrastructure.Seeders.Catalog;

/// <summary>
/// #5515, gruppo H: il seed del catalogo scrive come autore l'admin che trova (SeedOrchestrator.ResolveSystemUserIdAsync),
/// e <see cref="Guid.Empty"/> quando non ne trova. Con la chiave verso users quell'id vuoto fallirebbe l'inserimento con
/// 23503: il gioco messo dal sistema ha l'autore NULL.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5515")]
public sealed class GameSeederSystemAuthorTests
{
    private static readonly Guid AdminId = Guid.Parse("4f6c2a1e-8b3d-4c5e-9f70-1a2b3c4d5e6f");

    public enum Factory
    {
        FromBggData,
        FromEnhancedData,
    }

    [Theory]
    [InlineData(Factory.FromBggData)]
    [InlineData(Factory.FromEnhancedData)]
    public void WithoutAnAdmin_TheSeededGameHasNoAuthor_TheSystemIsNull(Factory factory)
    {
        var game = Create(factory, Guid.Empty);

        game.CreatedBy.Should().BeNull("Guid.Empty is nobody: the key to users would refuse it");
    }

    [Theory]
    [InlineData(Factory.FromBggData)]
    [InlineData(Factory.FromEnhancedData)]
    public void WithAnAdmin_TheSeededGameIsTheAdmins(Factory factory)
    {
        var game = Create(factory, AdminId);

        game.CreatedBy.Should().Be(AdminId);
    }

    [Fact]
    public void AuthorOrSystem_TurnsOnlyTheEmptyIdIntoNull()
    {
        GameSeeder.AuthorOrSystem(Guid.Empty).Should().BeNull();
        GameSeeder.AuthorOrSystem(AdminId).Should().Be(AdminId);
    }

    private static Api.Infrastructure.Entities.SharedGameCatalog.SharedGameEntity Create(Factory factory, Guid systemUserId) =>
        factory switch
        {
            Factory.FromBggData => GameSeeder.CreateFromBggData(
                new BggGameDetailsDto(
                    BggId: 13, Name: "Catan", Description: "Trade and build", YearPublished: 1995,
                    MinPlayers: 3, MaxPlayers: 4, PlayingTime: 90, MinPlayTime: 60, MaxPlayTime: 120, MinAge: 10,
                    AverageRating: 7.1, BayesAverageRating: 7.0, UsersRated: 1000, AverageWeight: 2.3,
                    ThumbnailUrl: null, ImageUrl: null,
                    Categories: [], Mechanics: [], Designers: [], Publishers: []),
                "en",
                systemUserId),
            Factory.FromEnhancedData => GameSeeder.CreateFromEnhancedData(
                new SeedManifestGame { Title = "Catan", BggId = 13, Language = "en", Description = "Trade and build" },
                systemUserId),
            _ => throw new ArgumentOutOfRangeException(nameof(factory)),
        };
}
