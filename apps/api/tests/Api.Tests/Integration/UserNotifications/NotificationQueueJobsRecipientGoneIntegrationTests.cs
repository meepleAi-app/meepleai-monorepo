using System.Net;
using System.Text;
using Api.BoundedContexts.UserNotifications.Domain.Aggregates;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.BoundedContexts.UserNotifications.Infrastructure.Email;
using Api.BoundedContexts.UserNotifications.Infrastructure.Scheduling;
using Api.BoundedContexts.UserNotifications.Infrastructure.Slack;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Quartz;
using Xunit;

namespace Api.Tests.Integration.UserNotifications;

/// <summary>La fixture di <see cref="NotificationQueueJobsRecipientGoneIntegrationTests"/>: host per classe, database per test.</summary>
public sealed class NotificationJobsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "notif_jobs");

/// <summary>
/// #5515, gruppo F2: con la chiave <c>CASCADE</c> di <c>notification_queue_items.recipient_user_id</c> una consegna in
/// coda sparisce con l'account, anche a metà del giro di un job. I job di consegna, email e Slack, saltano quella consegna
/// e vanno avanti con le altre: l'aggiornamento della riga sparita non trova nulla (<c>DbUpdateConcurrencyException</c>),
/// e il salvataggio fallito non resta nel tracker a far fallire quelli dopo.
/// </summary>
/// <remarks>
/// L'account si cancella, da un'altra connessione, mentre il canale finto riceve la consegna: dopo che il job l'ha
/// segnata «in lavorazione», prima che la segni «inviata».
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5515")]
public sealed class NotificationQueueJobsRecipientGoneIntegrationTests
    : IClassFixture<NotificationJobsHostFixture>, IAsyncLifetime
{
    private readonly NotificationJobsHostFixture _fixture;

    public NotificationQueueJobsRecipientGoneIntegrationTests(NotificationJobsHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 🔴 BeginTestAsync DEVE precedere ogni uso dell'host (#4050).
    public ValueTask InitializeAsync() => _fixture.BeginTestAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task EmailJob_ADeliveryGoneMidRun_IsSkipped_AndTheNextOnesAreSent()
    {
        var first = await SeedUserAsync();
        var second = await SeedUserAsync();
        var third = await SeedUserAsync();
        await QueueAsync(EmailItem(first, minutesAgo: 3), EmailItem(second, minutesAgo: 2), EmailItem(third, minutesAgo: 1));

        var sentTo = new List<string>();
        var email = new Mock<IEmailService>();
        email.Setup(e => e.SendRawEmailAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, string, CancellationToken>(async (to, _, _, _) =>
            {
                sentTo.Add(to);
                if (to == EmailOf(first))
                {
                    // L'account se ne va mentre la sua email parte: la cascata toglie la consegna, e il suo
                    // aggiornamento a «inviata» non trova la riga.
                    await DeleteUserAsync(first);
                }
            });

        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var job = new EmailNotificationProcessorJob(
            services.GetRequiredService<INotificationQueueRepository>(),
            services.GetRequiredService<EmailMessageBuilderFactory>(),
            email.Object,
            services.GetRequiredService<MeepleAiDbContext>(),
            NullLogger<EmailNotificationProcessorJob>.Instance);
        var context = JobContext();

        await job.Execute(context.Object);

        sentTo.Should().Equal(EmailOf(first), EmailOf(second), EmailOf(third));
        ResultValue(context.Object, "Gone").Should().Be(1);
        ResultValue(context.Object, "Failed").Should().Be(0, "a delivery that left the queue is not a failure to retry");
        ResultValue(context.Object, "Sent").Should().Be(2);
        (await StatusesAsync()).Should().BeEquivalentTo(new Dictionary<Guid, string>
        {
            [second] = "sent",
            [third] = "sent",
        });
    }

    [Fact]
    public async Task SlackJob_ADeliveryGoneMidRun_IsSkipped_AndTheNextOnesAreSent()
    {
        var first = await SeedUserAsync();
        var second = await SeedUserAsync();
        var third = await SeedUserAsync();
        await ConnectSlackAsync(first, second, third);
        await QueueAsync(DmItem(first, minutesAgo: 3), DmItem(second, minutesAgo: 2), DmItem(third, minutesAgo: 1));

        var slack = new SlackDouble(async token =>
        {
            if (token == TokenOf(first))
            {
                await DeleteUserAsync(first);
            }

            return """{"ok":true}""";
        });

        var context = await RunSlackJobAsync(slack);

        slack.Tokens.Should().Equal(TokenOf(first), TokenOf(second), TokenOf(third));
        ResultValue(context, "Gone").Should().Be(1);
        ResultValue(context, "Failed").Should().Be(0);
        ResultValue(context, "Sent").Should().Be(2);
        (await StatusesAsync()).Should().BeEquivalentTo(new Dictionary<Guid, string>
        {
            [second] = "sent",
            [third] = "sent",
        });
    }

    [Fact]
    public async Task SlackJob_ATokenRevocationWhoseSaveFails_DoesNotHoldBackTheNextDeliveries()
    {
        // Slack risponde token_revoked e intanto l'account se ne va: il salvataggio della revoca (consegna in dead letter,
        // collegamento disattivato, notifica in-app) fallisce. Prima, ciò che non aveva scritto restava nel tracker, e
        // il salvataggio delle consegne seguenti lo riprovava, fallendo con lui.
        var first = await SeedUserAsync();
        var second = await SeedUserAsync();
        await ConnectSlackAsync(first, second);
        await QueueAsync(DmItem(first, minutesAgo: 2), DmItem(second, minutesAgo: 1));

        var slack = new SlackDouble(async token =>
        {
            if (token == TokenOf(first))
            {
                await DeleteUserAsync(first);
                return """{"ok":false,"error":"token_revoked"}""";
            }

            return """{"ok":true}""";
        });

        var context = await RunSlackJobAsync(slack);

        slack.Tokens.Should().Equal(TokenOf(first), TokenOf(second));
        ResultValue(context, "Sent").Should().Be(1);
        (await StatusesAsync()).Should().BeEquivalentTo(new Dictionary<Guid, string> { [second] = "sent" });
        (await CountAsync("notifications")).Should().Be(0,
            "the revocation notice was for an account that is gone: the repository skips it");
    }

    // ---- plumbing ----

    private static NotificationQueueItem EmailItem(Guid userId, int minutesAgo = 0) =>
        NotificationQueueItem.Create(
            channelType: NotificationChannelType.Email,
            recipientUserId: userId,
            notificationType: NotificationType.ShareRequestCreated,
            payload: new ShareRequestPayload(Guid.NewGuid(), "Mario", "Catan", null),
            createdAt: DateTime.UtcNow.AddMinutes(-minutesAgo));

    private static string EmailOf(Guid userId) => $"user-{userId:N}@test.local";

    private async Task<Guid> SeedUserAsync()
    {
        var id = Guid.NewGuid();
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.Set<UserEntity>().Add(new UserEntity { Id = id, Email = EmailOf(id), DisplayName = "Utente" });
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private async Task<long> CountAsync(string table)
    {
        await using var connection = new NpgsqlConnection(_fixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        var sql = table switch
        {
            "notifications" => "SELECT count(*) FROM notifications",
            "notification_queue_items" => "SELECT count(*) FROM notification_queue_items",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "not a table of this test"),
        };
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static NotificationQueueItem DmItem(Guid userId, int minutesAgo) =>
        NotificationQueueItem.Create(
            channelType: NotificationChannelType.SlackUser,
            recipientUserId: userId,
            notificationType: NotificationType.ShareRequestCreated,
            payload: new ShareRequestPayload(Guid.NewGuid(), "Mario", "Catan", null),
            slackChannelTarget: $"D{userId:N}"[..20],
            slackTeamId: "T5515",
            createdAt: DateTime.UtcNow.AddMinutes(-minutesAgo));

    private static string TokenOf(Guid userId) => $"xoxb-{userId:N}";

    private async Task QueueAsync(params NotificationQueueItem[] items)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<INotificationQueueRepository>().AddRangeAsync(items, Ct);
        await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().SaveChangesAsync(Ct);
    }

    private async Task ConnectSlackAsync(params Guid[] userIds)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var connections = scope.ServiceProvider.GetRequiredService<ISlackConnectionRepository>();
        foreach (var userId in userIds)
        {
            await connections.AddAsync(
                SlackConnection.Create(userId, $"U{userId:N}"[..20], "T5515", "Serata", TokenOf(userId), $"D{userId:N}"[..20]),
                Ct);
        }

        await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().SaveChangesAsync(Ct);
    }

    private async Task<IJobExecutionContext> RunSlackJobAsync(SlackDouble slack)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var job = new SlackNotificationProcessorJob(
            services.GetRequiredService<INotificationQueueRepository>(),
            services.GetRequiredService<ISlackConnectionRepository>(),
            services.GetRequiredService<INotificationRepository>(),
            new SingleClientFactory(slack),
            services.GetRequiredService<SlackMessageBuilderFactory>(),
            services.GetRequiredService<MeepleAiDbContext>(),
            NullLogger<SlackNotificationProcessorJob>.Instance);
        var context = JobContext();

        await job.Execute(context.Object);

        return context.Object;
    }

    private static Mock<IJobExecutionContext> JobContext()
    {
        var context = new Mock<IJobExecutionContext>();
        context.SetupGet(c => c.CancellationToken).Returns(Ct);
        context.SetupProperty(c => c.Result);
        return context;
    }

    private static int ResultValue(IJobExecutionContext context, string name)
    {
        var result = context.Result ?? throw new InvalidOperationException("the job set no result");
        var property = result.GetType().GetProperty(name)
            ?? throw new InvalidOperationException($"the job result has no {name}: {result}");
        return (int)property.GetValue(result)!;
    }

    private async Task DeleteUserAsync(Guid userId)
    {
        await using var connection = new NpgsqlConnection(_fixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""DELETE FROM users WHERE "Id" = @id""", connection);
        command.Parameters.AddWithValue("id", userId);
        (await command.ExecuteNonQueryAsync(Ct)).Should().Be(1, "the test deletes a user it seeded");
    }

    private async Task<Dictionary<Guid, string>> StatusesAsync()
    {
        await using var connection = new NpgsqlConnection(_fixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT recipient_user_id, status FROM notification_queue_items", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var statuses = new Dictionary<Guid, string>();
        while (await reader.ReadAsync(Ct))
        {
            statuses[reader.GetGuid(0)] = reader.GetString(1);
        }

        return statuses;
    }

    /// <summary>Slack finto: risponde a chat.postMessage con ciò che decide il test, e registra i token usati.</summary>
    private sealed class SlackDouble(Func<string, Task<string>> answer) : HttpMessageHandler
    {
        public List<string> Tokens { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = request.Headers.Authorization?.Parameter ?? string.Empty;
            Tokens.Add(token);
            var body = await answer(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
