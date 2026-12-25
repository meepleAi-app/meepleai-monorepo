using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Api.BoundedContexts.UserNotifications.Domain.Aggregates;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.BoundedContexts.UserNotifications.Infrastructure.Slack;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.UserNotifications;

/// <summary>
/// La fixture di <see cref="AccountDeletionNotificationsAndSlackIntegrationTests"/>: host per classe, database per test,
/// con Slack finto dietro il client che la revoca usa (<see cref="SlackTokenRevoker.HttpClientName"/>).
/// </summary>
/// <remarks>
/// Il doppio vive quanto la classe: registra i token di tutti i test, e i test lo leggono per i token loro, che sono unici.
/// </remarks>
public sealed class AccountDeletionSlackHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "delete_slack")
{
    public ConcurrentQueue<string> RevokedTokens { get; } = new();

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddHttpClient(SlackTokenRevoker.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new RecordsTheRevocations(RevokedTokens))));

    /// <summary>Slack finto per <c>auth.revoke</c>: registra il token del form e risponde ok.</summary>
    private sealed class RecordsTheRevocations(ConcurrentQueue<string> revoked) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/auth.revoke" && request.Content is not null)
            {
                var form = await request.Content.ReadAsStringAsync(cancellationToken);
                var token = form.Split('&')
                    .Select(pair => pair.Split('=', 2))
                    .Where(pair => pair.Length == 2 && pair[0] == "token")
                    .Select(pair => Uri.UnescapeDataString(pair[1]))
                    .SingleOrDefault();
                if (token is not null)
                {
                    revoked.Enqueue(token);
                }
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok":true,"revoked":true}""", Encoding.UTF8, "application/json"),
            };
        }
    }
}

/// <summary>
/// #5515, gruppo F2: la cancellazione di un account, da tutte e due le strade (<c>DELETE /users/me</c> e
/// <c>DELETE /admin/users/{id}</c>), porta via le sue notifiche e le sue consegne in coda (le chiavi <c>CASCADE</c>) e
/// chiede a Slack di revocare i suoi token bot, dopo il commit. Se la cancellazione non va a buon fine, le righe restano
/// e la revoca non parte.
/// </summary>
/// <remarks>
/// La cancellazione si fa fallire con un trigger che rifiuta la DELETE della riga dell'utente, come in
/// <c>AccountDeletionForeignKeysEndpointTests</c>: è l'ultimo passo, quindi tutto il resto è già successo.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionNotificationsAndSlackIntegrationTests
    : IClassFixture<AccountDeletionSlackHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionSlackHostFixture _fixture;

    public AccountDeletionNotificationsAndSlackIntegrationTests(AccountDeletionSlackHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 🔴 BeginTestAsync DEVE precedere ogni uso dell'host (#4050).
    public ValueTask InitializeAsync() => _fixture.BeginTestAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task DeletingOnesOwnAccount_TakesItsNotificationsAndDeliveries_AndRevokesItsSlackTokenAfterTheCommit()
    {
        var world = await SeedWorldAsync();

        var response = await SendAsync(world.DepartingToken, HttpMethod.Delete, "/api/v1/users/me");

        await ShouldHaveGoneAsync(response, world);
    }

    [Fact]
    public async Task AnAdminDeletingTheAccount_TakesItsNotificationsAndDeliveries_AndRevokesItsSlackTokenAfterTheCommit()
    {
        var world = await SeedWorldAsync();
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));

        var response = await SendAsync(adminToken, HttpMethod.Delete, $"/api/v1/admin/users/{world.DepartingId}");

        await ShouldHaveGoneAsync(response, world);
    }

    [Fact]
    public async Task DeletingOnesOwnAccount_WhenTheUserRowIsRefused_KeepsTheRows_AndDoesNotRevoke()
    {
        // Da qui non c'era una transazione: ogni passo faceva commit da solo, e una revoca chiesta «dopo il commit»
        // sarebbe partita subito, prima della riga dell'utente.
        var world = await SeedWorldAsync();
        await RefuseTheDeletionOfTheUserRowAsync(world.DepartingId);

        var response = await SendAsync(world.DepartingToken, HttpMethod.Delete, "/api/v1/users/me");

        await ShouldHaveStayedAsync(response, world);
    }

    [Fact]
    public async Task AnAdminDeletion_WhenTheUserRowIsRefused_KeepsTheRows_AndDoesNotRevoke()
    {
        var world = await SeedWorldAsync();
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        await RefuseTheDeletionOfTheUserRowAsync(world.DepartingId);

        var response = await SendAsync(adminToken, HttpMethod.Delete, $"/api/v1/admin/users/{world.DepartingId}");

        await ShouldHaveStayedAsync(response, world);
    }

    // ---- the world ----

    private sealed record World(Guid DepartingId, string DepartingToken, Guid OtherId);

    private async Task<World> SeedWorldAsync()
    {
        var (departingId, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (otherId, _) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));

        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var notifications = services.GetRequiredService<INotificationRepository>();
        var queue = services.GetRequiredService<INotificationQueueRepository>();
        var slack = services.GetRequiredService<ISlackConnectionRepository>();

        await notifications.AddAsync(Notification(departingId), Ct);
        await notifications.AddAsync(Notification(departingId), Ct);
        await notifications.AddAsync(Notification(otherId), Ct);
        await queue.AddRangeAsync(
        [
            Delivery(NotificationChannelType.Email, departingId),
            Delivery(NotificationChannelType.SlackUser, departingId),
            Delivery(NotificationChannelType.Email, otherId),
            Delivery(NotificationChannelType.SlackTeam, recipient: null),
        ], Ct);
        await slack.AddAsync(Connection(departingId), Ct);
        await slack.AddAsync(Connection(otherId), Ct);
        await services.GetRequiredService<MeepleAiDbContext>().SaveChangesAsync(Ct);

        return new World(departingId, departingToken, otherId);
    }

    private static Notification Notification(Guid userId) =>
        new(
            id: Guid.NewGuid(),
            userId: userId,
            type: NotificationType.ShareRequestCreated,
            severity: NotificationSeverity.Info,
            title: "Richiesta di condivisione",
            message: "#5515");

    private static NotificationQueueItem Delivery(NotificationChannelType channel, Guid? recipient) =>
        NotificationQueueItem.Create(
            channelType: channel,
            recipientUserId: recipient,
            notificationType: NotificationType.ShareRequestCreated,
            payload: new ShareRequestPayload(Guid.NewGuid(), "Mario", "Catan", null),
            slackChannelTarget: channel == NotificationChannelType.Email ? null : "D5515",
            slackTeamId: channel == NotificationChannelType.Email ? null : "T5515");

    private static SlackConnection Connection(Guid userId) =>
        SlackConnection.Create(userId, $"U{userId:N}"[..20], "T5515", "Serata", TokenOf(userId), $"D{userId:N}"[..20]);

    private static string TokenOf(Guid userId) => $"xoxb-{userId:N}";

    // ---- outcomes ----

    private async Task ShouldHaveGoneAsync(HttpResponseMessage response, World world)
    {
        response.IsSuccessStatusCode.Should().BeTrue(
            $"the account must be deletable; the answer was {(int)response.StatusCode} "
            + await response.Content.ReadAsStringAsync(Ct));

        (await CountAsync("notifications", "user_id", world.DepartingId)).Should().Be(0, "its notifications go with it");
        (await CountAsync("notification_queue_items", "recipient_user_id", world.DepartingId))
            .Should().Be(0, "its queued deliveries go with it");
        (await CountAsync("notifications", "user_id", world.OtherId)).Should().Be(1, "the other user's stay");
        (await CountAsync("notification_queue_items", "recipient_user_id", world.OtherId)).Should().Be(1);
        (await CountTeamDeliveriesAsync()).Should().Be(1, "a team delivery has no recipient and stays");

        // La revoca parte dentro il commit (IAfterCommitWork), quindi prima della risposta.
        _fixture.RevokedTokens.Should().ContainSingle(t => t == TokenOf(world.DepartingId),
            "the departing user's bot token is revoked once, after the commit");
        _fixture.RevokedTokens.Should().NotContain(TokenOf(world.OtherId));
    }

    private async Task ShouldHaveStayedAsync(HttpResponseMessage response, World world)
    {
        response.IsSuccessStatusCode.Should().BeFalse(
            "the users row was refused: " + await response.Content.ReadAsStringAsync(Ct));

        (await CountAsync("users", "\"Id\"", world.DepartingId)).Should().Be(1, "the deletion rolled back");
        (await CountAsync("notifications", "user_id", world.DepartingId)).Should().Be(2);
        (await CountAsync("notification_queue_items", "recipient_user_id", world.DepartingId)).Should().Be(2);
        _fixture.RevokedTokens.Should().NotContain(TokenOf(world.DepartingId),
            "the revocation waits for a commit that did not come: the connection is still there, and so is the token");
    }

    // ---- plumbing ----

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri)
    {
        var client = _fixture.Factory.CreateClient();
        return await client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(method, uri, token), Ct);
    }

    private async Task<long> CountAsync(string table, string column, Guid id)
    {
        await using var connection = new NpgsqlConnection(_fixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        var sql = (table, column) switch
        {
            ("notifications", "user_id") => "SELECT count(*) FROM notifications WHERE user_id = @id",
            ("notification_queue_items", "recipient_user_id") =>
                "SELECT count(*) FROM notification_queue_items WHERE recipient_user_id = @id",
            ("users", "\"Id\"") => "SELECT count(*) FROM users WHERE \"Id\" = @id",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "not a column of this test"),
        };
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", id);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task<long> CountTeamDeliveriesAsync()
    {
        await using var connection = new NpgsqlConnection(_fixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM notification_queue_items WHERE recipient_user_id IS NULL", connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task RefuseTheDeletionOfTheUserRowAsync(Guid userId)
    {
        const string trigger = """
            CREATE TABLE refused_user_deletes_5515 (id uuid PRIMARY KEY);
            CREATE FUNCTION refuse_user_delete_5515() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM refused_user_deletes_5515 r WHERE r.id = OLD."Id") THEN
                    RAISE EXCEPTION 'the test refuses the delete of this user (#5515)';
                END IF;
                RETURN OLD;
            END $$;
            CREATE TRIGGER refuse_user_delete_5515 BEFORE DELETE ON users
                FOR EACH ROW EXECUTE FUNCTION refuse_user_delete_5515();
            """;
        await using var connection = new NpgsqlConnection(_fixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using (var create = new NpgsqlCommand(trigger, connection))
        {
            await create.ExecuteNonQueryAsync(Ct);
        }

        await using var refuse = new NpgsqlCommand("INSERT INTO refused_user_deletes_5515 (id) VALUES (@id)", connection);
        refuse.Parameters.AddWithValue("id", userId);
        await refuse.ExecuteNonQueryAsync(Ct);
    }
}
