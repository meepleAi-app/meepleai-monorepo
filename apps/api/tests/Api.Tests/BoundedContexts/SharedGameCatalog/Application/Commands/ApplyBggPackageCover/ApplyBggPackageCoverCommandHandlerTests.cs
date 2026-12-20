using Api.BoundedContexts.SharedGameCatalog.Application.Commands.ApplyBggPackageCover;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Covers;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.Commands.ApplyBggPackageCover;

/// <summary>
/// #5452: la scrittura in DB del seed dal pacchetto delle copertine BGG. Decisioni dell'owner del
/// 2026-12-20: contesti Card e Hero, mai Social, e nessuna sovrascrittura di ciò che c'è già. La
/// persistenza vera del reconcile su Postgres è coperta dal test d'integrazione del livello.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5452")]
public sealed class ApplyBggPackageCoverCommandHandlerTests
{
    private const string PackageKey = "bgg-covers/13/cover.png";
    private static readonly Guid AdminId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");

    private readonly Mock<ISharedGameRepository> _repository = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<ISharedGameCacheInvalidator> _cache = new();

    private ApplyBggPackageCoverCommandHandler CreateHandler() =>
        new(_repository.Object, _unitOfWork.Object, _cache.Object, NullLogger<ApplyBggPackageCoverCommandHandler>.Instance);

    private SharedGame GivenGame(Action<SharedGame>? arrange = null)
    {
        var game = SharedGame.Create(
            "Catan", 1995, "desc", 3, 4, 90, 10, 2.5m, 7.8m, string.Empty, string.Empty, null, AdminId);
        arrange?.Invoke(game);
        _repository.Setup(r => r.GetByIdAsync(game.Id, It.IsAny<CancellationToken>())).ReturnsAsync(game);
        return game;
    }

    private Task<ApplyBggPackageCoverResult> Apply(SharedGame game) =>
        CreateHandler().Handle(new ApplyBggPackageCoverCommand(game.Id, PackageKey, AdminId), CancellationToken.None);

    [Fact]
    public async Task AGameWithNoBggKey_GetsTheKey_AndCardAndHeroOnBgg_ButNotSocial()
    {
        var game = GivenGame();

        var result = await Apply(game);

        game.BggCoverR2Key.Should().Be(PackageKey);
        game.CoverAssignments.Should().HaveCount(2).And.OnlyContain(a => a.Source == CoverAssignmentSource.Bgg);
        game.CoverAssignments.Select(a => a.Context).Should().BeEquivalentTo([CoverContext.Card, CoverContext.Hero],
            "Social è l'anteprima condivisa fuori dall'app: l'owner l'ha esclusa");
        result.KeySet.Should().BeTrue();
        result.AssignedContexts.Should().BeEquivalentTo([CoverContext.Card, CoverContext.Hero]);

        _repository.Verify(r => r.Update(game), Times.Once);
        _repository.Verify(r => r.ReconcileCoverAssignmentsAsync(game, It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _cache.Verify(c => c.EvictDetailAndListAsync(game.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AContextAnAdminAlreadyChose_IsLeftAsItIs_AndOnlyTheFreeOneGoesToBgg()
    {
        var game = GivenGame(g =>
        {
            g.SetBggCover(PackageKey);
            g.AssignCover(CoverContext.Hero, CoverAssignmentSource.Pdf, AdminId, 0.2, 0.8);
        });

        var result = await Apply(game);

        var hero = game.CoverAssignments.Single(a => a.Context == CoverContext.Hero);
        hero.Source.Should().Be(CoverAssignmentSource.Pdf, "il seed non sovrascrive una scelta dell'admin");
        hero.FocalX.Should().Be(0.2);
        game.CoverAssignments.Single(a => a.Context == CoverContext.Card).Source.Should().Be(CoverAssignmentSource.Bgg);
        result.KeySet.Should().BeFalse();
        result.AssignedContexts.Should().Equal(CoverContext.Card);
        _repository.Verify(r => r.Update(It.IsAny<SharedGame>()), Times.Never, "le colonne della radice non cambiano");
        _repository.Verify(r => r.ReconcileCoverAssignmentsAsync(game, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ADifferentBggKeyAlreadySet_IsKept()
    {
        var game = GivenGame(g => g.SetBggCover("bgg-covers/13/cover.jpg"));

        var result = await Apply(game);

        game.BggCoverR2Key.Should().Be("bgg-covers/13/cover.jpg", "l'ha scritta un admin con una ri-ospitatura più recente");
        result.KeySet.Should().BeFalse();
        result.AssignedContexts.Should().BeEquivalentTo([CoverContext.Card, CoverContext.Hero]);
    }

    [Fact]
    public async Task AGameAlreadyInPlace_IsNotWritten_AndTheCacheIsNotTouched()
    {
        var game = GivenGame(g =>
        {
            g.SetBggCover(PackageKey);
            g.AssignCover(CoverContext.Card, CoverAssignmentSource.Bgg, AdminId);
            g.AssignCover(CoverContext.Hero, CoverAssignmentSource.Wikidata, AdminId);
        });

        var result = await Apply(game);

        result.KeySet.Should().BeFalse();
        result.AssignedContexts.Should().BeEmpty();
        _repository.Verify(r => r.Update(It.IsAny<SharedGame>()), Times.Never);
        _repository.Verify(r => r.ReconcileCoverAssignmentsAsync(It.IsAny<SharedGame>(), It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _cache.Verify(c => c.EvictDetailAndListAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AMissingGame_IsNotFound()
    {
        _repository.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SharedGame?)null);

        var act = () => CreateHandler().Handle(
            new ApplyBggPackageCoverCommand(Guid.NewGuid(), PackageKey, AdminId), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
