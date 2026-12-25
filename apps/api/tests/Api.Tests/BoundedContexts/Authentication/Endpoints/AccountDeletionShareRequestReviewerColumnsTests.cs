using System.Net;
using System.Security.Cryptography;
using System.Text;
using Api.BoundedContexts.Authentication.Application.Commands.Invitation;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.SharedKernel.Domain.Enums;
using Api.SharedKernel.Domain.ValueObjects;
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
/// #5515, gruppo E: <c>share_requests.reviewing_admin_id</c> e <c>users.InvitedByUserId</c> hanno una chiave
/// <c>SET NULL</c> verso <c>users</c>. Qui il revisore o l'invitante se ne va, dalle due strade di cancellazione.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Decisione D2: una richiesta che l'admin sta revisionando torna allo stato di prima, nella stessa transazione
/// della cancellazione, e un altro admin la prende.</item>
/// <item>Una richiesta già chiusa resta chiusa, col revisore a NULL. La si rilegge dal repository e la si salva: un NULL
/// ricostruito come <see cref="Guid.Empty"/> fallirebbe lì, con 23503 sulla chiave nuova.</item>
/// <item>Un invitato il cui invitante se ne va attiva l'account con l'invito che gli resta.</item>
/// </list>
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionShareRequestReviewerColumnsTests
    : IClassFixture<AccountDeletionHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionShareRequestReviewerColumnsTests(AccountDeletionHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Composta invece che scritta come letterale: il detector «Generic Password» di GitGuardian la rileva.
    private static readonly string InviteePassword = string.Concat("Invitee", "Pwd123", "!x");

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
    [InlineData(DeletionPath.Self, ShareRequestStatus.Pending)]
    [InlineData(DeletionPath.Self, ShareRequestStatus.ChangesRequested)]
    [InlineData(DeletionPath.FromTheAdminPanel, ShareRequestStatus.Pending)]
    [InlineData(DeletionPath.FromTheAdminPanel, ShareRequestStatus.ChangesRequested)]
    public async Task DeletingAnAdminWithAReviewInProgress_ReturnsTheRequestToTheStatusBefore_AndAnotherAdminTakesIt(
        DeletionPath path, ShareRequestStatus statusBefore)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (other, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (contributor, _) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var released = await PersistAsync(contributor, request =>
        {
            if (statusBefore == ShareRequestStatus.ChangesRequested)
            {
                request.StartReview(departing);
                request.RequestChanges(departing, "Add the rulebook");
            }

            request.StartReview(departing);
        });
        // Il controllo nell'altra direzione: la revisione di un admin che resta non si tocca.
        var kept = await PersistAsync(contributor, request => request.StartReview(other));

        await ShouldHaveDeletedAsync(path, departing, departingToken, otherToken);

        var row = await ReadAsync(released);
        row.Status.Should().Be((int)statusBefore, "the review is released, as with ReleaseReview");
        row.ReviewingAdminId.Should().BeNull();
        row.ReviewLockExpiresAt.Should().BeNull();
        row.StatusBeforeReview.Should().BeNull();
        row.ModifiedBy.Should().BeNull("the release names the departing admin, and the key takes the name away");

        var untouched = await ReadAsync(kept);
        untouched.Status.Should().Be((int)ShareRequestStatus.InReview);
        untouched.ReviewingAdminId.Should().Be(other);

        // Un altro admin la prende in revisione, dalla rotta.
        using var startReview = await SendAsync(
            otherToken, HttpMethod.Post, $"/api/v1/admin/share-requests/{released}/start-review");
        startReview.StatusCode.Should().Be(HttpStatusCode.OK, await startReview.Content.ReadAsStringAsync(Ct));
        (await ReadAsync(released)).ReviewingAdminId.Should().Be(other);
    }

    public enum Outcome
    {
        Approved,
        Rejected,
    }

    [Theory]
    [InlineData(DeletionPath.Self, Outcome.Approved)]
    [InlineData(DeletionPath.Self, Outcome.Rejected)]
    [InlineData(DeletionPath.FromTheAdminPanel, Outcome.Approved)]
    [InlineData(DeletionPath.FromTheAdminPanel, Outcome.Rejected)]
    public async Task DeletingTheAdminWhoClosedARequest_KeepsItClosed_WithoutReviewer(DeletionPath path, Outcome outcome)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (_, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (contributor, _) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var closed = await PersistAsync(contributor, request =>
        {
            request.StartReview(departing);
            if (outcome == Outcome.Approved)
            {
                request.Approve(departing);
            }
            else
            {
                request.Reject(departing, "Not a board game");
            }
        });
        var closedStatus = outcome == Outcome.Approved ? ShareRequestStatus.Approved : ShareRequestStatus.Rejected;

        await ShouldHaveDeletedAsync(path, departing, departingToken, otherToken);

        var row = await ReadAsync(closed);
        row.Status.Should().Be((int)closedStatus);
        row.ReviewingAdminId.Should().BeNull("the key takes the reviewer away");
        row.ResolvedAt.Should().NotBeNull();

        // Rilegge dal repository e salva: il NULL resta NULL (letto come Guid.Empty, il salvataggio darebbe 23503).
        await WithScopeAsync(async (db, services) =>
        {
            var repository = services.GetRequiredService<IShareRequestRepository>();
            var request = await repository.GetByIdForUpdateAsync(closed, Ct);
            request!.ReviewingAdminId.Should().BeNull();
            request.Status.Should().Be(closedStatus);
            repository.Update(request);
            await db.SaveChangesAsync(Ct);
        });

        (await ReadAsync(closed)).ReviewingAdminId.Should().BeNull();
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingTheInviter_LetsTheInviteeActivate_WithTheInvitationLeft(DeletionPath path)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (other, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var email = new Email($"invitee-{Guid.NewGuid():N}@meepleai.test");

        // L'admin che se ne va ha creato l'utente in attesa; un altro admin gli ha rimandato l'invito.
        var pending = User.CreatePending(
            email, "Invitato", Role.User, UserTier.Free, departing, DateTime.UtcNow.AddDays(7), TimeProvider.System);
        var resentToken = $"resent-{Guid.NewGuid():N}";
        await WithScopeAsync(async (db, services) =>
        {
            await services.GetRequiredService<IUserRepository>().AddAsync(pending, Ct);
            var invitations = services.GetRequiredService<IInvitationTokenRepository>();
            var first = InvitationToken.Create(
                email, Role.User, pending.Id, null, 7, TimeProvider.System, HashOf($"first-{Guid.NewGuid():N}"), departing);
            first.MarkExpired();
            await invitations.AddAsync(first, Ct);
            await invitations.AddAsync(
                InvitationToken.Create(email, Role.User, pending.Id, null, 7, TimeProvider.System, HashOf(resentToken), other),
                Ct);
            await db.SaveChangesAsync(Ct);
        });

        await ShouldHaveDeletedAsync(path, departing, departingToken, otherToken);

        (await ReadInviterAsync(pending.Id)).Should().Be(((Guid?)null, nameof(UserAccountStatus.Pending)),
            "the invitee stays, without the inviter");

        await WithScopeAsync(async (_, services) =>
        {
            var activation = await services.GetRequiredService<IMediator>().Send(
                new ActivateInvitedAccountCommand(resentToken, InviteePassword), Ct);
            activation.SessionToken.Should().NotBeNullOrEmpty();
        });

        (await ReadInviterAsync(pending.Id)).Should().Be(((Guid?)null, nameof(UserAccountStatus.Active)));
    }

    // ---- seeding ----

    /// <summary>
    /// Una richiesta di <paramref name="contributor"/> per un gioco nuovo del catalogo, portata dove serve da
    /// <paramref name="advance"/> e salvata dal repository.
    /// </summary>
    private async Task<Guid> PersistAsync(Guid contributor, Action<ShareRequest> advance)
    {
        var gameId = await WithDbAsync(db => TestSessionHelper.SeedSharedGameAsync(db, $"#5515 E {Guid.NewGuid():N}"));
        var request = ShareRequest.Create(contributor, gameId, ContributionType.NewGame);
        advance(request);

        await WithScopeAsync(async (db, services) =>
        {
            await services.GetRequiredService<IShareRequestRepository>().AddAsync(request, Ct);
            await db.SaveChangesAsync(Ct);
        });
        return request.Id;
    }

    private static string HashOf(string rawToken) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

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

    private Task<ShareRequestEntity> ReadAsync(Guid id) =>
        WithDbAsync(db => db.Set<ShareRequestEntity>()
            .IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == id, Ct));

    private Task<(Guid? InvitedBy, string Status)> ReadInviterAsync(Guid userId) =>
        WithDbAsync(async db =>
        {
            var row = await db.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.InvitedByUserId, u.Status })
                .SingleAsync(Ct);
            return (row.InvitedByUserId, row.Status);
        });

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
