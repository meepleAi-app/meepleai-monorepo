using Api.BoundedContexts.KnowledgeBase.Application.Queries.GetGameDocuments;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// #5281: the documents of a game feed the chat's document filter. They listed the file name of every PDF of the
/// game, other users' private ones included; now only those the requester may read — the public ones and their own,
/// with no admin override (ADR-101 §8).
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5281")]
public sealed class GetGameDocumentsHandlerTests : IDisposable
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid SomeoneElse = Guid.NewGuid();

    private readonly Guid _gameId = Guid.NewGuid();
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ARequester_GetsThePublicPdfsAndTheirOwn_NotSomebodyElsesPrivateOne()
    {
        var staffs = await SeedIndexedPdfAsync("staff.pdf", isPublic: true, uploadedBy: SomeoneElse);
        var mine = await SeedIndexedPdfAsync("mine.pdf", isPublic: false, uploadedBy: Me);
        await SeedIndexedPdfAsync("theirs.pdf", isPublic: false, uploadedBy: SomeoneElse);

        var documents = await HandleAsync(Me);

        documents.Select(d => d.Title).Should().BeEquivalentTo(["staff.pdf", "mine.pdf"]);
        documents.Select(d => d.Id).Should().BeEquivalentTo([staffs, mine]);
    }

    [Fact]
    public async Task APrivatePdf_IsListedForItsUploader_AndForNobodyElse()
    {
        var theirs = await SeedIndexedPdfAsync("theirs.pdf", isPublic: false, uploadedBy: SomeoneElse);

        (await HandleAsync(SomeoneElse)).Select(d => d.Id).Should().Equal(theirs);
        (await HandleAsync(Me)).Should().BeEmpty("another user's private PDF is not mine to name in a filter");
    }

    private Task<IReadOnlyList<GameDocumentDto>> HandleAsync(Guid userId) =>
        new GetGameDocumentsHandler(_db, NullLogger<GetGameDocumentsHandler>.Instance)
            .Handle(new GetGameDocumentsQuery(_gameId, userId), TestContext.Current.CancellationToken);

    /// <summary>A PDF of the game with its completed index; returns the index id, which the list reports as <c>Id</c>.</summary>
    private async Task<Guid> SeedIndexedPdfAsync(string fileName, bool isPublic, Guid uploadedBy)
    {
        var pdfId = Guid.NewGuid();
        var vectorDocumentId = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            SharedGameId = _gameId,
            FileName = fileName,
            FilePath = $"/uploads/{pdfId:N}_{fileName}",
            UploadedByUserId = uploadedBy,
            IsPublic = isPublic,
            ProcessingState = "Ready",
            PageCount = 12,
        });
        _db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = vectorDocumentId,
            GameId = _gameId,
            SharedGameId = _gameId,
            PdfDocumentId = pdfId,
            IndexingStatus = "completed",
            ChunkCount = 12,
            IndexedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return vectorDocumentId;
    }
}
