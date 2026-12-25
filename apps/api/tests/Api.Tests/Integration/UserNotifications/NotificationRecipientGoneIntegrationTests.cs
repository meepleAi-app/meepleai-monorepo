using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.Aggregates;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.BoundedContexts.UserNotifications.Infrastructure.Configuration;
using Api.BoundedContexts.UserNotifications.Infrastructure.Persistence;
using Api.BoundedContexts.UserNotifications.Infrastructure.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserNotifications;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;
using Pgvector.EntityFrameworkCore;
using Xunit;

namespace Api.Tests.Integration.UserNotifications;

/// <summary>La fixture di <see cref="NotificationRecipientGoneIntegrationTests"/>: host per classe, database per test.</summary>
public sealed class NotificationRecipientsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "notif_recipients");

/// <summary>
/// #5515, gruppo F2: <c>notifications.user_id</c> e <c>notification_queue_items.recipient_user_id</c> hanno una chiave
/// <c>CASCADE</c> verso <c>users</c>, e chi scrive salta il destinatario che non è un utente. Qui, su Postgres vero:
/// <list type="bullet">
///   <item>i repository saltano il destinatario senza mandare la riga al database;</item>
///   <item>l'account che se ne va fra il controllo e il salvataggio (la gara) è un destinatario saltato, anche dentro una
///   transazione di chi chiama, che resta usabile; un 23503 su un'altra chiave resta un errore.</item>
/// </list>
/// I job di consegna sono in <c>NotificationQueueJobsRecipientGoneIntegrationTests</c>.
/// </summary>
/// <remarks>
/// La gara si ottiene con un intercettore che cancella l'utente da un'altra connessione subito prima del salvataggio:
/// dopo il controllo del repository, prima della INSERT.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5515")]
public sealed class NotificationRecipientGoneIntegrationTests
    : IClassFixture<NotificationRecipientsHostFixture>, IAsyncLifetime
{
    private readonly NotificationRecipientsHostFixture _fixture;

    public NotificationRecipientGoneIntegrationTests(NotificationRecipientsHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 🔴 BeginTestAsync DEVE precedere ogni uso dell'host (#4050).
    public ValueTask InitializeAsync() => _fixture.BeginTestAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---- i repository: il destinatario che non è un utente non arriva al database ----

    [Fact]
    public async Task AddAndCommit_ARecipientThatIsNotAUser_IsSkippedWithoutASave()
    {
        var saves = new CountsTheSaves();
        await using var db = Context(saves);
        var repository = NotificationRepositoryOn(db);

        var committed = await repository.AddAndCommitAsync(Notification(Guid.NewGuid()), Ct);

        committed.Should().BeFalse("the recipient is not a user: nothing is saved");
        saves.Attempted.Should().Be(0, "the check comes before the save: the key never sees the row");
        db.ChangeTracker.Entries().Should().BeEmpty();
        (await CountAsync("notifications")).Should().Be(0);
    }

    [Fact]
    public async Task AddAsync_ARecipientThatIsNotAUser_StagesNothing_AndTheCallersSaveGoesThrough()
    {
        // AddAsync non salva: lo fa chi chiama (gli avvisi admin, SendManualNotification, la revoca Slack). Senza il
        // controllo, la riga del destinatario che non c'è farebbe fallire anche quella dell'altro.
        await using var db = Context();
        var repository = NotificationRepositoryOn(db);
        var reader = await SeedUserAsync();

        await repository.AddAsync(Notification(Guid.NewGuid()), Ct);
        await repository.AddAsync(Notification(reader), Ct);
        await db.SaveChangesAsync(Ct);

        (await UserIdsInAsync("notifications", "user_id")).Should().Equal(reader);
    }

    [Fact]
    public async Task AddBatch_LeavesOutTheRecipientsThatAreNotUsers_InOneSave()
    {
        var saves = new CountsTheSaves();
        await using var db = Context(saves);
        var repository = NotificationRepositoryOn(db);
        var reader = await SeedUserAsync();

        var persisted = await repository.AddBatchAndCommitAsync(
            [Notification(Guid.NewGuid()), Notification(reader), Notification(Guid.NewGuid())], Ct);

        persisted.Should().Be(1);
        saves.Attempted.Should().Be(1, "the recipients that are not users are left out before the save, not after a refusal");
        (await UserIdsInAsync("notifications", "user_id")).Should().Equal(reader);
    }

    [Fact]
    public async Task QueueRepository_DoesNotQueueADeliveryToARecipientThatIsNotAUser_AndKeepsTeamDeliveries()
    {
        await using var db = Context();
        var queue = QueueRepositoryOn(db);
        var reader = await SeedUserAsync();

        await queue.AddRangeAsync(
            [EmailItem(Guid.NewGuid()), EmailItem(reader), TeamItem()], Ct);
        await queue.AddAsync(EmailItem(Guid.NewGuid()), Ct);
        await db.SaveChangesAsync(Ct);

        (await UserIdsInAsync("notification_queue_items", "recipient_user_id"))
            .Should().BeEquivalentTo(new Guid?[] { reader, null }, "a team delivery has no recipient and stays");
    }

    // ---- la gara: l'account se ne va fra il controllo e il salvataggio ----

    [Fact]
    public async Task AddAndCommit_TheRecipientDeletedDuringTheSave_IsSkipped_AndTheCallersTransactionStaysUsable()
    {
        var departing = await SeedUserAsync();
        var staying = await SeedUserAsync();
        await using var db = Context(new DeletesTheUserBeforeTheFirstSave(_fixture.CurrentConnectionString!, departing));
        var repository = NotificationRepositoryOn(db);

        await using var transaction = await db.Database.BeginTransactionAsync(Ct);

        var skipped = await repository.AddAndCommitAsync(Notification(departing), Ct);

        skipped.Should().BeFalse("the recipient went after the check: the key refused the row, and that is a skip");
        db.ChangeTracker.Entries<NotificationEntity>().Should().BeEmpty("the refused row is detached");

        // Misurato, non dedotto: il salvataggio fallito torna al savepoint che EF apre dentro la transazione di chi
        // chiama, e la transazione resta usabile.
        var saved = await repository.AddAndCommitAsync(Notification(staying), Ct);
        saved.Should().BeTrue();
        await transaction.CommitAsync(Ct);

        (await UserIdsInAsync("notifications", "user_id")).Should().Equal(staying);
    }

    [Fact]
    public async Task AddBatch_ARecipientDeletedDuringTheSave_IsLeftOut_AndTheOthersAreSaved()
    {
        var departing = await SeedUserAsync();
        var staying = await SeedUserAsync();
        await using var db = Context(new DeletesTheUserBeforeTheFirstSave(_fixture.CurrentConnectionString!, departing));
        var repository = NotificationRepositoryOn(db);

        var persisted = await repository.AddBatchAndCommitAsync([Notification(departing), Notification(staying)], Ct);

        persisted.Should().Be(1);
        (await UserIdsInAsync("notifications", "user_id")).Should().Equal(staying);
        db.ChangeTracker.Entries<NotificationEntity>().Where(e => e.State == EntityState.Added).Should().BeEmpty();
    }

    [Fact]
    public async Task AddAndCommit_AForeignKeyOfAnotherTable_StaysAnError()
    {
        // Il salvataggio di AddAndCommitAsync scrive anche ciò che chi chiama ha messo in attesa. Un 23503 su una chiave
        // che non è delle notifiche non è un destinatario saltato: si rilancia.
        await using var db = Context();
        var repository = NotificationRepositoryOn(db);
        var reader = await SeedUserAsync();
        db.Set<SlackConnectionEntity>().Add(new SlackConnectionEntity
        {
            Id = Guid.NewGuid(),
            UserId = Guid.NewGuid(), // nessun utente: la chiave di slack_connections la rifiuta
            SlackUserId = "U-nobody",
            SlackTeamId = "T-nobody",
            SlackTeamName = "Nobody",
            BotAccessToken = "xoxb-nobody",
            DmChannelId = "D-nobody",
            IsActive = true,
            ConnectedAt = DateTime.UtcNow,
        });

        var act = () => repository.AddAndCommitAsync(Notification(reader), Ct);

        var thrown = await act.Should().ThrowAsync<DbUpdateException>();
        thrown.Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.ConstraintName.Should().Be("FK_slack_connections_users_user_id");
    }

    [Fact]
    public async Task Dispatcher_TheRecipientDeletedDuringTheSave_LeavesNoRowAndThrowsNothing()
    {
        // Il dispatcher salva la riga in-app e le consegne nello stesso salvataggio: la chiave che rifiuta può essere
        // l'una o l'altra, e tutte e due sono un destinatario saltato.
        var departing = await SeedUserAsync();
        await using var db = Context(new DeletesTheUserBeforeTheFirstSave(_fixture.CurrentConnectionString!, departing));
        var dispatcher = new NotificationDispatcher(
            NotificationRepositoryOn(db),
            QueueRepositoryOn(db),
            Mock.Of<INotificationPreferencesRepository>(),
            Mock.Of<ISlackConnectionRepository>(),
            Options.Create(new SlackNotificationConfiguration()),
            TimeProvider.System,
            NullLogger<NotificationDispatcher>.Instance);

        var act = () => dispatcher.DispatchAsync(
            new NotificationMessage
            {
                Type = NotificationType.ShareRequestCreated,
                RecipientUserId = departing,
                Payload = new ShareRequestPayload(Guid.NewGuid(), "Mario", "Catan", null),
                SourceEventId = Guid.NewGuid(),
            },
            Ct);

        await act.Should().NotThrowAsync("an outbox retry would only find the recipient gone again");
        (await CountAsync("notifications")).Should().Be(0);
        (await CountAsync("notification_queue_items")).Should().Be(0);
        db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).Should().BeEmpty(
            "nothing may stay staged for a later save of this context");
    }

    // ---- plumbing ----

    private MeepleAiDbContext Context(params IInterceptor[] interceptors)
    {
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseNpgsql(_fixture.CurrentConnectionString, o => o.UseVector())
            .AddInterceptors(interceptors)
            .Options;
        return new MeepleAiDbContext(options, Mock.Of<IMediator>(), Mock.Of<IDomainEventCollector>());
    }

    private static NotificationRepository NotificationRepositoryOn(MeepleAiDbContext db) =>
        new(db, Mock.Of<IDomainEventCollector>(), Mock.Of<IUserNotificationBroadcaster>(),
            NullLogger<NotificationRepository>.Instance);

    private static NotificationQueueRepository QueueRepositoryOn(MeepleAiDbContext db) =>
        new(db, Mock.Of<IDomainEventCollector>(), NullLogger<NotificationQueueRepository>.Instance);

    private static Notification Notification(Guid userId) =>
        new(
            id: Guid.NewGuid(),
            userId: userId,
            type: NotificationType.ShareRequestCreated,
            severity: NotificationSeverity.Info,
            title: "Richiesta di condivisione",
            message: "#5515");

    private static NotificationQueueItem EmailItem(Guid userId, int minutesAgo = 0) =>
        NotificationQueueItem.Create(
            channelType: NotificationChannelType.Email,
            recipientUserId: userId,
            notificationType: NotificationType.ShareRequestCreated,
            payload: new ShareRequestPayload(Guid.NewGuid(), "Mario", "Catan", null),
            createdAt: DateTime.UtcNow.AddMinutes(-minutesAgo));

    private static NotificationQueueItem TeamItem() =>
        NotificationQueueItem.Create(
            channelType: NotificationChannelType.SlackTeam,
            recipientUserId: null,
            notificationType: NotificationType.ShareRequestCreated,
            payload: new ShareRequestPayload(Guid.NewGuid(), "Mario", "Catan", null),
            slackChannelTarget: "https://hooks.slack.com/services/x",
            slackTeamId: "T5515");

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

    private async Task<List<Guid?>> UserIdsInAsync(string table, string column)
    {
        await using var connection = new NpgsqlConnection(_fixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        var sql = (table, column) switch
        {
            ("notifications", "user_id") => "SELECT user_id FROM notifications",
            ("notification_queue_items", "recipient_user_id") => "SELECT recipient_user_id FROM notification_queue_items",
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, "not a column of this test"),
        };
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var ids = new List<Guid?>();
        while (await reader.ReadAsync(Ct))
        {
            ids.Add(reader.IsDBNull(0) ? null : reader.GetGuid(0));
        }

        return ids;
    }

    /// <summary>Conta i salvataggi tentati sul contesto.</summary>
    private sealed class CountsTheSaves : SaveChangesInterceptor
    {
        public int Attempted { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Attempted++;
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>
    /// Cancella un utente da un'altra connessione subito prima del primo salvataggio del contesto: dopo il controllo del
    /// repository, prima della INSERT. È la finestra della gara.
    /// </summary>
    private sealed class DeletesTheUserBeforeTheFirstSave(string connectionString, Guid userId) : SaveChangesInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(cancellationToken);
                await using var command = new NpgsqlCommand("""DELETE FROM users WHERE "Id" = @id""", connection);
                command.Parameters.AddWithValue("id", userId);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            return result;
        }
    }
}
