using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>La fixture di <see cref="GameNightInviteesAreUsersEndpointTests"/>: host per classe, database per test (#4050).</summary>
public sealed class GameNightInviteesAreUsersHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "gn_invitees_users");

/// <summary>
/// #5515, gruppo F1: <c>game_night_rsvps.user_id</c> ha una chiave <c>CASCADE</c> verso <c>users</c>. La risposta di un
/// invitato a una serata se ne va con il suo account, e la serata resta all'organizzatore e agli altri invitati.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Un invitato scelto per id deve essere un utente: <c>POST /game-nights</c> e <c>POST /game-nights/{id}/invite</c>
/// rispondono 422 su <c>InvitedUserIds</c>, nominando ogni id, e non scrivono niente. Senza i validatori la chiave
/// farebbe di un id inventato un 23503, cioè un 500.</item>
/// <item>Le due strade di cancellazione, da sé (<c>DELETE /users/me</c>) e dal pannello admin
/// (<c>DELETE /admin/users/{id}</c>), tolgono la risposta dell'invitato. L'organizzatore rilegge le risposte, salva di
/// nuovo la serata, e non può più invitare per id chi se n'è andato.</item>
/// </list>
/// La classe sta nello shard GamesAdmin, non accanto alle altre cancellazioni dell'account: lo shard KnowledgeBase è
/// vicino al suo <c>TestSessionTimeout</c> (#5609), e qui un solo host serve sia i 422 sia le cancellazioni.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public sealed class GameNightInviteesAreUsersEndpointTests
    : IClassFixture<GameNightInviteesAreUsersHostFixture>, IAsyncLifetime
{
    private readonly GameNightInviteesAreUsersHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public GameNightInviteesAreUsersEndpointTests(GameNightInviteesAreUsersHostFixture hostFixture)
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

    // ---- i validatori ----

    [Fact]
    public async Task Create_WithInviteesWhoAreNotUsers_Returns422NamingEach_AndCreatesNothing()
    {
        var (organizer, token) = await NewUserAsync();
        var (invitee, _) = await NewUserAsync();
        var notAUser = Guid.NewGuid();
        var nightId = Guid.NewGuid();

        // Ripetuto, l'id inventato si nomina una volta. Il vuoto è ciò in cui si serializza un id non impostato: prima
        // di #5515 lo rifiutava il dominio, con un ArgumentException che diventava 400 senza campo.
        using var response = await SendAsync(token, HttpMethod.Post, "/api/v1/game-nights",
            NewNight(nightId, [invitee, notAUser, Guid.Empty, notAUser]));

        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, body);
        ErrorsOf(body, "InvitedUserIds").Should().Equal(
            [$"Invited user {notAUser} does not exist"],
            "the invitee who is no user is named once, and the one who is a user is not: {0}", body);
        ErrorsOf(body, "InvitedUserIds[2]").Should().Equal(["Invited user ID must not be empty"], body);

        (await WithDbAsync(db => db.GameNightEvents.AnyAsync(e => e.Id == nightId || e.OrganizerId == organizer, Ct)))
            .Should().BeFalse("a refused creation saves nothing");
        (await RsvpUserIdsAsync(nightId)).Should().BeEmpty();
    }

    [Fact]
    public async Task Create_WithInviteesWhoAreUsers_PreInvitesThem()
    {
        // Il controllo nell'altra direzione: invitati che sono utenti passano, e ciascuno ha la sua risposta.
        var (_, token) = await NewUserAsync();
        var (first, _) = await NewUserAsync();
        var (second, _) = await NewUserAsync();

        var nightId = await CreateNightAsync(token, first, second);

        (await RsvpUserIdsAsync(nightId)).Should().BeEquivalentTo([first, second]);
    }

    [Fact]
    public async Task Invite_WithAnInviteeWhoIsNotAUser_Returns422NamingIt_AndAddsNobody()
    {
        var (_, token) = await NewUserAsync();
        var (invitee, _) = await NewUserAsync();
        var nightId = await CreateNightAsync(token);
        await PublishAsync(token, nightId);
        var notAUser = Guid.NewGuid();

        using var response = await SendAsync(token, HttpMethod.Post, $"/api/v1/game-nights/{nightId}/invite",
            new { userIds = new[] { invitee, notAUser } });

        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, body);
        ErrorsOf(body, "InvitedUserIds").Should().Equal([$"Invited user {notAUser} does not exist"], body);
        (await RsvpUserIdsAsync(nightId)).Should().BeEmpty("the invitee who is a user is not added either");
    }

    [Fact]
    public async Task Invite_WithAnInviteeWhoIsAUser_AddsThem()
    {
        var (_, token) = await NewUserAsync();
        var (invitee, _) = await NewUserAsync();
        var nightId = await CreateNightAsync(token);
        await PublishAsync(token, nightId);

        using var response = await SendAsync(token, HttpMethod.Post, $"/api/v1/game-nights/{nightId}/invite",
            new { userIds = new[] { invitee } });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
        (await RsvpUserIdsAsync(nightId)).Should().Equal(invitee);
    }

    // ---- la cancellazione ----

    public enum DeletionPath
    {
        Self,
        FromTheAdminPanel,
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingAnInvitee_TakesTheirAnswerAway_AndTheNightStaysToTheOthers(DeletionPath path)
    {
        var (_, organizerToken) = await NewUserAsync();
        var (departing, departingToken) = await NewUserAsync();
        var (staying, _) = await NewUserAsync();
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        var nightId = await CreateNightAsync(organizerToken, departing, staying);
        await PublishAsync(organizerToken, nightId);

        // Una risposta data, non solo un invito in sospeso.
        using (var answer = await SendAsync(departingToken, HttpMethod.Post, $"/api/v1/game-nights/{nightId}/rsvp",
                   new { response = "Accepted" }))
        {
            answer.StatusCode.Should().Be(HttpStatusCode.NoContent, await answer.Content.ReadAsStringAsync(Ct));
        }

        await ShouldHaveDeletedAsync(path, departing, departingToken, adminToken);

        (await RsvpUserIdsAsync(nightId)).Should().Equal([staying], "the departing invitee's answer goes with the account");
        (await WithDbAsync(db => db.GameNightEvents.AsNoTracking().Where(e => e.Id == nightId)
                .Select(e => e.Status).SingleOrDefaultAsync(Ct)))
            .Should().Be("Published", "the night stays to the organizer and the other invitees");

        // L'organizzatore rilegge le risposte...
        using (var rsvps = await SendAsync(organizerToken, HttpMethod.Get, $"/api/v1/game-nights/{nightId}/rsvps"))
        {
            var body = await rsvps.Content.ReadAsStringAsync(Ct);
            rsvps.StatusCode.Should().Be(HttpStatusCode.OK, body);
            JsonNode.Parse(body)!.AsArray().Select(r => (Guid)r!["userId"]!).Should().Equal([staying], body);
        }

        // ...salva di nuovo la serata, e le risposte che restano non cambiano...
        using (var update = await SendAsync(organizerToken, HttpMethod.Put, $"/api/v1/game-nights/{nightId}",
                   new { title = "Serata rinominata", scheduledAt = DateTimeOffset.UtcNow.AddDays(4) }))
        {
            update.StatusCode.Should().Be(HttpStatusCode.NoContent, await update.Content.ReadAsStringAsync(Ct));
        }

        (await RsvpUserIdsAsync(nightId)).Should().Equal([staying]);

        // ...e non può più invitare per id chi se n'è andato: 422, non il 500 della chiave.
        using var reinvite = await SendAsync(organizerToken, HttpMethod.Post, $"/api/v1/game-nights/{nightId}/invite",
            new { userIds = new[] { departing } });
        var reinviteBody = await reinvite.Content.ReadAsStringAsync(Ct);
        reinvite.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, reinviteBody);
        ErrorsOf(reinviteBody, "InvitedUserIds").Should().Equal([$"Invited user {departing} does not exist"], reinviteBody);
    }

    // ---- la serata ----

    private static object NewNight(Guid id, Guid[] invitedUserIds) => new
    {
        id,
        title = "Serata di prova",
        scheduledAt = DateTimeOffset.UtcNow.AddDays(3),
        invitedUserIds,
    };

    private async Task<Guid> CreateNightAsync(string token, params Guid[] invitedUserIds)
    {
        var id = Guid.NewGuid();
        using var response = await SendAsync(token, HttpMethod.Post, "/api/v1/game-nights", NewNight(id, invitedUserIds));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        (await response.Content.ReadFromJsonAsync<Guid>(Ct)).Should().Be(id);
        return id;
    }

    private async Task PublishAsync(string token, Guid nightId)
    {
        using var response = await SendAsync(token, HttpMethod.Post, $"/api/v1/game-nights/{nightId}/publish", new { });
        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private Task<List<Guid>> RsvpUserIdsAsync(Guid nightId) =>
        WithDbAsync(db => db.GameNightRsvps.AsNoTracking()
            .Where(r => r.EventId == nightId)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.UserId)
            .Select(r => r.UserId)
            .ToListAsync(Ct));

    // A field the 422 does not name has no messages: the assertion that expects some then says so, with the body.
    private static List<string> ErrorsOf(string body, string field) =>
        JsonNode.Parse(body)?["errors"]?[field]?.AsArray().Select(m => (string)m!).ToList() ?? [];

    // ---- la cancellazione ----

    private async Task ShouldHaveDeletedAsync(DeletionPath path, Guid departing, string departingToken, string adminToken)
    {
        using var response = path == DeletionPath.Self
            ? await SendAsync(departingToken, HttpMethod.Delete, "/api/v1/users/me")
            : await SendAsync(adminToken, HttpMethod.Delete, $"/api/v1/admin/users/{departing}");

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

    // ---- plumbing ----

    private Task<(Guid UserId, string RawToken)> NewUserAsync() =>
        WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));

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

    private async Task<HttpResponseMessage> SendAsync<TBody>(string token, HttpMethod method, string uri, TBody body)
    {
        var client = _factory.CreateClient();
        return await client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(method, uri, token, body), Ct);
    }
}
