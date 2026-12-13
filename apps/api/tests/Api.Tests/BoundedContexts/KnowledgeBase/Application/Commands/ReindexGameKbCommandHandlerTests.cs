using Api.BoundedContexts.KnowledgeBase.Application.Channels;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// #5332: <see cref="ReindexGameKbCommandHandler"/> rebuilds a game's KB only for who may: the owner of a private game,
/// the staff (editor or above) of a catalog game. B6 (#3309) guarded it with the READ gate of the RAG, which lets in
/// everyone on a game with public RAG. A refused caller gets a plain 403 and nothing is queued; one reindex of a game at
/// a time.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5332")]
public sealed class ReindexGameKbCommandHandlerTests : IDisposable
{
    private readonly MeepleAiDbContext _db = new(
        new DbContextOptionsBuilder<MeepleAiDbContext>().UseInMemoryDatabase($"ReindexGameKb_{Guid.NewGuid()}").Options,
        Mock.Of<IMediator>(),
        Mock.Of<IDomainEventCollector>());
    private readonly Mock<IKbReindexJobRepository> _jobs = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly KbReindexChannel _channel = new();
    private readonly Guid _userId = Guid.NewGuid();

    public void Dispose() => _db.Dispose();

    private ReindexGameKbCommandHandler Sut() =>
        new(_db, _jobs.Object, _channel, _unitOfWork.Object, Mock.Of<ILogger<ReindexGameKbCommandHandler>>());

    [Theory]
    [InlineData("User")]
    [InlineData("Creator")]
    [InlineData(null)]
    public async Task ACatalogGameWithPublicRag_IsNotEveryonesToRebuild(string? role)
    {
        var gameId = SeedCatalogGame(publicPdfs: 1);

        var refused = () => Sut().Handle(new ReindexGameKbCommand(gameId, _userId, role), TestContext.Current.CancellationToken);

        await refused.Should().ThrowAsync<AccessDeniedException>();
        ShouldHaveQueuedNothing();
    }

    [Fact]
    public async Task AnEditor_RebuildsACatalogGame_ItsPublicPdfsOnly()
    {
        var gameId = SeedCatalogGame(publicPdfs: 2, privateUploads: 1);

        var result = await Sut().Handle(new ReindexGameKbCommand(gameId, _userId, "Editor"), TestContext.Current.CancellationToken);

        result.Status.Should().Be("queued");
        result.PdfCount.Should().Be(2, "another user's private upload is theirs, not the staff's to rebuild");
        _jobs.Verify(r => r.AddAsync(It.Is<KbReindexJob>(j => j.TotalPdfs == 2), It.IsAny<CancellationToken>()), Times.Once);
        _channel.Reader.TryRead(out _).Should().BeTrue();
    }

    [Fact]
    public async Task AGameBeingReindexed_IsAConflict_WhoeverQueuedIt()
    {
        var gameId = SeedCatalogGame(publicPdfs: 1);
        _jobs.Setup(r => r.GetActiveByGameAsync(gameId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(KbReindexJob.Create(gameId, Guid.NewGuid(), totalPdfs: 1));

        var again = () => Sut().Handle(new ReindexGameKbCommand(gameId, _userId, "Admin"), TestContext.Current.CancellationToken);

        await again.Should().ThrowAsync<ConflictException>();
        ShouldHaveQueuedNothing();
    }

    [Fact]
    public async Task ThePrivateGameOwner_RebuildsTheirGame()
    {
        var gameId = SeedPrivateGame(ownerId: _userId);

        var result = await Sut().Handle(new ReindexGameKbCommand(gameId, _userId, "User"), TestContext.Current.CancellationToken);

        result.Status.Should().Be("queued");
        result.PdfCount.Should().Be(1);
    }

    [Fact]
    public async Task AnAdmin_DoesNotRebuildSomeoneElsesPrivateGame()
    {
        var gameId = SeedPrivateGame(ownerId: Guid.NewGuid());

        var refused = () => Sut().Handle(new ReindexGameKbCommand(gameId, _userId, "Admin"), TestContext.Current.CancellationToken);

        await refused.Should().ThrowAsync<AccessDeniedException>();
        ShouldHaveQueuedNothing();
    }

    [Fact]
    public async Task AnUnknownGame_IsRefused_EvenToStaff()
    {
        var refused = () => Sut().Handle(
            new ReindexGameKbCommand(Guid.NewGuid(), _userId, "SuperAdmin"), TestContext.Current.CancellationToken);

        await refused.Should().ThrowAsync<AccessDeniedException>();
        ShouldHaveQueuedNothing();
    }

    [Fact]
    public async Task AClientGoneOnceTheJobIsSaved_StillHandsItToTheWorker()
    {
        // The request's token fires right after the row is committed (a closed tab, a proxy timeout). Written to the queue
        // with that token, the job stayed queued with no one to run it, and held the game's one active reindex until a
        // restart (review of #5332).
        var gameId = SeedCatalogGame(publicPdfs: 1);
        using var request = new CancellationTokenSource();
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => request.Cancel())
            .ReturnsAsync(1);

        var result = await Sut().Handle(new ReindexGameKbCommand(gameId, _userId, "Editor"), request.Token);

        result.Status.Should().Be("queued");
        _channel.Reader.TryRead(out var queued).Should().BeTrue("the saved job must reach the worker");
        queued!.JobId.Should().Be(result.JobId);
    }

    private void ShouldHaveQueuedNothing()
    {
        _jobs.Verify(r => r.AddAsync(It.IsAny<KbReindexJob>(), It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _channel.Reader.TryRead(out _).Should().BeFalse("nothing may be queued for a refused or duplicate reindex");
    }

    private Guid SeedCatalogGame(int publicPdfs, int privateUploads = 0)
    {
        var gameId = Guid.NewGuid();
        _db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId, Title = "Catalog game", Description = string.Empty, ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty, IsRagPublic = true, CreatedBy = Guid.NewGuid(), CreatedAt = DateTime.UtcNow,
        });
        for (var i = 0; i < publicPdfs; i++)
            AddPdf(sharedGameId: gameId, privateGameId: null, isPublic: true);
        for (var i = 0; i < privateUploads; i++)
            AddPdf(sharedGameId: gameId, privateGameId: null, isPublic: false);
        _db.SaveChanges();
        return gameId;
    }

    private Guid SeedPrivateGame(Guid ownerId)
    {
        var gameId = Guid.NewGuid();
        _db.PrivateGames.Add(new PrivateGameEntity { Id = gameId, OwnerId = ownerId, Title = "Private game" });
        AddPdf(sharedGameId: null, privateGameId: gameId, isPublic: false);
        _db.SaveChanges();
        return gameId;
    }

    private void AddPdf(Guid? sharedGameId, Guid? privateGameId, bool isPublic) =>
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = Guid.NewGuid(), FileName = "rules.pdf", FilePath = "rules.pdf", ContentType = "application/pdf",
            UploadedByUserId = Guid.NewGuid(), SharedGameId = sharedGameId, PrivateGameId = privateGameId,
            IsPublic = isPublic, ExtractedText = "Rules.", ProcessingState = "Ready",
        });
}
