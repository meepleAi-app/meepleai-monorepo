using Api.BoundedContexts.KnowledgeBase.Application.Channels;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.BackgroundServices;
using Api.Infrastructure.Entities.KnowledgeBase;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Api.Tests.Infrastructure.BackgroundServices;

/// <summary>
/// #5332: the reindex queue lives in memory. A job still queued or running when the process stopped has no one left to
/// run it, and since one reindex of a game at a time is allowed, kept active it would refuse every reindex of its game
/// for good. The worker closes those as failed when it starts, and leaves alone the jobs of its own process.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5332")]
public sealed class KbReindexProcessorServiceInterruptedJobsTests : IDisposable
{
    private readonly string _databaseName = Guid.NewGuid().ToString();
    private readonly MeepleAiDbContext _db;

    public KbReindexProcessorServiceInterruptedJobsTests() => _db = TestDbContextFactory.CreateInMemoryDbContext(_databaseName);

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task AtStart_TheJobsAPreviousProcessLeftActive_AreClosedAsFailed_AndTheRestStayAsTheyWere()
    {
        var before = DateTime.UtcNow.AddMinutes(-10);
        var queued = AddJob("queued", before);
        var running = AddJob("running", before);
        var completed = AddJob("completed", before);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        // The worker's scope gets a context of its own on the same database: a DbContext is not for two threads.
        var services = new ServiceCollection();
        services.AddScoped(_ => TestDbContextFactory.CreateInMemoryDbContext(_databaseName));
        services.AddScoped<IKbReindexJobRepository>(sp => new KbReindexJobRepository(sp.GetRequiredService<MeepleAiDbContext>()));
        services.AddScoped<IUnitOfWork>(sp => new UnitOfWork(sp.GetRequiredService<MeepleAiDbContext>()));
        await using var provider = services.BuildServiceProvider();

        var sut = new KbReindexProcessorService(
            new KbReindexChannel(), provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<KbReindexProcessorService>.Instance);
        // A job this process queues after it started is its own: the worker will run it.
        var ours = AddJob("queued", DateTime.UtcNow.AddSeconds(1));
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await sut.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            // The observable state, not a delay: the worker runs on a thread of its own.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (await StatusOfAsync(running) != "failed" && DateTime.UtcNow < deadline)
                await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        finally
        {
            await sut.StopAsync(CancellationToken.None);
        }

        var jobs = await _db.KbReindexJobs.AsNoTracking().ToDictionaryAsync(j => j.Id, TestContext.Current.CancellationToken);
        jobs[queued].Status.Should().Be("failed");
        jobs[queued].FailureReason.Should().Be(KbReindexProcessorService.InterruptedFailureText);
        jobs[running].Status.Should().Be("failed");
        jobs[completed].Status.Should().Be("completed", "a finished job is history");
        jobs[ours].Status.Should().Be("queued", "a job created after the worker started belongs to this process");
    }

    private Guid AddJob(string status, DateTime createdAt)
    {
        var id = Guid.NewGuid();
        _db.KbReindexJobs.Add(new KbReindexJobEntity
        {
            Id = id, GameId = Guid.NewGuid(), UserId = Guid.NewGuid(), Status = status, TotalPdfs = 1,
            CreatedAt = createdAt, StartedAt = status == "queued" ? null : createdAt,
            CompletedAt = status == "completed" ? createdAt : null,
        });
        return id;
    }

    private async Task<string> StatusOfAsync(Guid id)
    {
        _db.ChangeTracker.Clear();
        return (await _db.KbReindexJobs.AsNoTracking().SingleAsync(j => j.Id == id)).Status;
    }
}
