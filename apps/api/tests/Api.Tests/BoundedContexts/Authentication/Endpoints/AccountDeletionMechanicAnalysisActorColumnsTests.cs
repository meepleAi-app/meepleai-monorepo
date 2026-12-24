using System.Net;
using System.Text.Json;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands.MechanicExtractor;
using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.UserNotifications.Application.Constants;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Endpoints;

/// <summary>
/// #5515, gruppo B2: <c>mechanic_analyses.created_by</c>, <c>mechanic_analyses.reviewed_by</c> e
/// <c>mechanic_status_audit.actor_id</c> hanno una chiave <c>SET NULL</c> verso <c>users</c>, e NULL è anche il sistema
/// (decisione D3). Qui il creatore o il revisore se ne va, dalle due strade di cancellazione, e le sue analisi restano
/// senza di lui; poi chi le usa ancora le rilegge dal repository e le salva.
/// </summary>
/// <remarks>
/// Il repository ricostruisce l'analisi e la riscrive per intero: un NULL letto come <see cref="Guid.Empty"/> fallirebbe
/// lì, con 23503 sulla chiave di <c>created_by</c>. Per questo ogni caso salva di nuovo dopo la cancellazione.
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionMechanicAnalysisActorColumnsTests
    : IClassFixture<AccountDeletionHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionMechanicAnalysisActorColumnsTests(AccountDeletionHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private const int InReview = (int)MechanicAnalysisStatus.InReview;
    private const int Published = (int)MechanicAnalysisStatus.Published;
    private const int Rejected = (int)MechanicAnalysisStatus.Rejected;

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
    public async Task DeletingTheCreatorOfAnAnalysisInReview_LeavesItWithoutCreator_AndAnotherAdminPublishesIt(DeletionPath path)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (other, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var gameId = await SeedSharedGameAsync();
        var analysisId = await PersistAsync(analysis => analysis.SubmitForReview(departing, DateTime.UtcNow), gameId, departing);

        await ShouldHaveDeletedAsync(path, departing, departingToken, otherToken);

        (await ReadAnalysisAsync(analysisId)).Should().Be(((Guid?)null, (Guid?)null, (int)MechanicAnalysisStatus.InReview));
        (await ReadAuditAsync(analysisId)).Should().BeEquivalentTo(
            new[] { (InReview, (Guid?)null) }, "the audit row stays, anonymous");

        using (var status = await GetJsonAsync(otherToken, $"/api/v1/admin/mechanic-analyses/{analysisId}/status"))
        {
            status.RootElement.GetProperty("createdBy").ValueKind.Should().Be(JsonValueKind.Null);
            // L'host serializza gli enum come stringhe (JsonStringEnumConverter in Program.cs).
            status.RootElement.GetProperty("status").GetString().Should().Be(nameof(MechanicAnalysisStatus.InReview));
        }

        using (var metrics = await GetJsonAsync(otherToken, "/api/v1/admin/mechanic-analyses/metrics/summary"))
        {
            metrics.RootElement.GetProperty("inReviewCount").GetInt32().Should().Be(1);
        }

        // Un altro admin la rilegge dal repository e la pubblica: il salvataggio riscrive created_by.
        await WithScopeAsync(async (db, services) =>
        {
            var repository = services.GetRequiredService<IMechanicAnalysisRepository>();
            var analysis = await repository.GetByIdWithClaimsAsync(analysisId, Ct);
            analysis!.CreatedBy.Should().BeNull("the creator's account is gone");
            var now = DateTime.UtcNow;
            analysis.ApproveClaim(analysis.Claims.Single().Id, other, now);
            analysis.Approve(other, now);
            repository.Update(analysis);
            await db.SaveChangesAsync(Ct);
        });

        (await ReadAnalysisAsync(analysisId)).Should().Be(((Guid?)null, (Guid?)other, (int)MechanicAnalysisStatus.Published));
        (await ReadAuditAsync(analysisId)).Should().BeEquivalentTo(new[] { (InReview, (Guid?)null), (Published, (Guid?)other) });
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingTheReviewerOfAPublishedAnalysis_KeepsItPublished_WithoutReviewer(DeletionPath path)
    {
        var (creator, _) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (other, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var gameId = await SeedSharedGameAsync();
        var analysisId = await PersistAsync(analysis =>
        {
            var now = DateTime.UtcNow;
            analysis.SubmitForReview(creator, now);
            analysis.ApproveClaim(analysis.Claims.Single().Id, departing, now);
            analysis.Approve(departing, now);
        }, gameId, creator);

        await ShouldHaveDeletedAsync(path, departing, departingToken, otherToken);

        (await ReadAnalysisAsync(analysisId)).Should().Be(((Guid?)creator, (Guid?)null, (int)MechanicAnalysisStatus.Published),
            "the analysis stays published, without the admin who approved it");
        (await ReadAuditAsync(analysisId)).Should().BeEquivalentTo(new[] { (InReview, (Guid?)creator), (Published, (Guid?)null) });

        using (var status = await GetJsonAsync(otherToken, $"/api/v1/admin/mechanic-analyses/{analysisId}/status"))
        {
            status.RootElement.GetProperty("reviewedBy").ValueKind.Should().Be(JsonValueKind.Null);
            status.RootElement.GetProperty("createdBy").GetGuid().Should().Be(creator);
        }

        // Decisione D3, effetto accettato: la revisione di un admin che se ne va passa fra le non umane.
        using (var metrics = await GetJsonAsync(otherToken, "/api/v1/admin/mechanic-analyses/metrics/summary"))
        {
            metrics.RootElement.GetProperty("publishedCount").GetInt32().Should().Be(1);
            metrics.RootElement.GetProperty("averageReviewTimeHours").ValueKind.Should().Be(JsonValueKind.Null);
        }

        // Un altro admin la sospende: la rilegge dal repository e la salva.
        await WithScopeAsync(async (db, services) =>
        {
            var repository = services.GetRequiredService<IMechanicAnalysisRepository>();
            var analysis = await repository.GetByIdWithClaimsAsync(analysisId, Ct);
            analysis!.ReviewedBy.Should().BeNull();
            var now = DateTime.UtcNow;
            analysis.Suppress(other, "Takedown request from the publisher", SuppressionRequestSource.Email, now, now);
            repository.Update(analysis);
            await db.SaveChangesAsync(Ct);
        });

        (await ReadAnalysisAsync(analysisId)).Should().Be(((Guid?)creator, (Guid?)null, (int)MechanicAnalysisStatus.Published));
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task AStaleDraftOfADeletedCreator_IsRejectedBySystem_WithoutReviewerNorNotification(DeletionPath path)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (staying, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var orphanDraft = await PersistAsync(_ => { }, await SeedSharedGameAsync(), departing, DateTime.UtcNow.AddHours(-6));
        // Il controllo nell'altra direzione: la bozza di un creatore che c'è ancora, e che va avvisato.
        var ownedDraft = await PersistAsync(_ => { }, await SeedSharedGameAsync(), staying, DateTime.UtcNow.AddHours(-6));

        await ShouldHaveDeletedAsync(path, departing, departingToken, otherToken);

        ExpireStaleDraftsResult result = null!;
        await WithScopeAsync(async (_, services) =>
            result = await services.GetRequiredService<IMediator>().Send(new ExpireStaleMechanicAnalysisDraftsCommand(), Ct));

        result.Should().Be(new ExpireStaleDraftsResult(Found: 2, Expired: 2));
        (await ReadAnalysisAsync(orphanDraft)).Should().Be(((Guid?)null, (Guid?)null, (int)MechanicAnalysisStatus.Rejected),
            "the expiry is the system's: no reviewer, and the creator is gone");
        (await ReadAnalysisAsync(ownedDraft)).Should().Be(((Guid?)staying, (Guid?)null, (int)MechanicAnalysisStatus.Rejected),
            "the expiry is the system's even when the creator is still there (decisione D3)");
        (await ReadAuditAsync(orphanDraft)).Should().BeEquivalentTo(new[] { (Rejected, (Guid?)null) });

        // L'host dei test lascia gli eventi nell'outbox (OutboxOnly, nessun processore): qui l'evento si consegna a mano,
        // come farebbe il processore, a ogni gestore registrato.
        foreach (var draft in new[] { orphanDraft, ownedDraft })
        {
            var deliver = async () => await WithScopeAsync(async (_, services) =>
                await services.GetRequiredService<IPublisher>().Publish(
                    new MechanicAnalysisStatusChangedEvent(
                        draft,
                        MechanicAnalysisStatus.Draft,
                        MechanicAnalysisStatus.Rejected,
                        actorId: null,
                        note: MechanicAnalysis.AutoRejectionReasons.StaleDraftExpired),
                    Ct));
            await deliver.Should().NotThrowAsync("an analysis without its creator is a normal state");
        }

        (await CountRejectionNotificationsAsync(orphanDraft)).Should().Be(0, "there is nobody to notify");
        (await CountRejectionNotificationsAsync(ownedDraft)).Should().Be(1, "the creator who is still there is notified");
    }

    // ---- seeding ----

    private async Task<Guid> SeedSharedGameAsync() =>
        await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"#5515 {Guid.NewGuid():N}"));

    /// <summary>
    /// Un'analisi con un claim, creata da <paramref name="createdBy"/> e portata dove serve da <paramref name="advance"/>.
    /// Passa dal repository, così le righe di <c>mechanic_status_audit</c> sono quelle che scrive lui.
    /// </summary>
    private async Task<Guid> PersistAsync(
        Action<MechanicAnalysis> advance, Guid sharedGameId, Guid createdBy, DateTime? createdAt = null)
    {
        var analysis = MechanicAnalysis.Create(
            sharedGameId: sharedGameId,
            pdfDocumentId: Guid.NewGuid(),
            promptVersion: "v1",
            createdBy: createdBy,
            createdAt: createdAt ?? DateTime.UtcNow,
            modelUsed: "deepseek-chat",
            provider: "deepseek",
            costCapUsd: 1m);

        // L'id del claim si sceglie prima, perché la citazione lo porta (chiave verso mechanic_claims).
        var claimId = Guid.NewGuid();
        analysis.AddClaim(MechanicClaim.Reconstitute(
            id: claimId,
            analysisId: analysis.Id,
            section: MechanicSection.Mechanics,
            text: "On each turn, draw one card.",
            displayOrder: 0,
            status: MechanicClaimStatus.Pending,
            reviewedBy: null,
            reviewedAt: null,
            rejectionNote: null,
            citations: new[]
            {
                MechanicCitation.Create(claimId: claimId, pdfPage: 1, quote: "Each turn draw one card.", chunkId: null, displayOrder: 0),
            }));
        advance(analysis);

        await WithScopeAsync(async (db, services) =>
        {
            await services.GetRequiredService<IMechanicAnalysisRepository>().AddAsync(analysis, Ct);
            await db.SaveChangesAsync(Ct);
        });
        return analysis.Id;
    }

    // ---- the deletion ----

    private async Task ShouldHaveDeletedAsync(DeletionPath path, Guid departing, string departingToken, string otherAdminToken)
    {
        var response = path == DeletionPath.Self
            ? await SendAsync(departingToken, HttpMethod.Delete, "/api/v1/users/me")
            : await SendAsync(otherAdminToken, HttpMethod.Delete, $"/api/v1/admin/users/{departing}");

        if (!response.IsSuccessStatusCode)
        {
            response.IsSuccessStatusCode.Should().BeTrue(
                $"the account must be deletable: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}. "
                + $"The users row cannot go because: {await WhyTheUserRowCannotGoAsync(departing)}");
        }

        (await WithDbAsync(db => db.Users.AnyAsync(u => u.Id == departing, Ct))).Should().BeFalse("the account is gone");
    }

    /// <summary>Il vincolo che rifiuta il <c>DELETE</c> della riga di users, letto in una transazione annullata.</summary>
    private async Task<string> WhyTheUserRowCannotGoAsync(Guid userId)
    {
        await using var connection = new NpgsqlConnection(_hostFixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand("DELETE FROM users WHERE \"Id\" = @id", connection, transaction);
            command.Parameters.AddWithValue("id", userId);
            var rows = await command.ExecuteNonQueryAsync(Ct);
            return rows == 0 ? "the row is already gone" : "nothing: Postgres deletes it";
        }
        catch (PostgresException ex)
        {
            return $"{ex.SqlState} {ex.ConstraintName} on {ex.TableName}: {ex.MessageText}";
        }
        finally
        {
            await transaction.RollbackAsync(Ct);
        }
    }

    // ---- reading ----

    private Task<(Guid? CreatedBy, Guid? ReviewedBy, int Status)> ReadAnalysisAsync(Guid id) =>
        WithDbAsync(async db =>
        {
            var row = await db.MechanicAnalyses.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.Id == id)
                .Select(a => new { a.CreatedBy, a.ReviewedBy, a.Status })
                .SingleAsync(Ct);
            return (row.CreatedBy, row.ReviewedBy, row.Status);
        });

    /// <summary>Le righe di <c>mechanic_status_audit</c> come (stato d'arrivo, attore), senza ordine: due transizioni
    /// dello stesso seed possono avere la stessa ora.</summary>
    private async Task<List<(int To, Guid? Actor)>> ReadAuditAsync(Guid analysisId)
    {
        var rows = await WithDbAsync(db => db.MechanicStatusAudits.AsNoTracking()
            .Where(a => a.AnalysisId == analysisId)
            .Select(a => new { a.ToStatus, a.ActorId })
            .ToListAsync(Ct));
        return rows.Select(r => (r.ToStatus, r.ActorId)).ToList();
    }

    private Task<int> CountRejectionNotificationsAsync(Guid analysisId)
    {
        var link = NotificationRoutes.AdminMechanicAnalysisReview(analysisId);
        return WithDbAsync(db => db.Notifications.CountAsync(n => n.Link == link, Ct));
    }

    private async Task<JsonDocument> GetJsonAsync(string token, string uri)
    {
        using var response = await SendAsync(token, HttpMethod.Get, uri);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {uri} answered {body}");
        return JsonDocument.Parse(body);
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
