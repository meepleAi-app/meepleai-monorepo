using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands;
using Api.Infrastructure.Entities;
using Api.Middleware.Exceptions;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.Commands;

/// <summary>
/// #4413, the path the integration tests cannot reach without R2: a ready PDF of the game sends the
/// chosen page to the renderer, under a key of its own.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "4413")]
public sealed class SetPdfCoverFromPageCommandHandlerTests
{
    [Fact]
    public async Task AReadyPdfOfTheGame_IsRenderedAtTheChosenPage()
    {
        var gameId = Guid.NewGuid();
        var pdfId = Guid.NewGuid();
        using var db = TestDbContextFactory.CreateInMemoryDbContext();
        db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = gameId,
            IsPublic = true,
            FileName = "rules.pdf",
            FilePath = "/uploads/x_rules.pdf",
            UploadedByUserId = Guid.NewGuid(),
            ProcessingState = "Ready",
            PageCount = 12,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        MaterializePdfCoverCommand? sent = null;
        var mediator = new Mock<IMediator>();
        mediator
            .Setup(m => m.Send(It.IsAny<MaterializePdfCoverCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<string>, CancellationToken>((c, _) => sent = (MaterializePdfCoverCommand)c)
            .ReturnsAsync((IRequest<string> c, CancellationToken _) => ((MaterializePdfCoverCommand)c).DbKey);
        var handler = new SetPdfCoverFromPageCommandHandler(
            db, mediator.Object, NullLogger<SetPdfCoverFromPageCommandHandler>.Instance);

        var first = await handler.Handle(
            new SetPdfCoverFromPageCommand(gameId, pdfId, 3, Guid.NewGuid()), TestContext.Current.CancellationToken);
        var second = await handler.Handle(
            new SetPdfCoverFromPageCommand(gameId, pdfId, 5, Guid.NewGuid()), TestContext.Current.CancellationToken);

        sent.Should().NotBeNull();
        sent!.PdfDocumentId.Should().Be(pdfId);
        sent.PageNumber.Should().Be(5);
        first.Should().StartWith($"covers/{gameId:D}/pdf-cover-");
        second.Should().NotBe(first, "a later choice must not overwrite the image an earlier one points to");
    }

    [Theory]
    [InlineData(false, "make the PDF public first")]
    [InlineData(true, "private game")]
    public async Task APdfThatIsNotAPublicPdfOfTheGame_IsRefused_AndNothingIsRendered(bool onAPrivateGame, string why)
    {
        // #5281: the catalog cover is shown to everyone, and the render runs with no requester: an editor published a
        // page of a user's own upload on the game. Only a public PDF of the game becomes its cover.
        var gameId = Guid.NewGuid();
        var pdfId = Guid.NewGuid();
        using var db = TestDbContextFactory.CreateInMemoryDbContext();
        db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = gameId,
            PrivateGameId = onAPrivateGame ? Guid.NewGuid() : null,
            IsPublic = onAPrivateGame,
            FileName = "rules.pdf",
            FilePath = "/uploads/x_rules.pdf",
            UploadedByUserId = Guid.NewGuid(),
            ProcessingState = "Ready",
            PageCount = 12,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var mediator = new Mock<IMediator>(MockBehavior.Strict);
        var handler = new SetPdfCoverFromPageCommandHandler(
            db, mediator.Object, NullLogger<SetPdfCoverFromPageCommandHandler>.Instance);

        var act = () => handler.Handle(
            new SetPdfCoverFromPageCommand(gameId, pdfId, 3, Guid.NewGuid()), TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<ConflictException>()).Which.Message.Should().Contain(why);
        mediator.Verify(m => m.Send(It.IsAny<MaterializePdfCoverCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
