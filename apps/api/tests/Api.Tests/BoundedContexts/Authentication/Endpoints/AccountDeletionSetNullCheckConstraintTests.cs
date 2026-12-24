using System.Net;
using System.Text.Json;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Endpoints;

/// <summary>
/// #5515: una chiave <c>SET NULL</c> porta a <c>NULL</c> la colonna quando la riga a cui punta se ne va, e un check
/// constraint che chiede quella colonna rifiuta la <c>UPDATE</c> con 23514: la cancellazione dell'account si ferma.
/// Qui, per ogni caso che il gate <c>SetNullColumnCheckConstraintArchitectureTests</c> ha trovato, le due strade di
/// cancellazione (<c>DELETE /users/me</c> e <c>DELETE /admin/users/{id}</c>) devono riuscire.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>mechanic_analyses.suppressed_by</c> e <c>cost_cap_override_by</c> (chiavi della 1/3): l'admin che ha
/// soppresso un'analisi o ne ha alzato il tetto di costo se ne va, e le due azioni restano applicate, senza autore.</item>
/// <item><c>user_library_entries.private_game_id</c>: il gioco privato se ne va con il suo proprietario, e la voce di
/// libreria che lo nomina non può restare senza gioco (<c>CK_UserLibraryEntry_GameSource</c>).</item>
/// </list>
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionSetNullCheckConstraintTests
    : IClassFixture<AccountDeletionHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionSetNullCheckConstraintTests(AccountDeletionHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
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
    public async Task DeletingTheAdminWhoSuppressedAnAnalysis_KeepsTheSuppressionWithoutAnAuthor(DeletionPath path)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (other, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var gameId = await SeedSharedGameAsync();
        var suppressedAt = new DateTime(2026, 12, 20, 9, 30, 0, DateTimeKind.Utc);
        var analysisId = await SeedAnalysisAsync(gameId, createdBy: other, a =>
        {
            a.IsSuppressed = true;
            a.SuppressedAt = suppressedAt;
            a.SuppressedBy = departing;
            a.SuppressionReason = "Takedown request from the publisher";
            a.SuppressionRequestedAt = suppressedAt.AddDays(-1);
            a.SuppressionRequestSource = (int)SuppressionRequestSource.Legal;
        });

        await ShouldHaveDeletedAsync(await DeleteAsync(path, departing, departingToken, otherToken), departing);

        var analysis = await ReadAnalysisAsync(analysisId);
        analysis.SuppressedBy.Should().BeNull("the key to users is SET NULL");
        analysis.IsSuppressed.Should().BeTrue("the takedown stays, without the admin who did it");
        analysis.SuppressedAt.Should().Be(suppressedAt);
        analysis.SuppressionReason.Should().Be("Takedown request from the publisher");
        analysis.SuppressionRequestedAt.Should().Be(suppressedAt.AddDays(-1));
        analysis.SuppressionRequestSource.Should().Be((int)SuppressionRequestSource.Legal);

        var status = await ReadStatusAsync(otherToken, analysisId);
        status.GetProperty("isSuppressed").GetBoolean().Should().BeTrue();
        status.GetProperty("suppressedBy").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingTheAdminWhoOverrodeTheCostCap_KeepsTheOverrideApplied(DeletionPath path)
    {
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var (other, otherToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var gameId = await SeedSharedGameAsync();
        var overrideAt = new DateTime(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
        var analysisId = await SeedAnalysisAsync(gameId, createdBy: other, a =>
        {
            a.CostCapUsd = 3m;
            a.CostCapOverrideAt = overrideAt;
            a.CostCapOverrideBy = departing;
            a.CostCapOverrideReason = "Campaign rulebook needs the full extraction";
        });

        await ShouldHaveDeletedAsync(await DeleteAsync(path, departing, departingToken, otherToken), departing);

        var analysis = await ReadAnalysisAsync(analysisId);
        analysis.CostCapOverrideBy.Should().BeNull("the key to users is SET NULL");
        analysis.CostCapOverrideAt.Should().Be(overrideAt, "the override stays, without the admin who did it");
        analysis.CostCapOverrideReason.Should().Be("Campaign rulebook needs the full extraction");
        analysis.CostCapUsd.Should().Be(3m);

        var status = await ReadStatusAsync(otherToken, analysisId);
        status.GetProperty("costCapOverrideApplied").GetBoolean().Should().BeTrue(
            "the override is still applied: the state is read from when it happened, not from who did it");
        status.GetProperty("costCapOverrideBy").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingAUserWithAPrivateGameInTheLibrary_TakesBothAway(DeletionPath path)
    {
        // AddPrivateGame mette il gioco nella libreria del proprietario: ogni utente con un gioco privato ha questa riga.
        var (departing, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var privateGameId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.PrivateGames.Add(new PrivateGameEntity
            {
                Id = privateGameId,
                OwnerId = departing,
                Title = "Il gioco di casa",
                MinPlayers = 2,
                MaxPlayers = 4,
                Source = PrivateGameSource.Manual,
            });
            db.UserLibraryEntries.Add(new UserLibraryEntryEntity
            {
                Id = entryId,
                UserId = departing,
                PrivateGameId = privateGameId,
            });
            return await db.SaveChangesAsync(Ct);
        });

        await ShouldHaveDeletedAsync(await DeleteAsync(path, departing, departingToken, adminToken), departing);

        (await WithDbAsync(db => db.PrivateGames.IgnoreQueryFilters().AnyAsync(g => g.Id == privateGameId, Ct)))
            .Should().BeFalse("the private game goes with its owner");
        (await WithDbAsync(db => db.UserLibraryEntries.IgnoreQueryFilters().AnyAsync(e => e.Id == entryId, Ct)))
            .Should().BeFalse("the library entry goes with its game and its user");
    }

    [Fact]
    public async Task DeletingAPrivateGameRow_TakesItsLibraryEntryAlong()
    {
        // The test above passes because Postgres happens to run the cascade users → user_library_entries before
        // users → private_games: the order of the two triggers, that is of the two keys' creation. Deleting the game
        // row alone shows the key without that luck. With SET NULL the entry would stay without a game, which
        // CK_UserLibraryEntry_GameSource refuses (23514): the only rule the check admits is CASCADE.
        var (owner, _) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var privateGameId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.PrivateGames.Add(new PrivateGameEntity
            {
                Id = privateGameId,
                OwnerId = owner,
                Title = "Il gioco di casa",
                MinPlayers = 2,
                MaxPlayers = 4,
                Source = PrivateGameSource.Manual,
            });
            db.UserLibraryEntries.Add(new UserLibraryEntryEntity { Id = entryId, UserId = owner, PrivateGameId = privateGameId });
            return await db.SaveChangesAsync(Ct);
        });

        await using (var connection = new NpgsqlConnection(_hostFixture.CurrentConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using var delete = new NpgsqlCommand("DELETE FROM private_games WHERE id = @id", connection);
            delete.Parameters.AddWithValue("id", privateGameId);
            var act = async () => await delete.ExecuteNonQueryAsync(Ct);
            await act.Should().NotThrowAsync("a library entry cannot stay without its game");
        }

        (await WithDbAsync(db => db.UserLibraryEntries.IgnoreQueryFilters().AnyAsync(e => e.Id == entryId, Ct)))
            .Should().BeFalse("the entry goes with its game");
    }

    // ---- seeding ----

    private async Task<Guid> SeedSharedGameAsync()
    {
        var id = Guid.NewGuid();
        await WithDbAsync(async db =>
        {
            db.SharedGames.Add(new SharedGameEntity
            {
                Id = id,
                Title = $"Analysis game {id:N}"[..25],
                Description = "Account deletion test game",
                ImageUrl = string.Empty,
                ThumbnailUrl = string.Empty,
                YearPublished = 2024,
                MinPlayers = 2,
                MaxPlayers = 4,
                PlayingTimeMinutes = 60,
                MinAge = 10,
                Status = 1,
                CreatedBy = Guid.NewGuid(),
                CreatedAt = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync(Ct);
        });
        return id;
    }

    /// <remarks>#5515: <paramref name="createdBy"/> è un utente vero, perché mechanic_analyses.created_by ha una chiave
    /// verso users.</remarks>
    private async Task<Guid> SeedAnalysisAsync(Guid sharedGameId, Guid createdBy, Action<MechanicAnalysisEntity> configure)
    {
        var analysis = new MechanicAnalysisEntity
        {
            Id = Guid.NewGuid(),
            SharedGameId = sharedGameId,
            PdfDocumentId = Guid.NewGuid(),
            PromptVersion = "v1",
            Status = (int)MechanicAnalysisStatus.Draft,
            CreatedBy = createdBy,
            CreatedAt = DateTime.UtcNow,
            ModelUsed = "deepseek-chat",
            Provider = "deepseek",
            CostCapUsd = 1m,
        };
        configure(analysis);
        await WithDbAsync(async db =>
        {
            db.MechanicAnalyses.Add(analysis);
            return await db.SaveChangesAsync(Ct);
        });
        return analysis.Id;
    }

    // ---- the deletion ----

    private async Task<HttpResponseMessage> DeleteAsync(
        DeletionPath path, Guid departing, string departingToken, string otherAdminToken) =>
        path == DeletionPath.Self
            ? await SendAsync(departingToken, HttpMethod.Delete, "/api/v1/users/me")
            : await SendAsync(otherAdminToken, HttpMethod.Delete, $"/api/v1/admin/users/{departing}");

    private async Task ShouldHaveDeletedAsync(HttpResponseMessage response, Guid userId)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        if (!response.IsSuccessStatusCode)
        {
            response.IsSuccessStatusCode.Should().BeTrue(
                $"the account must be deletable; the answer was {(int)response.StatusCode} {body}. "
                + $"The users row cannot go because: {await WhyTheUserRowCannotGoAsync(userId)}");
        }

        (await WithDbAsync(db => db.Users.AnyAsync(u => u.Id == userId, Ct))).Should().BeFalse("the account is gone");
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
            await transaction.RollbackAsync(CancellationToken.None);
        }
    }

    // ---- plumbing ----

    private Task<MechanicAnalysisEntity> ReadAnalysisAsync(Guid id) =>
        WithDbAsync(db => db.MechanicAnalyses.AsNoTracking().IgnoreQueryFilters().SingleAsync(a => a.Id == id, Ct));

    private async Task<JsonElement> ReadStatusAsync(string adminToken, Guid analysisId)
    {
        var response = await SendAsync(adminToken, HttpMethod.Get, $"/api/v1/admin/mechanic-analyses/{analysisId}/status");
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"the analysis stays readable for the other admins: {body}");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri)
    {
        var client = _factory.CreateClient();
        return await client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(method, uri, token), Ct);
    }
}
