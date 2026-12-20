using Api.BoundedContexts.DocumentProcessing.Domain.Enums;
using Api.BoundedContexts.DocumentProcessing.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #5288, #5398: the three paths that refuse a question while a PDF is processed (<c>AnswerPipeline</c>,
/// <c>AskQuestionQueryHandler</c>, <c>StreamDebugQaQueryHandler</c>) read the readiness through
/// <see cref="GameDocuments.ReadinessOfGameAsync"/>: one read of the repository that brings, for each PDF, the columns of
/// the rule and whether it already has a searchable index (<see cref="IPdfDocumentRepository.GetReadinessRowsAsync"/>,
/// whose SQL <c>PdfDocumentRepositoryProjectionTests</c> proves).
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5288")]
public sealed class GameDocumentsReadinessTests
{
    private static readonly Guid AskerId = Guid.NewGuid();
    private static readonly PdfViewer Asker = PdfViewer.User(AskerId);
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly Mock<IPdfDocumentRepository> _pdfs = new();

    private static PdfReadinessRow PublicPending(bool hasSearchableIndex) =>
        new(Guid.NewGuid(), IsPublic: true, Guid.NewGuid(), PdfProcessingState.Pending, IsActiveForRag: true, hasSearchableIndex);

    private void TheRowsAre(params PdfReadinessRow[] rows) =>
        _pdfs.Setup(r => r.GetReadinessRowsAsync(It.IsAny<Guid>(), It.IsAny<IReadOnlyCollection<Guid>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(rows);

    [Fact]
    public async Task APdfWithASearchableIndex_DoesNotBlock()
    {
        TheRowsAre(PublicPending(hasSearchableIndex: true));

        var readiness = await _pdfs.Object.ReadinessOfGameAsync(_gameId, null, Asker, CancellationToken.None);

        readiness.CanAnswer.Should().BeTrue("a queued reindex keeps the index the answers read");
        _pdfs.Verify(r => r.GetReadinessRowsAsync(_gameId, null, It.IsAny<CancellationToken>()), Times.Once);
        _pdfs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task APdfWithNoIndex_StillBlocks()
    {
        TheRowsAre(PublicPending(hasSearchableIndex: false));

        var readiness = await _pdfs.Object.ReadinessOfGameAsync(_gameId, null, Asker, CancellationToken.None);

        readiness.ErrorCode.Should().Be(DocumentReadiness.ProcessingErrorCode);
    }

    [Fact]
    public async Task AnotherUsersPrivatePdf_DoesNotBlock_ButTheAskersOwnDoes()
    {
        // #5281: the rule counts the PDFs the asker may read; the read brings them all and leaves that to the rule.
        var strangers = new PdfReadinessRow(
            Guid.NewGuid(), IsPublic: false, Guid.NewGuid(), PdfProcessingState.Extracting, IsActiveForRag: true, HasSearchableIndex: false);
        TheRowsAre(strangers);

        (await _pdfs.Object.ReadinessOfGameAsync(_gameId, null, Asker, CancellationToken.None))
            .CanAnswer.Should().BeTrue("another user's PDF that is not public never answers the asker");

        TheRowsAre(strangers with { UploadedByUserId = AskerId });

        (await _pdfs.Object.ReadinessOfGameAsync(_gameId, null, Asker, CancellationToken.None))
            .ErrorCode.Should().Be(DocumentReadiness.ProcessingErrorCode, "the asker's own PDF answers them, so it waits");
    }

    [Fact]
    public async Task ThePdfsTheQuestionNames_AreTheOnesRead()
    {
        var named = new[] { Guid.NewGuid(), Guid.NewGuid() };
        TheRowsAre();

        await _pdfs.Object.ReadinessOfGameAsync(_gameId, named, Asker, CancellationToken.None);

        _pdfs.Verify(r => r.GetReadinessRowsAsync(_gameId, named, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NoPdf_DoesNotBlock()
    {
        TheRowsAre();

        var readiness = await _pdfs.Object.ReadinessOfGameAsync(_gameId, null, Asker, CancellationToken.None);

        readiness.CanAnswer.Should().BeTrue("a game without PDFs is not blocked here: the retrieval says it has nothing");
        readiness.Total.Should().Be(0);
    }
}
