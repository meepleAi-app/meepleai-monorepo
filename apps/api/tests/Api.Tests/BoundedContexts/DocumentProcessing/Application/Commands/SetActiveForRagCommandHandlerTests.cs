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
/// #5289: <c>SetActiveForRagCommand</c> promised that a deactivated PDF leaves the search, and no search read the flag.
/// Now that every search does, taking a PDF out hides it from every answer: a public catalog PDF, or an approved
/// contribution, only the staff take out or put back — a contributor is the uploader of their contribution, and the
/// endpoint lets the uploader in. The change refreshes the catalog flag and what is cached for the game.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5289")]
public sealed class SetActiveForRagCommandHandlerTests
{
    private readonly Mock<IPdfDocumentRepository> _pdfs = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<IAiResponseCacheService> _answerCache = new();
    private readonly Mock<ISemanticResponseCache> _semanticCache = new();
    private readonly Mock<IAiToolkitSuggestionCacheRepository> _toolkitSuggestions = new();
    private readonly Mock<ICatalogKbFlagProjection> _kbFlag = new();
    private readonly Mock<IHybridCacheService> _cache = new();

    private SetActiveForRagCommandHandler Handler() =>
        new(_pdfs.Object, _unitOfWork.Object, _answerCache.Object, _semanticCache.Object, _toolkitSuggestions.Object,
            _kbFlag.Object, _cache.Object, NullLogger<SetActiveForRagCommandHandler>.Instance);

    private PdfDocument Known(PdfDocument pdf)
    {
        _pdfs.Setup(r => r.GetByIdAsync(pdf.Id, It.IsAny<CancellationToken>())).ReturnsAsync(pdf);
        return pdf;
    }

    private PdfDocument PublicCatalogPdf()
    {
        var pdf = new PdfDocumentBuilder().WithGameId(Guid.NewGuid()).Build();
        pdf.MakePublic();
        return Known(pdf);
    }

    private PdfDocument ApprovedContribution() =>
        Known(PdfDocument.CreateCopy(new PdfDocumentBuilder().Build(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "pdfs/copy/rules.pdf"));

    private PdfDocument MyOwnUpload() => Known(new PdfDocumentBuilder().WithGameId(Guid.NewGuid()).Build());

    [Theory]
    [InlineData("user")]
    [InlineData("creator")]
    public async Task AUser_MayNotTakeAPublicCatalogPdfOut(string role)
    {
        var pdf = PublicCatalogPdf();

        var act = () => Handler().Handle(new SetActiveForRagCommand(pdf.Id, false, role), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        pdf.IsActiveForRag.Should().BeTrue();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _kbFlag.VerifyNoOtherCalls();
        _answerCache.VerifyNoOtherCalls();
        _cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheContributor_MayNotTakeTheirApprovedContributionOut()
    {
        var copy = ApprovedContribution();

        var act = () => Handler().Handle(new SetActiveForRagCommand(copy.Id, false, "user"), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        copy.IsActiveForRag.Should().BeTrue();
    }

    [Theory]
    [InlineData("editor")]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task TheStaff_MayTakeAPublicCatalogPdfOut_AndTheGameIsRefreshed(string role)
    {
        var pdf = PublicCatalogPdf();
        var gameId = pdf.SharedGameId!.Value;

        var result = await Handler().Handle(new SetActiveForRagCommand(pdf.Id, false, role), CancellationToken.None);

        result.Success.Should().BeTrue();
        pdf.IsActiveForRag.Should().BeFalse();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _kbFlag.Verify(k => k.RecomputeAsync(gameId, It.IsAny<CancellationToken>()), Times.Once);
        _answerCache.Verify(c => c.InvalidateGameAsync(gameId.ToString(), It.IsAny<CancellationToken>()), Times.Once);
        _semanticCache.Verify(c => c.InvalidateGameAsync(gameId, It.IsAny<CancellationToken>()), Times.Once);
        _toolkitSuggestions.Verify(c => c.DeleteByGameIdAsync(gameId, It.IsAny<CancellationToken>()), Times.Once);
        // #5288: the Discover feed lists the searchable indexes (KbIndex), from one cache shared by everyone: a PDF taken
        // out of the search leaves it now, not when the entry expires.
        _cache.Verify(c => c.RemoveByTagAsync("recentDocs", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TheOwner_MayTakeTheirOwnUploadOut()
    {
        var pdf = MyOwnUpload();

        var result = await Handler().Handle(new SetActiveForRagCommand(pdf.Id, false, "user"), CancellationToken.None);

        result.Success.Should().BeTrue();
        pdf.IsActiveForRag.Should().BeFalse();
    }

    [Fact]
    public async Task TheContributor_MayNotPutBackWhatTheStaffTookOut()
    {
        // Review of #5289: the guard held one way only, and a contributor undid a takedown.
        var copy = ApprovedContribution();
        copy.SetActiveForRag(false);

        var act = () => Handler().Handle(new SetActiveForRagCommand(copy.Id, true, "user"), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
        copy.IsActiveForRag.Should().BeFalse();
    }

    [Fact]
    public async Task TheContributor_MayNotChangeAContributionTheStaffMadePrivate()
    {
        // Not public any more, still the catalog's: the contributor id alone keeps it the staff's.
        var copy = ApprovedContribution();
        copy.MakePrivate();

        var act = () => Handler().Handle(new SetActiveForRagCommand(copy.Id, false, "user"), CancellationToken.None);

        await act.Should().ThrowAsync<AccessDeniedException>();
    }

    [Fact]
    public async Task TheOwner_MayPutTheirOwnUploadBack()
    {
        var pdf = MyOwnUpload();
        pdf.SetActiveForRag(false);

        var result = await Handler().Handle(new SetActiveForRagCommand(pdf.Id, true, "user"), CancellationToken.None);

        result.Success.Should().BeTrue();
        pdf.IsActiveForRag.Should().BeTrue();
    }

    [Fact]
    public async Task APdfWithBothGameIds_RefreshesTheAnswersOfBoth()
    {
        // Review of #5289: a #5290-style row names the catalog game and a private one. Its vectors are under the private
        // game, and the catalog game's answers may have read it: both caches go.
        var catalogGame = Guid.NewGuid();
        var privateGame = Guid.NewGuid();
        var pdf = Known(PdfDocument.Reconstitute(
            Guid.NewGuid(), catalogGame, new Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects.FileName("rules.pdf"),
            "pdfs/rules.pdf", new Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects.FileSize(1024), Guid.NewGuid(),
            DateTime.UtcNow, processedAt: null, pageCount: null, processingError: null,
            Api.BoundedContexts.DocumentProcessing.Domain.ValueObjects.LanguageCode.English,
            sharedGameId: catalogGame, privateGameId: privateGame));

        await Handler().Handle(new SetActiveForRagCommand(pdf.Id, false, "user"), CancellationToken.None);

        _answerCache.Verify(c => c.InvalidateGameAsync(catalogGame.ToString(), It.IsAny<CancellationToken>()), Times.Once);
        _answerCache.Verify(c => c.InvalidateGameAsync(privateGame.ToString(), It.IsAny<CancellationToken>()), Times.Once);
        _semanticCache.Verify(c => c.InvalidateGameAsync(privateGame, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AChangeToTheSameValue_WritesAndRefreshesNothing()
    {
        var pdf = PublicCatalogPdf();

        var result = await Handler().Handle(new SetActiveForRagCommand(pdf.Id, true, "admin"), CancellationToken.None);

        result.Success.Should().BeTrue();
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _kbFlag.VerifyNoOtherCalls();
        _answerCache.VerifyNoOtherCalls();
        _cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task TheKbFlagRecompute_RunsAfterTheSave_WithATokenTheRequestCannotCancel()
    {
        var pdf = PublicCatalogPdf();
        var saved = false;
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => saved = true)
            .ReturnsAsync(1);
        var savedBeforeTheRecompute = false;
        var recomputeToken = new CancellationToken(canceled: true);
        _kbFlag.Setup(k => k.RecomputeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>((_, ct) =>
            {
                savedBeforeTheRecompute = saved;
                recomputeToken = ct;
            })
            .ReturnsAsync((bool?)null);
        using var request = new CancellationTokenSource();

        await Handler().Handle(new SetActiveForRagCommand(pdf.Id, false, "admin"), request.Token);

        savedBeforeTheRecompute.Should().BeTrue();
        recomputeToken.CanBeCanceled.Should().BeFalse();
    }

    [Fact]
    public async Task ARefreshThatFails_DoesNotFailTheChange()
    {
        var pdf = PublicCatalogPdf();
        _kbFlag.Setup(k => k.RecomputeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db timeout"));
        _answerCache.Setup(c => c.InvalidateGameAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("redis down"));
        _cache.Setup(c => c.RemoveByTagAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("redis down"));

        var result = await Handler().Handle(new SetActiveForRagCommand(pdf.Id, false, "admin"), CancellationToken.None);

        result.Success.Should().BeTrue("the change is saved; the refresh is best effort");
        _semanticCache.Verify(c => c.InvalidateGameAsync(pdf.SharedGameId!.Value, It.IsAny<CancellationToken>()), Times.Once);
    }
}
