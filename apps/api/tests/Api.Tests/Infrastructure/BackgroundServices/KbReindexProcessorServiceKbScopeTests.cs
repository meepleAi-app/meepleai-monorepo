using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Channels;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.BackgroundServices;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.Infrastructure.BackgroundServices;

/// <summary>
/// #5332: what the worker rebuilds and how it lets go of a job. A catalog game's reindex rebuilds the catalog's KB, its
/// public PDFs: not another user's private upload on that game, nor a private game's PDF that also carries the catalog
/// id; the command counted those out, and the worker must not take them back in. And a job it cannot mark failed at the
/// first attempt is not left active, where it would hold the game's one reindex until a restart.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5332")]
public sealed class KbReindexProcessorServiceKbScopeTests : IDisposable
{
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task ACatalogGamesReindex_RebuildsItsPublicPdfs_AndNoOneElsesPrivateUpload()
    {
        var setup = AddPdf(isPublic: true, privateGameId: null, text: "Setup.");
        var scoring = AddPdf(isPublic: true, privateGameId: null, text: "Scoring.");
        AddPdf(isPublic: false, privateGameId: null, text: "Someone's house rules.");
        AddPdf(isPublic: true, privateGameId: Guid.NewGuid(), text: "A private game's legacy PDF.");
        AddPdf(isPublic: true, privateGameId: null, text: null);
        _db.SaveChanges();
        var job = KbReindexJob.Create(_gameId, _userId, totalPdfs: 2);
        var jobs = new Mock<IKbReindexJobRepository>();
        jobs.Setup(r => r.GetByIdAsync(job.Id, It.IsAny<CancellationToken>())).ReturnsAsync(job);
        var indexed = new List<string>();

        await RunAsync(jobs.Object, job, sent => { lock (indexed) indexed.Add(sent.PdfId); }, until: () => job.Status != "queued" && job.Status != "running");

        indexed.Should().BeEquivalentTo(new[] { setup.ToString(), scoring.ToString() });
        job.Status.Should().Be("completed");
    }

    [Fact]
    public async Task AJobTheWorkerCannotMarkFailedAtOnce_IsMarkedFailedOnTheNextAttempt()
    {
        // The job's own load fails (the database is gone for a moment), and so does the first attempt to mark it failed.
        var job = KbReindexJob.Create(_gameId, _userId, totalPdfs: 1);
        var jobs = new Mock<IKbReindexJobRepository>();
        jobs.SetupSequence(r => r.GetByIdAsync(job.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unavailable"))
            .ThrowsAsync(new InvalidOperationException("database unavailable"))
            .ReturnsAsync(job);

        await RunAsync(jobs.Object, job, _ => { }, until: () => job.Status == "failed");

        job.Status.Should().Be("failed", "a job left queued holds the game's one active reindex until a restart");
        job.FailureReason.Should().Be(KbReindexProcessorService.WorkerFailureText);
    }

    private async Task RunAsync(IKbReindexJobRepository jobs, KbReindexJob job, Action<IndexPdfCommand> onIndex, Func<bool> until)
    {
        var services = new ServiceCollection();
        services.AddSingleton(jobs);
        services.AddSingleton(Mock.Of<IUnitOfWork>());
        services.AddSingleton(_db);
        services.AddScoped<IMediator>(_ =>
        {
            var mediator = new Mock<IMediator>();
            mediator.Setup(m => m.Send(It.IsAny<IndexPdfCommand>(), It.IsAny<CancellationToken>()))
                .Callback<IRequest<IndexingResultDto>, CancellationToken>((command, _) => onIndex((IndexPdfCommand)command))
                .ReturnsAsync(new IndexingResultDto { Success = true });
            return mediator.Object;
        });
        await using var provider = services.BuildServiceProvider();

        var channel = new KbReindexChannel();
        var sut = new KbReindexProcessorService(
            channel, provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<KbReindexProcessorService>.Instance);
        await sut.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            await channel.Writer.WriteAsync(new KbReindexJobRequest(job.Id, _gameId, _userId), TestContext.Current.CancellationToken);

            // The observable state, not a delay: the worker runs on a thread of its own.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!until() && DateTime.UtcNow < deadline)
                await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        finally
        {
            await sut.StopAsync(CancellationToken.None);
        }
    }

    private Guid AddPdf(bool isPublic, Guid? privateGameId, string? text)
    {
        var id = Guid.NewGuid();
        _db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = id, SharedGameId = _gameId, PrivateGameId = privateGameId, FileName = "rules.pdf", FilePath = "/tmp/rules.pdf",
            FileSizeBytes = 100, ContentType = "application/pdf", UploadedByUserId = Guid.NewGuid(), ExtractedText = text,
            ProcessingState = "Ready", IsPublic = isPublic,
        });
        return id;
    }
}
