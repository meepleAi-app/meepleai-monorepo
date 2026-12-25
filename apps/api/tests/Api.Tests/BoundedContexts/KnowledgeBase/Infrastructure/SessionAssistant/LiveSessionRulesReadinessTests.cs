using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.SessionAssistant;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Infrastructure.SessionAssistant;

/// <summary>
/// #4729: whether the game of a live session has a rulebook the assistant can consult. It follows the definition
/// the session-creation gate already uses (<c>GetKbReadinessQuery</c>) so that a panel notice and a 422 never
/// contradict each other, and says nothing (<c>null</c>) where it cannot tell: no game, or a private game that is not
/// the host's. The host's private game (#5350) is covered on Postgres by SessionAssistantPanelEndpointTests.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public sealed class LiveSessionRulesReadinessTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 10, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Host = Guid.NewGuid();

    private readonly Mock<IMediator> _mediator = new();
    private readonly MeepleAiDbContext _db;
    private readonly LiveSessionRulesReadiness _sut;

    public LiveSessionRulesReadinessTests()
    {
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new MeepleAiDbContext(options, new Mock<IMediator>().Object, new Mock<IDomainEventCollector>().Object);
        _sut = new LiveSessionRulesReadiness(_mediator.Object, _db, new RagAccessService(_db));
    }

    public void Dispose()
    {
        _db.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<Guid> CatalogGameAsync()
    {
        var id = Guid.NewGuid();
        _db.SharedGames.Add(new SharedGameEntity
        {
            Id = id,
            Title = "Azul",
            YearPublished = 2017,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 45,
            MinAge = 8,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            Description = string.Empty,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = Now,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return id;
    }

    private void KbReadinessIs(Guid gameId, bool isReady, string state, Guid? forUser = null) =>
        _mediator.Setup(m => m.Send(
                It.Is<GetKbReadinessQuery>(q => q.GameId == gameId && q.Viewer.Equals(PdfViewer.User(forUser ?? Host))),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new KbReadinessDto(isReady, state, isReady ? 1 : 0, 0, []));

    [Fact]
    public async Task NoGame_SaysNothing()
    {
        var result = await _sut.HasIndexedRulesAsync(gameId: null, Host, TestContext.Current.CancellationToken);

        result.Should().BeNull();
        _mediator.Verify(m => m.Send(It.IsAny<GetKbReadinessQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnIdOfNoGame_SaysNothing_RatherThanClaimingThereIsNoRulebook()
    {
        // The id is neither a catalog game nor a private game: there is no rulebook to speak of, so nothing is claimed.
        // A private game has its own answer since #5350, covered on Postgres by SessionAssistantPanelEndpointTests.
        var result = await _sut.HasIndexedRulesAsync(Guid.NewGuid(), Host, TestContext.Current.CancellationToken);

        result.Should().BeNull();
        _mediator.Verify(m => m.Send(It.IsAny<GetKbReadinessQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnotherUsersPrivateGame_SaysNothing()
    {
        // #5350: the answers would refuse it (RagAccessService rule 4), so there is no rulebook of it to speak of.
        var id = Guid.NewGuid();
        _db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = id,
            OwnerId = Guid.NewGuid(),
            Title = "Il prototipo di un altro",
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await _sut.HasIndexedRulesAsync(id, Host, TestContext.Current.CancellationToken);

        result.Should().BeNull();
    }

    [Fact]
    public async Task CatalogGameWithAReadyRulebook_IsTrue()
    {
        var gameId = await CatalogGameAsync();
        KbReadinessIs(gameId, isReady: true, "Ready");

        var result = await _sut.HasIndexedRulesAsync(gameId, Host, TestContext.Current.CancellationToken);

        result.Should().BeTrue();
    }

    [Fact]
    public async Task CatalogGameWithoutAReadyRulebook_IsFalse()
    {
        // Why it is not ready (no PDF, still indexing, failed, partially ready) is the readiness rule's own business and
        // is covered by GetKbReadinessQueryHandlerTests: this probe only forwards its verdict.
        var gameId = await CatalogGameAsync();
        KbReadinessIs(gameId, isReady: false, "None");

        var result = await _sut.HasIndexedRulesAsync(gameId, Host, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
    }

    [Fact]
    public async Task AsksTheReadinessOfThatGame_NotAnotherOne()
    {
        var gameId = await CatalogGameAsync();
        var otherGame = await CatalogGameAsync();
        KbReadinessIs(gameId, isReady: false, "None");
        KbReadinessIs(otherGame, isReady: true, "Ready");

        var result = await _sut.HasIndexedRulesAsync(gameId, Host, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
    }

    [Fact]
    public async Task AsksTheReadinessForTheHost_TheOneTheAssistantReadsFor()
    {
        // #5281 (ADR-101 §9): cerca_regole reads the public PDFs and the host's, so the rulebook is ready when it is ready
        // for the host — not for whoever uploaded a private PDF of the game.
        var gameId = await CatalogGameAsync();
        KbReadinessIs(gameId, isReady: false, "None");
        KbReadinessIs(gameId, isReady: true, "Ready", forUser: Guid.NewGuid());

        var result = await _sut.HasIndexedRulesAsync(gameId, Host, TestContext.Current.CancellationToken);

        result.Should().BeFalse();
    }
}
