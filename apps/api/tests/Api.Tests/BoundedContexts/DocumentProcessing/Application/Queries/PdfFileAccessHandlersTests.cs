using Api.BoundedContexts.DocumentProcessing.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Middleware.Exceptions;
using Api.Services.Pdf;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Queries;

/// <summary>
/// #5281, decision of 2026-12-09 (ADR-101 §10): downloading a PDF, or reading its text, is a permission of its own. A
/// public PDF is any user's, whatever its game; one that is not public is its uploader's, an admin's, and — on a catalog
/// game — of whoever declared to own that game; a private game's PDF that is not public is its uploader's and an
/// admin's. The four endpoints that
/// hand out the file or its text treated every PDF with a catalog game as anyone's, <c>IsPublic</c> ignored. Every row
/// of the rule goes through each of them, with the ownership read from the library as in production.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5281")]
public sealed class PdfFileAccessHandlersTests : IDisposable
{
    private static readonly Guid CatalogGame = Guid.NewGuid();
    private static readonly Guid PrivateGame = Guid.NewGuid();

    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Guid _uploader = Guid.NewGuid();
    private readonly Guid _declaredOwner = Guid.NewGuid();

    public PdfFileAccessHandlersTests()
    {
        _db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = _declaredOwner,
            SharedGameId = CatalogGame,
            OwnershipDeclaredAt = DateTime.UtcNow,
        });
        _db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    /// <summary>The endpoint that hands out the file or its text.</summary>
    public enum FileEndpoint
    {
        Download,
        Text,
        PageText,
        ImageRegions,
    }

    /// <summary>What the PDF is.</summary>
    public enum Kind
    {
        PublicOnACatalogGame,
        NotPublicOnACatalogGame,
        /// <summary>On a private game that stands for the catalog game: the private game wins (#5290).</summary>
        OnAPrivateGame,
        PublicOnAPrivateGame,
    }

    /// <summary>Who asks.</summary>
    public enum Requester
    {
        TheUploader,
        AnAdmin,
        ADeclaredOwnerOfTheCatalogGame,
        SomeoneElse,
    }

    private static readonly (Kind Kind, Requester Requester, bool MayRead)[] Rule =
    [
        (Kind.PublicOnACatalogGame, Requester.TheUploader, true),
        (Kind.PublicOnACatalogGame, Requester.AnAdmin, true),
        (Kind.PublicOnACatalogGame, Requester.ADeclaredOwnerOfTheCatalogGame, true),
        (Kind.PublicOnACatalogGame, Requester.SomeoneElse, true),
        (Kind.NotPublicOnACatalogGame, Requester.TheUploader, true),
        (Kind.NotPublicOnACatalogGame, Requester.AnAdmin, true),
        (Kind.NotPublicOnACatalogGame, Requester.ADeclaredOwnerOfTheCatalogGame, true),
        (Kind.NotPublicOnACatalogGame, Requester.SomeoneElse, false),
        (Kind.OnAPrivateGame, Requester.TheUploader, true),
        (Kind.OnAPrivateGame, Requester.AnAdmin, true),
        (Kind.OnAPrivateGame, Requester.ADeclaredOwnerOfTheCatalogGame, false),
        (Kind.OnAPrivateGame, Requester.SomeoneElse, false),
        (Kind.PublicOnAPrivateGame, Requester.TheUploader, true),
        (Kind.PublicOnAPrivateGame, Requester.AnAdmin, true),
        // A public PDF is public as a file too: the KB views show its chunks to everyone.
        (Kind.PublicOnAPrivateGame, Requester.ADeclaredOwnerOfTheCatalogGame, true),
        (Kind.PublicOnAPrivateGame, Requester.SomeoneElse, true),
    ];

    public static TheoryData<FileEndpoint, Kind, Requester, bool> EveryEndpointOnEveryRow()
    {
        var data = new TheoryData<FileEndpoint, Kind, Requester, bool>();
        foreach (var endpoint in Enum.GetValues<FileEndpoint>())
        {
            foreach (var (kind, requester, mayRead) in Rule)
            {
                data.Add(endpoint, kind, requester, mayRead);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(EveryEndpointOnEveryRow))]
    public async Task TheFileOrItsText_GoesToWhomTheRuleSays(FileEndpoint endpoint, Kind kind, Requester requester, bool mayRead)
    {
        var pdfId = await SeedAsync(kind);
        var requesterId = requester switch
        {
            Requester.TheUploader => _uploader,
            Requester.ADeclaredOwnerOfTheCatalogGame => _declaredOwner,
            _ => Guid.NewGuid(),
        };

        var served = await ServesAsync(endpoint, pdfId, requesterId, isAdmin: requester == Requester.AnAdmin);

        served.Should().Be(mayRead);
    }

    [Fact]
    public async Task ALibraryEntryWithoutADeclaration_DoesNotOpenTheFile()
    {
        var pdfId = await SeedAsync(Kind.NotPublicOnACatalogGame);
        var inTheLibrary = Guid.NewGuid();
        _db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = inTheLibrary,
            SharedGameId = CatalogGame,
            OwnershipDeclaredAt = null,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        (await ServesAsync(FileEndpoint.Download, pdfId, inTheLibrary, isAdmin: false)).Should().BeFalse();
    }

    [Fact]
    public async Task DeclaringToOwnAnotherGame_DoesNotOpenTheFile()
    {
        var pdfId = await SeedAsync(Kind.NotPublicOnACatalogGame);
        var ownerOfAnotherGame = Guid.NewGuid();
        _db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            Id = Guid.NewGuid(),
            UserId = ownerOfAnotherGame,
            SharedGameId = Guid.NewGuid(),
            OwnershipDeclaredAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        (await ServesAsync(FileEndpoint.Download, pdfId, ownerOfAnotherGame, isAdmin: false)).Should().BeFalse();
    }

    private async Task<Guid> SeedAsync(Kind kind)
    {
        var pdfId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            FileName = "rules.pdf",
            FilePath = $"pdfs/{CatalogGame}/0123456789abcdef0123456789abcdef_rules.pdf",
            ContentType = "application/pdf",
            ProcessingState = "Ready",
            ExtractedText = "the rules",
            UploadedByUserId = _uploader,
            IsPublic = kind is Kind.PublicOnACatalogGame or Kind.PublicOnAPrivateGame,
            SharedGameId = CatalogGame,
            PrivateGameId = kind is Kind.OnAPrivateGame or Kind.PublicOnAPrivateGame ? PrivateGame : null,
        });
        _db.TextChunks.Add(new TextChunkEntity
        {
            Id = Guid.NewGuid(),
            PdfDocumentId = pdfId,
            Content = "page one",
            ChunkIndex = 0,
            PageNumber = 1,
            CharacterCount = 8,
        });
        _db.PdfImageRegions.Add(new PdfImageRegionEntity
        {
            PdfDocumentId = pdfId,
            PageNumber = 1,
            X = 0,
            Y = 0,
            Width = 0.5,
            Height = 0.5,
            ElementType = "Image",
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return pdfId;
    }

    /// <summary>Whether the endpoint hands the file, or its text, to the requester; each refuses in its own way.</summary>
    private async Task<bool> ServesAsync(FileEndpoint endpoint, Guid pdfId, Guid requesterId, bool isAdmin)
    {
        var ct = TestContext.Current.CancellationToken;
        switch (endpoint)
        {
            case FileEndpoint.Download:
                var blob = new Mock<IBlobStorageService>();
                blob.Setup(b => b.RetrieveAsync(It.IsAny<string>(), BlobCategory.Pdf, It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(() => new MemoryStream([1, 2, 3]));
                var download = new DownloadPdfQueryHandler(_db, blob.Object, NullLogger<DownloadPdfQueryHandler>.Instance);
                try
                {
                    var file = await download.Handle(new DownloadPdfQuery(pdfId, requesterId, isAdmin), ct);
                    file.Should().NotBeNull("the PDF and its blob exist");
                    await file!.FileStream.DisposeAsync();
                    return true;
                }
                catch (AccessDeniedException)
                {
                    return false; // → 403
                }

            case FileEndpoint.Text:
                var text = new GetPdfTextQueryHandler(_db, NullLogger<GetPdfTextQueryHandler>.Instance);
                return await text.Handle(new GetPdfTextQuery(pdfId, requesterId, isAdmin), ct) is not null; // null → 404

            case FileEndpoint.PageText:
                var page = new GetPdfPageTextQueryHandler(_db, NullLogger<GetPdfPageTextQueryHandler>.Instance);
                try
                {
                    await page.Handle(new GetPdfPageTextQuery(pdfId, 1, requesterId, isAdmin), ct);
                    return true;
                }
                catch (NotFoundException)
                {
                    return false; // → 404, the page exists
                }

            default:
                var mediator = new Mock<IMediator>();
                mediator.Setup(m => m.Send(It.IsAny<ResolvePdfCopyrightTierQuery>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(CopyrightTier.Full);
                var regions = new GetPdfImageRegionsQueryHandler(_db, mediator.Object);
                return (await regions.Handle(new GetPdfImageRegionsQuery(pdfId, requesterId, isAdmin), ct)).Count > 0; // empty overlay
        }
    }
}
