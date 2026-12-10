using Api.BoundedContexts.DocumentProcessing.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.BoundedContexts.DocumentProcessing.TestHelpers;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #4408: a failed PDF is finished, not "still being processed". It used to block every question on
/// its game, with a message that promised a processing that would never come.
/// #5281: only the PDFs the asker may read are counted — the public ones and their own.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "4408")]
public sealed class DocumentReadinessTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid SomeoneElse = Guid.NewGuid();
    private static readonly PdfViewer Asker = PdfViewer.User(Me);

    // Public PDFs, uploaded by somebody else: every asker reads them, so these cases are about the processing state.
    private static PdfDocument Ready() => Public(new PdfDocumentBuilder().ThatIsCompleted());
    private static PdfDocument Failed() => Public(new PdfDocumentBuilder().ThatIsFailed());
    private static PdfDocument InProgress() => Public(new PdfDocumentBuilder().ThatIsProcessing());
    private static PdfDocument Pending() => Public(new PdfDocumentBuilder());

    private static PdfDocument Public(PdfDocumentBuilder builder)
    {
        var document = builder.Build();
        document.MakePublic();
        return document;
    }

    /// <summary>A private PDF of <paramref name="uploader"/>: born private, as a user's upload on a catalog game.</summary>
    private static PdfDocument PrivateOf(Guid uploader, PdfDocumentBuilder builder) =>
        builder.WithUploadedBy(uploader).Build();

    // #5288: a PDF with a searchable index is answered from it, whatever its state. A queued reindex puts it back to
    // Pending with its completed index still there, and blocked every question until the job finished.
    [Fact]
    public void APdfWithASearchableIndex_BackInTheQueue_DoesNotBlock()
    {
        var reindexed = Pending();

        DocumentReadiness.Of([Ready(), reindexed], Asker, new HashSet<Guid> { reindexed.Id }).ErrorCode.Should().BeNull();
        DocumentReadiness.Of([Ready(), reindexed], Asker).ErrorCode
            .Should().Be(DocumentReadiness.ProcessingErrorCode, "without the index it is still to be processed");
    }

    [Fact]
    public void AFailedPdfWithASearchableIndex_DoesNotMakeTheGameLookFailed()
    {
        // A failed reindex leaves the old index: the answers read it.
        var failedReindex = Failed();

        DocumentReadiness.Of([failedReindex], Asker, new HashSet<Guid> { failedReindex.Id }).ErrorCode.Should().BeNull();
        DocumentReadiness.Of([failedReindex], Asker).ErrorCode.Should().Be(DocumentReadiness.FailedErrorCode);
    }

    // #5289: a PDF taken out of the search is not part of anyone's answer, so it neither blocks nor flags it.
    [Fact]
    public void APdfTakenOutOfTheSearch_StillInProgress_DoesNotBlock()
    {
        var takenOut = InProgress();
        takenOut.SetActiveForRag(false);

        var readiness = DocumentReadiness.Of([Ready(), takenOut], Asker);

        readiness.ErrorCode.Should().BeNull();
        readiness.Total.Should().Be(1);
    }

    [Fact]
    public void AReadyPdfTakenOutOfTheSearch_DoesNotAnswer_SoTheFailedOneLeftIsAllThereIs()
    {
        var takenOut = Ready();
        takenOut.SetActiveForRag(false);

        DocumentReadiness.Of([Failed(), takenOut], Asker).ErrorCode.Should().Be(DocumentReadiness.FailedErrorCode);
    }

    [Fact]
    public void AReadyPdf_AndAFailedOne_CanBeAnswered()
    {
        var readiness = DocumentReadiness.Of([Ready(), Failed()], Asker);

        readiness.CanAnswer.Should().BeTrue();
        readiness.ErrorCode.Should().BeNull();
    }

    [Fact]
    public void APdfInProgress_StopsTheQuestion_AndOnlyItIsCounted()
    {
        var readiness = DocumentReadiness.Of([Ready(), Failed(), InProgress()], Asker);

        readiness.ErrorCode.Should().Be(DocumentReadiness.ProcessingErrorCode);
        readiness.ErrorMessage.Should().StartWith("1 of 3 documents are still being processed");
    }

    [Fact]
    public void APendingPdf_IsStillToBeProcessed()
    {
        DocumentReadiness.Of([Ready(), Pending()], Asker).ErrorCode.Should().Be(DocumentReadiness.ProcessingErrorCode);
    }

    [Fact]
    public void OnlyFailedPdfs_SayTheyFailed()
    {
        var readiness = DocumentReadiness.Of([Failed(), Failed()], Asker);

        readiness.ErrorCode.Should().Be(DocumentReadiness.FailedErrorCode);
        readiness.ErrorMessage.Should().NotContain("still being processed");
    }

    [Fact]
    public void FailedPdfs_AndOneInProgress_AreStillWaitingForIt()
    {
        // The one in progress may still give the game content to answer from.
        DocumentReadiness.Of([Failed(), InProgress()], Asker).ErrorCode.Should().Be(DocumentReadiness.ProcessingErrorCode);
    }

    [Fact]
    public void AGameWithoutPdfs_IsNotBlockedHere()
    {
        DocumentReadiness.Of([], Asker).CanAnswer.Should().BeTrue();
        DocumentReadiness.Of(null, Asker).CanAnswer.Should().BeTrue();
    }

    [Fact]
    [Trait("Issue", "5281")]
    public void SomeoneElsesPrivatePdfInProgress_IsIgnored()
    {
        // The retrieval never reads it for me: it must not block my question on a catalog game.
        var readiness = DocumentReadiness.Of(
            [Ready(), PrivateOf(SomeoneElse, new PdfDocumentBuilder().ThatIsProcessing())], Asker);

        readiness.CanAnswer.Should().BeTrue();
        readiness.Should().Be(new DocumentReadiness(Total: 1, InProgress: 0, Failed: 0));
    }

    [Fact]
    [Trait("Issue", "5281")]
    public void SomeoneElsesPrivateFailedPdf_DoesNotSayTheGameFailed()
    {
        // Counted, it alone made "the processing of the documents of this game failed" the answer of every asker.
        var readiness = DocumentReadiness.Of(
            [PrivateOf(SomeoneElse, new PdfDocumentBuilder().ThatIsFailed())], Asker);

        readiness.Should().Be(new DocumentReadiness(Total: 0, InProgress: 0, Failed: 0));
        readiness.CanAnswer.Should().BeTrue();
    }

    [Fact]
    [Trait("Issue", "5281")]
    public void MyOwnPrivatePdfInProgress_Counts()
    {
        // The retrieval reads my own PDF for me, so answering now would use part of it.
        var readiness = DocumentReadiness.Of(
            [Ready(), PrivateOf(Me, new PdfDocumentBuilder().ThatIsProcessing())], Asker);

        readiness.ErrorCode.Should().Be(DocumentReadiness.ProcessingErrorCode);
        readiness.ErrorMessage.Should().StartWith("1 of 2 documents are still being processed");
    }

    [Fact]
    [Trait("Issue", "5281")]
    public void APublicPdfInProgress_CountsForEveryAsker()
    {
        var publicInProgress = Public(new PdfDocumentBuilder().WithUploadedBy(SomeoneElse).ThatIsProcessing());

        DocumentReadiness.Of([Ready(), publicInProgress], Asker).ErrorCode
            .Should().Be(DocumentReadiness.ProcessingErrorCode);
        DocumentReadiness.Of([Ready(), publicInProgress], PdfViewer.PublicOnly).ErrorCode
            .Should().Be(DocumentReadiness.ProcessingErrorCode);
    }

    [Fact]
    [Trait("Issue", "5281")]
    public void NobodyAsking_IgnoresEveryPrivatePdf()
    {
        var readiness = DocumentReadiness.Of(
            [
                Ready(),
                PrivateOf(Me, new PdfDocumentBuilder().ThatIsProcessing()),
                PrivateOf(SomeoneElse, new PdfDocumentBuilder().ThatIsFailed()),
            ],
            PdfViewer.PublicOnly);

        readiness.Should().Be(new DocumentReadiness(Total: 1, InProgress: 0, Failed: 0));
        readiness.CanAnswer.Should().BeTrue();
    }

    [Fact]
    [Trait("Issue", "5281")]
    public void AMissingViewer_IsRefused()
    {
        var act = () => DocumentReadiness.Of([Ready()], null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
