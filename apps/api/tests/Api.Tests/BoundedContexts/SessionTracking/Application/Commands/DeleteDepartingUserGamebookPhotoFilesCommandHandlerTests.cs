using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Infrastructure.Services;
using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Application.Commands;

/// <summary>
/// #5515, gruppo I: <see cref="DeleteDepartingUserGamebookPhotoFilesCommandHandler"/> legge le chiavi su storage delle
/// foto che la cascata da <c>users</c> porterà via, e chiede la cancellazione dei file per dopo il commit. La cascata vera
/// e il commit vero sono provati contro Postgres in <c>AccountDeletionGamebookIntegrationTests</c>: qui la scelta delle
/// foto e il comportamento del lavoro dopo il commit.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5515")]
public sealed class DeleteDepartingUserGamebookPhotoFilesCommandHandlerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Handle_PicksThePhotosTheCascadeTakes_AndDeletesNothingBeforeTheCommit()
    {
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        var world = await SeedWorldAsync(db);
        var afterCommit = new HeldAfterCommitWork();

        var count = await Handler(db, afterCommit).Handle(
            new DeleteDepartingUserGamebookPhotoFilesCommand(world.Departing), Ct);

        count.Should().Be(world.Going.Count);
        afterCommit.Work.Should().HaveCount(1, "the files wait for the commit");
        var storage = new RecordingStorage();
        await afterCommit.RunAsync(storage);
        storage.Deleted.Should().BeEquivalentTo(world.Going,
            "the photos of its campaigns (owned, soft-deleted, or last updated by it) and of its personal book go");
        storage.Deleted.Should().NotContain(world.Staying);
        (await db.GamebookPhotoArtifacts.IgnoreQueryFilters().CountAsync(Ct))
            .Should().Be(world.Going.Count + 1, "the rows are the cascade's to delete, not this command's");
    }

    [Fact]
    public async Task Handle_WithoutPhotos_QueuesNothing()
    {
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        var world = await SeedWorldAsync(db);
        var afterCommit = new HeldAfterCommitWork();

        var count = await Handler(db, afterCommit).Handle(
            new DeleteDepartingUserGamebookPhotoFilesCommand(Guid.NewGuid()), Ct);

        count.Should().Be(0);
        afterCommit.Work.Should().BeEmpty();
        world.Going.Should().NotBeEmpty();
    }

    [Fact]
    public async Task TheWorkAfterTheCommit_WhenTheStorageFailsOnAFile_LogsIt_AndDeletesTheOthers()
    {
        await using var db = TestDbContextFactory.CreateInMemoryDbContext();
        var world = await SeedWorldAsync(db);
        var afterCommit = new HeldAfterCommitWork();
        var logger = new Mock<ILogger<DeleteDepartingUserGamebookPhotoFilesCommandHandler>>();
        await Handler(db, afterCommit, logger.Object).Handle(
            new DeleteDepartingUserGamebookPhotoFilesCommand(world.Departing), Ct);
        var storage = new RecordingStorage(failTheFirst: true);

        var run = async () => await afterCommit.RunAsync(storage);

        await run.Should().NotThrowAsync("the account is already gone: a file left behind is not an error of the deletion");
        storage.Attempted.Should().BeEquivalentTo(world.Going, "a failure does not stop the files that follow");
        storage.Deleted.Should().Equal(storage.Attempted.Skip(1), "the first one failed, whatever the order");
        logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("stays on storage")),
                It.Is<Exception>(e => e is IOException),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    // ---- the world ----

    private sealed record World(Guid Departing, List<string> Going, string Staying);

    /// <summary>
    /// The departing user owns a campaign and a soft-deleted one, last updated another user's campaign, and owns a
    /// personal book that another user's campaign photographed. Another user's photo of a community book stays.
    /// </summary>
    private static async Task<World> SeedWorldAsync(MeepleAiDbContext db)
    {
        var departing = Guid.NewGuid();
        var other = Guid.NewGuid();
        var game = Guid.NewGuid();

        var community = GameBook.CreateCommunity(GameRef.Shared(game), "Comunitario", GameBookRole.Tutorial,
            ParagraphScheme.ParagraphNumber, "en", sequentialRead: false, kbSourceDocId: null, physicalOnly: false,
            createdBy: other);
        var personal = GameBook.CreatePersonal(GameRef.Shared(game), departing, "Personale", GameBookRole.Tutorial,
            ParagraphScheme.ParagraphNumber, "en", sequentialRead: false, kbSourceDocId: null, physicalOnly: false);

        var owned = GamebookCampaignSession.Create(GameRef.Shared(game), departing, "Sua");
        var softDeleted = GamebookCampaignSession.Create(GameRef.Shared(game), departing, "Cancellata");
        softDeleted.SoftDelete(departing);
        var touched = GamebookCampaignSession.Create(GameRef.Shared(game), other, "Toccata da lui");
        touched.Touch(departing);
        var others = GamebookCampaignSession.Create(GameRef.Shared(game), other, "Dell'altro");

        db.GameBooks.AddRange(community, personal);
        db.GamebookCampaignSessions.AddRange(owned, softDeleted, touched, others);

        var going = new List<string>();
        foreach (var (campaign, book) in new[]
                 {
                     (owned, community), (softDeleted, community), (touched, community), (others, personal),
                 })
        {
            var photo = GamebookPhotoArtifact.Create(campaign.Id, book.Id, $"gamebook-photos/{campaign.Id:N}|{Guid.NewGuid():N}");
            db.GamebookPhotoArtifacts.Add(photo);
            going.Add(photo.S3Key);
        }

        var staying = GamebookPhotoArtifact.Create(others.Id, community.Id, $"gamebook-photos/{others.Id:N}|{Guid.NewGuid():N}");
        db.GamebookPhotoArtifacts.Add(staying);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();

        return new World(departing, going, staying.S3Key);
    }

    // ---- plumbing ----

    private static DeleteDepartingUserGamebookPhotoFilesCommandHandler Handler(
        MeepleAiDbContext db,
        IAfterCommitWork afterCommit,
        ILogger<DeleteDepartingUserGamebookPhotoFilesCommandHandler>? logger = null) =>
        new(db, afterCommit, logger ?? new Mock<ILogger<DeleteDepartingUserGamebookPhotoFilesCommandHandler>>().Object);

    /// <summary>Holds the work instead of running it: the test decides when «the commit» happens.</summary>
    private sealed class HeldAfterCommitWork : IAfterCommitWork
    {
        public List<Func<IServiceProvider, CancellationToken, Task>> Work { get; } = new();

        public Task RunAfterCommitAsync(
            Func<IServiceProvider, CancellationToken, Task> work, CancellationToken cancellationToken)
        {
            Work.Add(work);
            return Task.CompletedTask;
        }

        public async Task RunAsync(RecordingStorage storage)
        {
            var services = new ServiceCollection().AddSingleton<IGamebookPhotoStorage>(storage).BuildServiceProvider();
            foreach (var work in Work)
            {
                // As AfterCommitWork does: a new scope, and no token of the request.
                await work(services, CancellationToken.None);
            }
        }
    }

    private sealed class RecordingStorage(bool failTheFirst = false) : IGamebookPhotoStorage
    {
        public List<string> Attempted { get; } = new();
        public List<string> Deleted { get; } = new();

        public Task<string> UploadAsync(
            Stream photoStream, string contentType, Guid campaignId, Guid photoId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the deletion uploads nothing");

        public Task<Stream> RetrieveAsync(string storageKey, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("the deletion reads nothing");

        public Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
        {
            Attempted.Add(storageKey);
            if (failTheFirst && Attempted.Count == 1)
            {
                throw new IOException("the storage refused the delete (#5515 test)");
            }

            Deleted.Add(storageKey);
            return Task.CompletedTask;
        }
    }
}
