using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.GameToolkit.Domain.Entities;
using Api.BoundedContexts.GameToolkit.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameToolkit;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using TrackingSession = Api.BoundedContexts.SessionTracking.Domain.Entities.Session;

namespace Api.Tests.BoundedContexts.Authentication.Endpoints;

/// <summary>
/// #5515, gruppo A: le colonne dell'autore di ciò che resta agli altri, o all'amministrazione, hanno una chiave
/// <c>SET NULL</c> verso <c>users</c>. Qui l'autore se ne va, dalle due strade di cancellazione, e le sue righe restano,
/// senza di lui; poi chi le usa ancora le rilegge e le salva.
/// </summary>
/// <remarks>
/// <para>
/// Una riga per contesto: un libro comunitario (GameManagement), una reindicizzazione (KnowledgeBase), una sessione di
/// tracciamento con un punteggio (SessionTracking), una versione di toolkit (GameToolkit), un job batch
/// (Administration).
/// </para>
/// <para>
/// Session, ScoreEntry e ToolkitVersion si ricostruiscono per riflessione: con un <see cref="Guid"/> nel dominio, il NULL
/// della colonna diventava <see cref="Guid.Empty"/> senza errori. ToolkitVersion riscrive tutta la riga a ogni
/// aggiornamento, e lì quel valore fallirebbe con 23503; KbReindexJob fa lo stesso, da <c>Hydrate</c>.
/// </para>
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionAuthorColumnsTests
    : IClassFixture<AccountDeletionHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionAuthorColumnsTests(AccountDeletionHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory (#4050).
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public enum DeletionPath
    {
        Self,
        FromTheAdminPanel,
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingTheAuthor_LeavesTheirRowsToTheOthers_WithoutAnAuthor(DeletionPath path)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (other, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var rows = await SeedWhatTheAuthorWroteAsync(departing, other);

        var response = path == DeletionPath.Self
            ? await SendAsync(departingToken, HttpMethod.Delete, "/api/v1/users/me")
            : await SendAsync(otherToken, HttpMethod.Delete, $"/api/v1/admin/users/{departing}");

        response.IsSuccessStatusCode.Should().BeTrue(
            $"the account must be deletable: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        (await WithDbAsync(db => db.Users.AnyAsync(u => u.Id == departing, Ct))).Should().BeFalse("the account is gone");

        (await WithDbAsync(db => db.GameBooks.IgnoreQueryFilters().Where(b => b.Id == rows.GameBookId)
            .Select(b => b.CreatedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the community book stays in the catalog");
        (await WithDbAsync(db => db.KbReindexJobs.Where(j => j.Id == rows.ReindexJobId).Select(j => j.UserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the reindex of a catalog game stays");
        (await WithDbAsync(db => db.SessionTrackingSessions.IgnoreQueryFilters().Where(s => s.Id == rows.SessionId)
            .Select(s => s.CreatedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the session stays for the participants");
        (await WithDbAsync(db => db.SessionTrackingScoreEntries.Where(s => s.Id == rows.ScoreEntryId)
            .Select(s => s.CreatedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the score stays in the session");
        (await WithDbAsync(db => db.ToolkitVersions.Where(v => v.Id == rows.ToolkitVersionId)
            .Select(v => v.PublishedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the published version stays to whoever installed it");
        (await WithDbAsync(db => db.BatchJobs.Where(j => j.Id == rows.BatchJobId).Select(j => j.CreatedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the admin's job stays, anonymous");
    }

    [Fact]
    public async Task WhatTheDeletedAuthorLeft_IsReadAndSavedAgainByTheOthers()
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (other, _) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var rows = await SeedWhatTheAuthorWroteAsync(departing, other);

        var response = await SendAsync(departingToken, HttpMethod.Delete, "/api/v1/users/me");
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(Ct));

        // La sessione: il creatore letto dal dominio è NULL, e un aggiornamento dell'altro giocatore si salva.
        await WithScopeAsync(async (db, services) =>
        {
            var sessions = services.GetRequiredService<ISessionRepository>();
            var session = await sessions.GetByIdAsync(rows.SessionId, Ct);
            session!.CreatedBy.Should().BeNull("the creator's account is gone");
            session.UpdateAudit(other);
            await sessions.UpdateAsync(session, Ct);
            await db.SaveChangesAsync(Ct);
        });
        (await WithDbAsync(db => db.SessionTrackingSessions.IgnoreQueryFilters().Where(s => s.Id == rows.SessionId)
            .Select(s => new { s.CreatedBy, s.UpdatedBy }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new { CreatedBy = (Guid?)null, UpdatedBy = (Guid?)other });

        // Il punteggio: l'autore letto dal dominio è NULL, e la correzione si salva.
        await WithScopeAsync(async (db, services) =>
        {
            var scores = services.GetRequiredService<IScoreEntryRepository>();
            var score = (await scores.GetBySessionIdAsync(rows.SessionId, Ct)).Single(s => s.Id == rows.ScoreEntryId);
            score.CreatedBy.Should().BeNull("the account that wrote the score is gone");
            score.UpdateScore(12m);
            await scores.UpdateAsync(score, Ct);
            await db.SaveChangesAsync(Ct);
        });
        (await WithDbAsync(db => db.SessionTrackingScoreEntries.Where(s => s.Id == rows.ScoreEntryId)
            .Select(s => new { s.CreatedBy, s.ScoreValue }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new { CreatedBy = (Guid?)null, ScoreValue = 12m });

        // La versione del toolkit: il proprietario la ritira, e l'aggiornamento riscrive tutta la riga.
        await WithScopeAsync(async (db, services) =>
        {
            var versions = services.GetRequiredService<IToolkitVersionRepository>();
            var version = await versions.GetByIdAsync(rows.ToolkitVersionId, Ct);
            version!.PublishedBy.Should().BeNull("the publisher's account is gone");
            version.Yank(other, "superata dalla 1.1.0", DateTime.UtcNow);
            await versions.UpdateAsync(version, Ct);
            await db.SaveChangesAsync(Ct);
        });
        (await WithDbAsync(db => db.ToolkitVersions.Where(v => v.Id == rows.ToolkitVersionId)
            .Select(v => new { v.PublishedBy, v.YankedBy }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new { PublishedBy = (Guid?)null, YankedBy = (Guid?)other });

        // La reindicizzazione: il servizio la prende in carico, e l'aggiornamento riscrive tutta la riga.
        await WithScopeAsync(async (db, services) =>
        {
            var jobs = services.GetRequiredService<IKbReindexJobRepository>();
            var job = await jobs.GetByIdAsync(rows.ReindexJobId, Ct);
            job!.UserId.Should().BeNull("the account that asked for the reindex is gone");
            job.MarkRunning();
            await jobs.UpdateAsync(job, Ct);
            await db.SaveChangesAsync(Ct);
        });
        (await WithDbAsync(db => db.KbReindexJobs.Where(j => j.Id == rows.ReindexJobId)
            .Select(j => new { j.UserId, j.Status }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new { UserId = (Guid?)null, Status = KbReindexJobStatus.Running });
    }

    // ---- seeding ----

    private sealed record AuthoredRows(
        Guid GameBookId,
        Guid ReindexJobId,
        Guid SessionId,
        Guid ScoreEntryId,
        Guid ToolkitVersionId,
        Guid BatchJobId);

    /// <summary>Una riga per contesto scritta dall'autore che se ne andrà; <paramref name="other"/> è chi resta.</summary>
    private async Task<AuthoredRows> SeedWhatTheAuthorWroteAsync(Guid author, Guid other)
    {
        var gameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"Authored {Guid.NewGuid():N}"));

        var book = GameBook.CreateCommunity(GameRef.Shared(gameId), "Regolamento", GameBookRole.RulesReference,
            ParagraphScheme.None, "it", sequentialRead: false, kbSourceDocId: null, physicalOnly: true, createdBy: author);
        var reindex = KbReindexJob.Create(gameId, author, totalPdfs: 1);
        var batchJob = BatchJob.Create(JobType.DataCleanup, "{}", author);
        var toolkit = new GameToolkitEntity { GameId = gameId, Name = "Il kit di casa", CreatedByUserId = other };
        var version = ToolkitVersion.Publish(toolkit.Id, "1.0.0", changelog: null, author, DateTime.UtcNow);

        // La sessione l'ha aperta l'autore; l'altro siede al tavolo, e il punteggio lo scrive l'autore.
        var session = TrackingSession.Create(author, gameId, SessionType.Generic);
        session.AddParticipant(ParticipantInfo.Create("Vera", isOwner: false, joinOrder: 2), other);
        var seat = session.Participants.Last();
        var score = ScoreEntry.Create(session.Id, seat.Id, 10m, author, roundNumber: 1);

        await WithScopeAsync(async (db, services) =>
        {
            db.GameBooks.Add(book);
            db.BatchJobs.Add(batchJob);
            db.GameToolkits.Add(toolkit);
            await db.SaveChangesAsync(Ct);

            await services.GetRequiredService<IKbReindexJobRepository>().AddAsync(reindex, Ct);
            await services.GetRequiredService<IToolkitVersionRepository>().AddAsync(version, Ct);
            await services.GetRequiredService<ISessionRepository>().AddAsync(session, Ct);
            await db.SaveChangesAsync(Ct);

            await services.GetRequiredService<IScoreEntryRepository>().AddAsync(score, Ct);
            await db.SaveChangesAsync(Ct);
        });

        return new AuthoredRows(book.Id, reindex.Id, session.Id, score.Id, version.Id, batchJob.Id);
    }

    // ---- plumbing ----

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task WithScopeAsync(Func<MeepleAiDbContext, IServiceProvider, Task> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>(), scope.ServiceProvider);
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri)
    {
        var client = _factory.CreateClient();
        return await client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(method, uri, token), Ct);
    }
}
