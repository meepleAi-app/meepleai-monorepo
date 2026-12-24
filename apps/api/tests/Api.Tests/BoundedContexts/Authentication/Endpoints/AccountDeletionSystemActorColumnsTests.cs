using Api.BoundedContexts.GameManagement.Domain.Entities.PauseSnapshot;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands.MechanicExtractor;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.BoundedContexts.SharedGameCatalog.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Endpoints;

/// <summary>
/// #5515, gruppo B1: le colonne dove il sistema scriveva un utente che non c'è (<c>00000000-…-001</c>) hanno una chiave
/// <c>SET NULL</c> verso <c>users</c>, e NULL è anche il sistema. Qui l'admin o l'host se ne va, dalle due strade di
/// cancellazione, e le sue righe restano senza di lui; poi chi le usa ancora le rilegge dal repository e le salva.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>mechanic_cards.suppressed_by</c> e <c>mechanic_card_audit_log.actor_id</c>: la carta resta soppressa
/// (<c>ck_mechanic_cards_suppression_completeness</c> legge lo stato dall'ora e dal motivo), e la sua traccia resta.
/// Il feedback dell'admin se ne va con lui, e il ricalcolo azzera i contatori che aveva fatto salire.</item>
/// <item><c>pause_snapshots.saved_by_user_id</c>: lo snapshot resta alla partita, che sopravvive anche lei all'host.
/// Il repository lo ricostruisce e lo riscrive per intero: un NULL letto come <see cref="Guid.Empty"/> fallirebbe lì,
/// con 23503.</item>
/// </list>
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionSystemActorColumnsTests
    : IClassFixture<AccountDeletionHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionSystemActorColumnsTests(AccountDeletionHostFixture hostFixture)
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
    public async Task DeletingTheAdminWhoSuppressedACard_KeepsItSuppressed_AndTheRecountDropsTheirFeedback(DeletionPath path)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (_, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        Guid suppressedCard, activeCard;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            // L'admin ha segnalato un errore su entrambe le carte, e una l'ha soppressa: i contatori contano la sua
            // segnalazione.
            suppressedCard = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(
                scope, departing, negatives: 1, positives: 0, isSuppressed: true, errorReportsCount: 1, feedbackScore: 0m);
            activeCard = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(
                scope, departing, negatives: 1, positives: 0, errorReportsCount: 1, feedbackScore: 0m);
        }

        var auditId = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.MechanicCardAuditLog.Add(new MechanicCardAuditLogEntity
            {
                Id = auditId,
                CardId = suppressedCard,
                Action = "suppressed",
                ActorId = departing,
                OccurredAt = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync(Ct);
        });

        await ShouldHaveDeletedAsync(path, departing, departingToken, otherToken);

        var card = await ReadCardAsync(suppressedCard);
        card.SuppressedBy.Should().BeNull("the key to users is SET NULL");
        card.IsSuppressed.Should().BeTrue("the takedown stays, without the admin who did it");
        card.SuppressedAt.Should().NotBeNull();
        card.SuppressedReason.Should().Be(MechanicCardAutoSuppressionSeed.SeededSuppressionReason);
        (await WithDbAsync(db => db.MechanicCardAuditLog.AsNoTracking().Where(a => a.Id == auditId)
            .Select(a => a.ActorId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the audit row stays, anonymous");
        (await WithDbAsync(db => db.MechanicCardFeedback.CountAsync(
            f => f.CardId == suppressedCard || f.CardId == activeCard, Ct)))
            .Should().Be(0, "the feedback goes with the account that gave it");

        // Il ricalcolo rilegge le due carte dal repository e le salva: i contatori tornano a zero, la soppressione resta.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IMediator>()
                .Send(new RunMechanicCardAutoSuppressionCommand(), Ct);
            result.Suppressed.Should().Be(0);
        }

        var recounted = await ReadCardAsync(suppressedCard);
        recounted.ErrorReportsCount.Should().Be(0);
        recounted.FeedbackScore.Should().BeNull();
        recounted.IsSuppressed.Should().BeTrue();
        recounted.SuppressedBy.Should().BeNull();
        var active = await ReadCardAsync(activeCard);
        active.ErrorReportsCount.Should().Be(0);
        active.FeedbackScore.Should().BeNull();
        active.IsSuppressed.Should().BeFalse();
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingTheHostWhoPausedASession_KeepsTheSnapshot_ReadAndSavedAgainWithoutAnAuthor(DeletionPath path)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var sessionId = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.LiveGameSessions.Add(new LiveGameSessionEntity
            {
                Id = sessionId,
                SessionCode = sessionId.ToString("N")[..6].ToUpperInvariant(),
                GameName = "Partita in pausa",
                CreatedByUserId = departing,
                Status = (int)LiveSessionStatus.Paused,
                CurrentTurnIndex = 3,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                AgentMode = (int)AgentSessionMode.None,
                ScoringConfigJson = "{}",
            });
            return await db.SaveChangesAsync(Ct);
        });

        var snapshot = PauseSnapshot.Create(
            sessionId, currentTurn: 3, currentPhase: "Commercio", new List<PlayerScoreSnapshot>(), departing, isAutoSave: false);
        await WithScopeAsync(async (db, services) =>
        {
            await services.GetRequiredService<IPauseSnapshotRepository>().AddAsync(snapshot, Ct);
            await db.SaveChangesAsync(Ct);
        });

        await ShouldHaveDeletedAsync(path, departing, departingToken, adminToken);

        (await WithDbAsync(db => db.PauseSnapshots.AsNoTracking().Where(s => s.Id == snapshot.Id)
            .Select(s => s.SavedByUserId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the snapshot stays with the session, without the host");
        (await WithDbAsync(db => db.LiveGameSessions.AsNoTracking().IgnoreQueryFilters().AnyAsync(s => s.Id == sessionId, Ct)))
            .Should().BeTrue("the session outlives its host");

        // Il repository lo ricostruisce, e l'aggiornamento riscrive tutta la riga.
        await WithScopeAsync(async (db, services) =>
        {
            var snapshots = services.GetRequiredService<IPauseSnapshotRepository>();
            var read = await snapshots.GetByIdAsync(snapshot.Id, Ct);
            read!.SavedByUserId.Should().BeNull("the host's account is gone");
            read.UpdateSummary("Turno 3: si commerciava il grano.");
            await snapshots.UpdateAsync(read, Ct);
            await db.SaveChangesAsync(Ct);
        });
        (await WithDbAsync(db => db.PauseSnapshots.AsNoTracking().Where(s => s.Id == snapshot.Id)
            .Select(s => new { s.SavedByUserId, s.AgentConversationSummary }).SingleAsync(Ct)))
            .Should().BeEquivalentTo(new
            {
                SavedByUserId = (Guid?)null,
                AgentConversationSummary = (string?)"Turno 3: si commerciava il grano.",
            });
    }

    // ---- the deletion ----

    private async Task ShouldHaveDeletedAsync(DeletionPath path, Guid departing, string departingToken, string otherAdminToken)
    {
        var response = path == DeletionPath.Self
            ? await SendAsync(departingToken, HttpMethod.Delete, "/api/v1/users/me")
            : await SendAsync(otherAdminToken, HttpMethod.Delete, $"/api/v1/admin/users/{departing}");

        response.IsSuccessStatusCode.Should().BeTrue(
            $"the account must be deletable: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        (await WithDbAsync(db => db.Users.AnyAsync(u => u.Id == departing, Ct))).Should().BeFalse("the account is gone");
    }

    // ---- plumbing ----

    private Task<MechanicCardEntity> ReadCardAsync(Guid id) =>
        WithDbAsync(db => db.MechanicCards.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == id, Ct));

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
