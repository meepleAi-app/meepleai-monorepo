using Api.BoundedContexts.GameManagement.Application.DTOs;
using Api.BoundedContexts.GameManagement.Application.Queries;
using Api.BoundedContexts.UserLibrary.Application.DTOs;
using Api.BoundedContexts.UserLibrary.Application.Queries.PrivateGames;
using Api.Middleware.Exceptions;
using Api.Routing;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Moq;
using Xunit;

namespace Api.Tests.Routing;

/// <summary>
/// #5367 (D10, A-13): the follow-up questions of the game chat are asked for a catalog game and for a private game of
/// the asker alike. The model needs the title of the game; <see cref="QaFollowUps.GameTitleAsync"/> finds it where the
/// game is, and says nothing (null) where the asker has no game to ask about.
/// </summary>
/// <remarks>
/// The mediator is the only collaborator, so the tests set up what each query answers and read back what was asked.
/// The wire, with the database and the scripted model, is proved by <c>ChatThreadAnswersEndpointTests</c>.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5367")]
public sealed class QaFollowUpsTests
{
    private static readonly Guid GameId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();

    private readonly Mock<IMediator> _mediator = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static GameDto CatalogGame(string title) =>
        new(GameId, title, null, null, null, null, null, null, null, DateTime.UtcNow);

    private static PrivateGameDto PrivateGame(string title) =>
        new(GameId, UserId, "Manual", null, title, null, null, 1, 4, null, null, null, null, null,
            DateTime.UtcNow, null, null, false);

    private void TheCatalogAnswers(GameDto? game) =>
        _mediator
            .Setup(m => m.Send(It.Is<GetGameByIdQuery>(q => q.GameId == GameId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(game);

    [Fact]
    public async Task GameTitleAsync_ACatalogGame_IsItsTitle()
    {
        TheCatalogAnswers(CatalogGame("Coloni"));

        var title = await QaFollowUps.GameTitleAsync(_mediator.Object, GameId, UserId, Ct);

        title.Should().Be("Coloni");
        _mediator.Verify(
            m => m.Send(It.IsAny<GetPrivateGameQuery>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "a game of the catalog is found first, and the private games of the asker are not looked at");
    }

    [Fact]
    public async Task GameTitleAsync_APrivateGameOfTheAsker_IsItsTitle()
    {
        TheCatalogAnswers(null);
        _mediator
            .Setup(m => m.Send(
                It.Is<GetPrivateGameQuery>(q => q.PrivateGameId == GameId && q.UserId == UserId),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(PrivateGame("Draghi di casa"));

        var title = await QaFollowUps.GameTitleAsync(_mediator.Object, GameId, UserId, Ct);

        title.Should().Be("Draghi di casa");
    }

    [Fact]
    public async Task GameTitleAsync_AGameNobodyFinds_IsNull()
    {
        TheCatalogAnswers(null);
        _mediator
            .Setup(m => m.Send(It.IsAny<GetPrivateGameQuery>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new NotFoundException("PrivateGame", GameId.ToString()));

        var title = await QaFollowUps.GameTitleAsync(_mediator.Object, GameId, UserId, Ct);

        title.Should().BeNull();
    }

    [Fact]
    public async Task GameTitleAsync_APrivateGameOfSomeoneElse_IsNull()
    {
        TheCatalogAnswers(null);
        // The handler of GetPrivateGameQuery refuses a game that is not the caller's with a ForbiddenException.
        _mediator
            .Setup(m => m.Send(It.IsAny<GetPrivateGameQuery>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ForbiddenException("You can only view your own private games"));

        var title = await QaFollowUps.GameTitleAsync(_mediator.Object, GameId, UserId, Ct);

        title.Should().BeNull("the title of a game of someone else never reaches the model");
    }
}
