using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.GameToolkit.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.Middleware.Exceptions;
using Api.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.BoundedContexts.DocumentProcessing.TestHelpers;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Commands;

/// <summary>
/// #5281, decision of 2026-12-09: on a catalog game a public PDF answers every user, so only an editor or above may
/// make one public. A user contributes a document through a share request, which an admin approves; they may still
/// make their own PDF private.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5281")]
public sealed class SetPdfVisibilityCommandHandlerTests
{
    private readonly Mock<IPdfDocumentRepository> _pdfs = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IAiResponseCacheService> _answerCache = new();
    private readonly Mock<ISemanticResponseCache> _semanticCache = new();
    private readonly Mock<IAiToolkitSuggestionCacheRepository> _toolkitSuggestions = new();
    private readonly Mock<IHybridCacheService> _cache = new();
    private readonly Mock<ICatalogKbFlagProjection> _kbFlag = new();
    private readonly PdfDocument _catalogPdf = new PdfDocumentBuilder().WithGameId(Guid.NewGuid()).Build();

    public SetPdfVisibilityCommandHandlerTests()
    {
        _pdfs.Setup(r => r.GetByIdAsync(_catalogPdf.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_catalogPdf);
    }

    private SetPdfVisibilityCommandHandler Handler() =>
        new(_pdfs.Object, _unitOfWork.Object, _answerCache.Object, _semanticCache.Object, _toolkitSuggestions.Object,
            _cache.Object, _kbFlag.Object, NullLogger<SetPdfVisibilityCommandHandler>.Instance);

    [Fact]
    public async Task AUser_MayNotMakeACatalogPdfPublic()
    {
        _catalogPdf.SharedGameId.Should().NotBeNull("the test needs a PDF on a catalog game");

        var act = () => Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, "user"), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        _catalogPdf.IsPublic.Should().BeFalse();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("editor")]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task TheStaff_MayMakeACatalogPdfPublic(string role)
    {
        var result = await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, role), CancellationToken.None);

        result.Success.Should().BeTrue();
        _catalogPdf.IsPublic.Should().BeTrue();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // Review of #5294: an approved contribution belongs to the catalog. Its contributor is its uploader, so the owner
    // check of the endpoint lets them in; taking it out is for the staff, the only ones who could put it back.
    [Fact]
    public async Task TheContributor_MayNotMakeAnApprovedContributionPrivate()
    {
        var copy = ApprovedCopy();

        var act = () => Handler().Handle(new SetPdfVisibilityCommand(copy.Id, false, "user"), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        copy.IsPublic.Should().BeTrue();
    }

    [Fact]
    public async Task AnAdmin_MayMakeAnApprovedContributionPrivate()
    {
        var copy = ApprovedCopy();

        var result = await Handler().Handle(new SetPdfVisibilityCommand(copy.Id, false, "admin"), CancellationToken.None);

        result.Success.Should().BeTrue();
        copy.IsPublic.Should().BeFalse();
    }

    private PdfDocument ApprovedCopy()
    {
        var source = new PdfDocumentBuilder().Build();
        var copy = PdfDocument.CreateCopy(source, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "pdfs/copy/file_rules.pdf");
        _pdfs.Setup(r => r.GetByIdAsync(copy.Id, It.IsAny<CancellationToken>())).ReturnsAsync(copy);
        return copy;
    }

    // #5281: a PDF that changes visibility changes who it answers, so the answers cached for its game go.
    [Fact]
    public async Task AVisibilityChange_InvalidatesTheCachedAnswersOfItsGame()
    {
        var gameId = _catalogPdf.SharedGameId!.Value;

        await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, "admin"), CancellationToken.None);

        _answerCache.Verify(c => c.InvalidateGameAsync(gameId.ToString(), It.IsAny<CancellationToken>()), Times.Once);
        _semanticCache.Verify(c => c.InvalidateGameAsync(gameId, It.IsAny<CancellationToken>()), Times.Once);
        _toolkitSuggestions.Verify(c => c.DeleteByGameIdAsync(gameId, It.IsAny<CancellationToken>()), Times.Once);
    }

    // Review of #5295: the caches are independent, so one that fails must not leave the others stale.
    [Fact]
    public async Task ACacheThatFails_DoesNotKeepTheOthersStale()
    {
        var gameId = _catalogPdf.SharedGameId!.Value;
        _answerCache.Setup(c => c.InvalidateGameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("redis down"));

        var result = await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, "admin"), CancellationToken.None);

        result.Success.Should().BeTrue("the change is saved; the caches are best effort");
        _semanticCache.Verify(c => c.InvalidateGameAsync(gameId, It.IsAny<CancellationToken>()), Times.Once);
        _toolkitSuggestions.Verify(c => c.DeleteByGameIdAsync(gameId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ARefusedChange_InvalidatesNothing()
    {
        var act = () => Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, "user"), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        _answerCache.VerifyNoOtherCalls();
        _semanticCache.VerifyNoOtherCalls();
        _toolkitSuggestions.VerifyNoOtherCalls();
        _cache.VerifyNoOtherCalls();
        _kbFlag.VerifyNoOtherCalls();
    }

    // #5280: the catalog flag counts the public, indexed PDFs of the game. A PDF made public raises it, the last one made
    // private lowers it: recomputed at once, so the catalog does not wait for the audit job, which would also report a
    // raise as a broken event chain.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AVisibilityChange_RecomputesTheCatalogKbFlagOfItsGame(bool makePublic)
    {
        var gameId = _catalogPdf.SharedGameId!.Value;
        if (!makePublic)
        {
            _catalogPdf.MakePublic();
        }

        await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, makePublic, "admin"), CancellationToken.None);

        _kbFlag.Verify(p => p.RecomputeAsync(gameId, It.IsAny<CancellationToken>()), Times.Once);
    }

    // Review of #5280: the recompute reads the saved visibility, and it is a write that a client disconnecting after the
    // save must not cancel.
    [Fact]
    public async Task TheKbFlagRecompute_RunsAfterTheSave_WithATokenTheRequestCannotCancel()
    {
        var saved = false;
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => saved = true)
            .ReturnsAsync(1);
        var savedBeforeTheRecompute = false;
        var recomputeToken = new CancellationToken(canceled: true);
        _kbFlag.Setup(p => p.RecomputeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>((_, ct) =>
            {
                savedBeforeTheRecompute = saved;
                recomputeToken = ct;
            })
            .ReturnsAsync((bool?)null);
        using var request = new CancellationTokenSource();

        await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, "admin"), request.Token);

        savedBeforeTheRecompute.Should().BeTrue();
        recomputeToken.CanBeCanceled.Should().BeFalse();
    }

    [Fact]
    public async Task AKbFlagRecomputeThatFails_DoesNotFailTheChange()
    {
        _kbFlag.Setup(p => p.RecomputeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db timeout"));

        var result = await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, "admin"), CancellationToken.None);

        result.Success.Should().BeTrue("the change is saved; the flag is caught up by the audit job");
        _catalogPdf.IsPublic.Should().BeTrue();
    }

    // #5281: the KB views of a PDF are cached per viewer for an hour with the access check inside: a PDF made private
    // stayed readable to whoever had opened it. A visibility change clears them, with the tags the deletion paths use.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AVisibilityChange_InvalidatesTheKbViewsOfThePdf(bool makePublic)
    {
        if (!makePublic)
        {
            _catalogPdf.MakePublic();
        }

        await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, makePublic, "admin"), CancellationToken.None);

        _cache.Verify(c => c.RemoveByTagAsync($"kbDoc:{_catalogPdf.Id:N}", It.IsAny<CancellationToken>()), Times.Once);
        _cache.Verify(c => c.RemoveByTagAsync($"kbChunks:{_catalogPdf.Id:N}", It.IsAny<CancellationToken>()), Times.Once);
        // The Discover feed lists only public PDFs, from one cache shared by everyone.
        _cache.Verify(c => c.RemoveByTagAsync("recentDocs", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AKbViewCacheThatFails_DoesNotKeepTheOtherStale()
    {
        _cache.Setup(c => c.RemoveByTagAsync($"kbDoc:{_catalogPdf.Id:N}", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("redis down"));

        var result = await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, true, "admin"), CancellationToken.None);

        result.Success.Should().BeTrue("the change is saved; the caches are best effort");
        _cache.Verify(c => c.RemoveByTagAsync($"kbChunks:{_catalogPdf.Id:N}", It.IsAny<CancellationToken>()), Times.Once);
    }


    [Fact]
    public async Task AUser_MayMakeTheirCatalogPdfPrivate()
    {
        _catalogPdf.MakePublic();

        var result = await Handler().Handle(new SetPdfVisibilityCommand(_catalogPdf.Id, false, "user"), CancellationToken.None);

        result.Success.Should().BeTrue();
        _catalogPdf.IsPublic.Should().BeFalse();
    }
}
