using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.Aggregates;
using Api.BoundedContexts.UserNotifications.Domain.Repositories;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.BoundedContexts.UserNotifications.Infrastructure.Configuration;
using Api.BoundedContexts.UserNotifications.Infrastructure.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.UserNotifications.Infrastructure.Services;

[Trait("Category", "Unit")]
[Trait("BoundedContext", "UserNotifications")]
public class NotificationDispatcherTests
{
    private readonly Mock<INotificationRepository> _notificationRepoMock = new();
    private readonly Mock<INotificationQueueRepository> _queueRepoMock = new();
    private readonly Mock<INotificationPreferencesRepository> _prefsRepoMock = new();
    private readonly Mock<ISlackConnectionRepository> _slackConnRepoMock = new();
    private readonly Mock<ILogger<NotificationDispatcher>> _loggerMock = new();
    private readonly SlackNotificationConfiguration _slackConfig = new();

    // Fixed default (midnight UTC) so existing tests — which never configure quiet hours — are
    // deterministic and unaffected. Quiet-hours tests advance it via SetUtcNow(...) (FakeTimeProvider
    // forbids moving backwards, so anchor at 00:00 to let every test set a same-day time forward).
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 1, 15, 0, 0, 0, TimeSpan.Zero));

    public NotificationDispatcherTests()
    {
        // Default to the "won the race" path so existing happy-path tests don't have
        // to opt in; tests that exercise the lost-race / dedup branch override this
        // with .ReturnsAsync(false). Mirrors LedgerTrackingServiceTests's default.
        // Lives here (not in CreateSut) so per-test Setup overrides win — Moq applies
        // the last matching Setup, and xUnit instantiates this class per test.
        _notificationRepoMock
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
    }

    private NotificationDispatcher CreateSut()
    {
        return new NotificationDispatcher(
            _notificationRepoMock.Object,
            _queueRepoMock.Object,
            _prefsRepoMock.Object,
            _slackConnRepoMock.Object,
            Options.Create(_slackConfig),
            _timeProvider,
            _loggerMock.Object);
    }

    private static NotificationMessage CreateMessage(
        NotificationType? type = null,
        Guid? recipientUserId = null,
        INotificationPayload? payload = null)
    {
        return new NotificationMessage
        {
            Type = type ?? NotificationType.ShareRequestCreated,
            RecipientUserId = recipientUserId ?? Guid.NewGuid(),
            Payload = payload ?? new ShareRequestPayload(Guid.NewGuid(), "TestUser", "TestGame", null),
            DeepLinkPath = "/test/path"
        };
    }

    [Fact]
    public async Task DispatchAsync_AlwaysCreatesInAppNotification()
    {
        // Arrange
        var message = CreateMessage();
        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert
        _notificationRepoMock.Verify(
            r => r.AddAndCommitAsync(It.Is<Notification>(n =>
                n.UserId == message.RecipientUserId &&
                n.Type == message.Type &&
                n.Link == "/test/path"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_RecipientIsNotAUser_QueuesNothingAndCreatesNothing()
    {
        // #5515: notifications.user_id e notification_queue_items.recipient_user_id hanno una chiave CASCADE verso users,
        // e il destinatario arriva da un evento salvato prima. Un account che non c'è più si salta prima di tutto: niente
        // riga in-app, niente consegne in coda, nemmeno la lettura delle preferenze.
        var message = CreateMessage();
        _notificationRepoMock
            .Setup(r => r.IsRecipientGoneAsync(message.RecipientUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        await CreateSut().DispatchAsync(message);

        _notificationRepoMock.Verify(
            r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()), Times.Never);
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(It.IsAny<IEnumerable<NotificationQueueItem>>(), It.IsAny<CancellationToken>()), Times.Never);
        _prefsRepoMock.Verify(
            r => r.GetByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _slackConnRepoMock.Verify(
            r => r.GetActiveByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DispatchAsync_WithEmailEnabled_CreatesEmailQueueItem()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var message = CreateMessage(
            type: NotificationType.ShareRequestCreated,
            recipientUserId: userId);

        var prefs = new NotificationPreferences(userId);
        _prefsRepoMock.Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(prefs);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — email is enabled by default for ShareRequestCreated (not in the explicit list, defaults to true)
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(
                It.Is<IEnumerable<NotificationQueueItem>>(items =>
                    items.Any(i => i.ChannelType == NotificationChannelType.Email)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_WithActiveSlackConnection_CreatesSlackUserQueueItem()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var message = CreateMessage(
            type: NotificationType.ShareRequestCreated,
            recipientUserId: userId);

        var prefs = new NotificationPreferences(userId);
        _prefsRepoMock.Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(prefs);

        var slackConnection = SlackConnection.Create(
            userId, "U01ABC", "T01ABC", "TestWorkspace", "xoxb-token", "D01ABC");
        _slackConnRepoMock.Setup(r => r.GetActiveByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(slackConnection);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(
                It.Is<IEnumerable<NotificationQueueItem>>(items =>
                    items.Any(i =>
                        i.ChannelType == NotificationChannelType.SlackUser &&
                        i.SlackChannelTarget == "D01ABC" &&
                        i.SlackTeamId == "T01ABC")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ADR-076 / #2995 quiet hours: email + Slack DM suppressed while active; in-app always kept.
    [Fact]
    public async Task DispatchAsync_QuietHoursActive_SuppressesEmailAndSlackDm_ButKeepsInApp()
    {
        // Arrange — cross-midnight window 22:00 -> 08:00, clock at 23:00 UTC (inside).
        var userId = Guid.NewGuid();
        var message = CreateMessage(type: NotificationType.ShareRequestCreated, recipientUserId: userId);

        var prefs = new NotificationPreferences(userId);
        prefs.UpdateQuietHours("UTC", new TimeOnly(22, 0), new TimeOnly(8, 0));
        _prefsRepoMock.Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(prefs);

        var slackConnection = SlackConnection.Create(
            userId, "U01ABC", "T01ABC", "TestWorkspace", "xoxb-token", "D01ABC");
        _slackConnRepoMock.Setup(r => r.GetActiveByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(slackConnection);

        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 1, 15, 23, 0, 0, TimeSpan.Zero));
        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — in-app notification is still created...
        _notificationRepoMock.Verify(
            r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()),
            Times.Once);

        // ...but no channel queue items are enqueued (email + Slack DM both suppressed, no team channels).
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(It.IsAny<IEnumerable<NotificationQueueItem>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task DispatchAsync_QuietHoursInactive_EnqueuesEmailAndSlackDm()
    {
        // Arrange — same window, clock at noon UTC (outside 22:00 -> 08:00).
        var userId = Guid.NewGuid();
        var message = CreateMessage(type: NotificationType.ShareRequestCreated, recipientUserId: userId);

        var prefs = new NotificationPreferences(userId);
        prefs.UpdateQuietHours("UTC", new TimeOnly(22, 0), new TimeOnly(8, 0));
        _prefsRepoMock.Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(prefs);

        var slackConnection = SlackConnection.Create(
            userId, "U01ABC", "T01ABC", "TestWorkspace", "xoxb-token", "D01ABC");
        _slackConnRepoMock.Setup(r => r.GetActiveByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(slackConnection);

        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));
        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — both email and Slack DM items are enqueued outside quiet hours.
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(
                It.Is<IEnumerable<NotificationQueueItem>>(items =>
                    items.Any(i => i.ChannelType == NotificationChannelType.Email) &&
                    items.Any(i => i.ChannelType == NotificationChannelType.SlackUser)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_QuietHoursCrossMidnight_ActiveOvernight_Suppresses()
    {
        // Arrange — cross-midnight window 22:00 -> 08:00, clock at 02:00 UTC (inside the overnight span).
        var userId = Guid.NewGuid();
        var message = CreateMessage(type: NotificationType.ShareRequestCreated, recipientUserId: userId);

        var prefs = new NotificationPreferences(userId);
        prefs.UpdateQuietHours("UTC", new TimeOnly(22, 0), new TimeOnly(8, 0));
        _prefsRepoMock.Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(prefs);

        _timeProvider.SetUtcNow(new DateTimeOffset(2026, 1, 15, 2, 0, 0, TimeSpan.Zero));
        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — email suppressed overnight; no queue items enqueued.
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(It.IsAny<IEnumerable<NotificationQueueItem>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task DispatchAsync_WithTeamChannelMatchingType_CreatesSlackTeamQueueItem()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var message = CreateMessage(
            type: NotificationType.ShareRequestCreated,
            recipientUserId: userId);

        _slackConfig.TeamChannels["T_TEAM1"] = new SlackTeamChannelSettings
        {
            WebhookUrl = "https://hooks.slack.com/services/xxx",
            Channel = "#notifications",
            Types = ["share_request_created", "badge_earned"]
        };

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(
                It.Is<IEnumerable<NotificationQueueItem>>(items =>
                    items.Any(i =>
                        i.ChannelType == NotificationChannelType.SlackTeam &&
                        i.SlackChannelTarget == "https://hooks.slack.com/services/xxx" &&
                        i.SlackTeamId == "T_TEAM1")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_WithNullPreferences_DefaultsToSendingEmail()
    {
        // Arrange — no preferences returned defaults to sending email (fail-open)
        var message = CreateMessage();
        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — in-app notification always created
        _notificationRepoMock.Verify(
            r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()),
            Times.Once);

        // Email queue item should be added (null preferences defaults to email enabled)
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(
                It.Is<IEnumerable<NotificationQueueItem>>(items =>
                    items.Any(i => i.ChannelType == NotificationChannelType.Email)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_WithSlackDisabledInPreferences_SkipsSlackChannel()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var message = CreateMessage(
            type: NotificationType.ShareRequestCreated,
            recipientUserId: userId);

        // Create preferences with Slack globally disabled
        var prefs = NotificationPreferences.Reconstitute(
            id: Guid.NewGuid(), userId: userId,
            emailReady: true, emailFailed: true, emailRetry: false,
            pushReady: true, pushFailed: true, pushRetry: false,
            inAppReady: true, inAppFailed: true, inAppRetry: true,
            slackEnabled: false);
        _prefsRepoMock.Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(prefs);

        var slackConnection = SlackConnection.Create(
            userId, "U01ABC", "T01ABC", "TestWorkspace", "xoxb-token", "D01ABC");
        _slackConnRepoMock.Setup(r => r.GetActiveByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(slackConnection);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — no Slack DM lookup should happen when SlackEnabled=false
        _slackConnRepoMock.Verify(
            r => r.GetActiveByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);

        // Only email queue item (no Slack)
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(
                It.Is<IEnumerable<NotificationQueueItem>>(items =>
                    items.All(i => i.ChannelType != NotificationChannelType.SlackUser)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_WithPerTypeSlackDisabled_SkipsSlackForThatType()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var message = CreateMessage(
            type: NotificationType.ShareRequestCreated,
            recipientUserId: userId);

        // Slack enabled globally but ShareRequestCreated disabled
        var prefs = NotificationPreferences.Reconstitute(
            id: Guid.NewGuid(), userId: userId,
            emailReady: true, emailFailed: true, emailRetry: false,
            pushReady: true, pushFailed: true, pushRetry: false,
            inAppReady: true, inAppFailed: true, inAppRetry: true,
            slackEnabled: true, slackOnShareRequestCreated: false);
        _prefsRepoMock.Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(prefs);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — per-type Slack disabled means connection is never looked up
        _slackConnRepoMock.Verify(
            r => r.GetActiveByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);

        // Only email queue item should be created (no Slack)
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(
                It.Is<IEnumerable<NotificationQueueItem>>(items =>
                    items.All(i => i.ChannelType != NotificationChannelType.SlackUser)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Theory]
    [InlineData("document_processing_failed", "error")]
    [InlineData("admin_system_health_alert", "error")]
    [InlineData("admin_openrouter_threshold_alert", "error")]
    [InlineData("session_terminated", "warning")]
    [InlineData("rate_limit_reached", "warning")]
    [InlineData("slack_connection_revoked", "warning")]
    [InlineData("document_ready", "success")]
    [InlineData("badge_earned", "success")]
    [InlineData("share_request_created", "info")]
    public async Task DispatchAsync_MapsCorrectSeverityForType(string typeValue, string expectedSeverity)
    {
        // Arrange
        var message = new NotificationMessage
        {
            Type = NotificationType.FromString(typeValue),
            RecipientUserId = Guid.NewGuid(),
            Payload = new GenericPayload("Title", "Body")
        };

        Notification? captured = null;
        _notificationRepoMock
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => captured = n)
            .ReturnsAsync(true);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert
        captured.Should().NotBeNull();
        captured!.Severity.Value.Should().Be(expectedSeverity);
    }

    [Theory]
    [InlineData("document_ready", "Documento pronto")]
    [InlineData("document_processing_failed", "Elaborazione fallita")]
    [InlineData("badge_earned", "Badge ottenuto")]
    [InlineData("share_request_created", "Nuova Share Request")]
    [InlineData("game_night_invitation", "Invito Serata")]
    [InlineData("live_session_seat_proposed", "Ti hanno proposto un posto")] // #5368
    public async Task DispatchAsync_UsesFriendlyTitleNotTypeName(string typeValue, string expectedTitleFragment)
    {
        // Arrange
        var message = new NotificationMessage
        {
            Type = NotificationType.FromString(typeValue),
            RecipientUserId = Guid.NewGuid(),
            Payload = new GenericPayload("Title", "Body")
        };

        Notification? captured = null;
        _notificationRepoMock
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => captured = n)
            .ReturnsAsync(true);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert
        captured.Should().NotBeNull();
        captured!.Title.Should().Contain(expectedTitleFragment);
        captured.Title.Should().NotContain("Payload"); // no C# type names
    }

    [Theory]
    [InlineData("admin_new_share_request")]
    [InlineData("admin_system_health_alert")]
    [InlineData("admin_openrouter_threshold_alert")]
    [InlineData("admin_model_status_changed")]
    public async Task DispatchAsync_AdminTypes_NotSentViaSlackDm(string typeValue)
    {
        // Arrange: user has Slack enabled with active connection
        var userId = Guid.NewGuid();
        var prefs = new NotificationPreferences(userId);
        prefs.UpdateSlackPreferences(
            enabled: true,
            onDocumentReady: true,
            onDocumentFailed: true,
            onRetryAvailable: false,
            onGameNightInvitation: true,
            onGameNightReminder: true,
            onShareRequestCreated: true,
            onShareRequestApproved: true,
            onBadgeEarned: true);
        _prefsRepoMock
            .Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(prefs);

        var connection = SlackConnection.Create(userId, "U123", "T456", "TestTeam", "xoxb-token", "D789");
        _slackConnRepoMock
            .Setup(r => r.GetActiveByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(connection);

        var message = new NotificationMessage
        {
            Type = NotificationType.FromString(typeValue),
            RecipientUserId = userId,
            Payload = new GenericPayload("Admin Alert", "Details")
        };

        IEnumerable<NotificationQueueItem>? capturedItems = null;
        _queueRepoMock
            .Setup(r => r.AddRangeAsync(It.IsAny<IEnumerable<NotificationQueueItem>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<NotificationQueueItem>, CancellationToken>((items, _) => capturedItems = items)
            .Returns(Task.CompletedTask);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — no SlackUser channel items for admin types
        capturedItems?.Any(i => i.ChannelType == NotificationChannelType.SlackUser)
            .Should().BeFalse($"admin type '{typeValue}' should not be delivered via Slack DM");
    }

    // ─────────────────────────────────────────────────────────────────
    // Issue #1937 / CF-1 — SourceEventId idempotency
    // ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DispatchAsync_WithSourceEventId_ShortCircuits_WhenAlreadyDispatched()
    {
        // Arrange — repo reports an existing notification for this source event id
        var sourceEventId = Guid.NewGuid();
        var message = CreateMessage() with { SourceEventId = sourceEventId };

        _notificationRepoMock
            .Setup(r => r.ExistsBySourceEventIdAsync(It.IsAny<Guid>(), sourceEventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — no AddAndCommitAsync, no AddRangeAsync (dispatcher short-circuited)
        _notificationRepoMock.Verify(
            r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(It.IsAny<IEnumerable<NotificationQueueItem>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task DispatchAsync_WithSourceEventId_PropagatesIdToNotification_WhenNotYetDispatched()
    {
        // Arrange — repo reports no prior notification for this source event id
        var sourceEventId = Guid.NewGuid();
        var message = CreateMessage() with { SourceEventId = sourceEventId };

        _notificationRepoMock
            .Setup(r => r.ExistsBySourceEventIdAsync(It.IsAny<Guid>(), sourceEventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — Notification persisted with SourceEventId = the one from the message
        _notificationRepoMock.Verify(
            r => r.AddAndCommitAsync(
                It.Is<Notification>(n => n.SourceEventId == sourceEventId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_WithSourceEventId_PropagatesIdToQueueItems_WhenNotYetDispatched()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var sourceEventId = Guid.NewGuid();
        var message = CreateMessage(recipientUserId: userId) with { SourceEventId = sourceEventId };

        _notificationRepoMock
            .Setup(r => r.ExistsBySourceEventIdAsync(It.IsAny<Guid>(), sourceEventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _prefsRepoMock
            .Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new NotificationPreferences(userId));

        IEnumerable<NotificationQueueItem>? capturedItems = null;
        _queueRepoMock
            .Setup(r => r.AddRangeAsync(It.IsAny<IEnumerable<NotificationQueueItem>>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<NotificationQueueItem>, CancellationToken>((items, _) => capturedItems = items)
            .Returns(Task.CompletedTask);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — every persisted queue item carries the SourceEventId from the message
        capturedItems.Should().NotBeNull();
        capturedItems!.Should().NotBeEmpty();
        capturedItems!.All(i => i.SourceEventId == sourceEventId).Should().BeTrue(
            "every queue item must carry the source event id so the composite UNIQUE constraint can dedupe at the DB level");
    }

    [Fact]
    public async Task DispatchAsync_WithoutSourceEventId_FallsBackToLegacyBehavior_NoDedupLookup()
    {
        // Arrange — message has no SourceEventId; repo should NOT be queried for ExistsBy
        var message = CreateMessage();
        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — ExistsBySourceEventIdAsync never invoked; AddAsync fires once
        _notificationRepoMock.Verify(
            r => r.ExistsBySourceEventIdAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _notificationRepoMock.Verify(
            r => r.AddAndCommitAsync(
                It.Is<Notification>(n => n.SourceEventId == null),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ----- Race-window dedup (#2383 P1) ---------------------------------------
    //
    // Issue #2383 / ADR-068/072 follow-up: when the pre-check
    // ExistsBySourceEventIdAsync returns false but a concurrent caller wins the
    // INSERT race, EF SaveChangesAsync surfaces a Postgres 23505 unique-violation.
    // The dispatcher MUST detect this signal and swallow it (dedup is the intent),
    // not let the exception bubble up through the MediatR notification pipeline
    // where 10 of 25 INotificationHandler implementations have no catch-all.
    //
    // The fix routes the in-app insert through the repository's atomic
    // AddAndCommitAsync entry point (same pattern as
    // LedgerEntryRepository.AddAndCommitAsync, CF-2 #1938). It returns:
    //   - true  → row committed; proceed with channel queue items
    //   - false → race detected; log Information, skip queue items, return cleanly

    [Fact]
    public async Task DispatchAsync_WhenAddAndCommitWinsRace_ProcessesChannelQueueItems()
    {
        // Arrange — happy path: AddAndCommitAsync returns true (we committed first)
        var userId = Guid.NewGuid();
        var sourceEventId = Guid.NewGuid();
        var message = CreateMessage(recipientUserId: userId) with { SourceEventId = sourceEventId };

        _notificationRepoMock
            .Setup(r => r.ExistsBySourceEventIdAsync(userId, sourceEventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _notificationRepoMock
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — AddAndCommitAsync called once, queue items added (we won the race)
        _notificationRepoMock.Verify(
            r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(It.IsAny<IEnumerable<NotificationQueueItem>>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _queueRepoMock.Verify(r => r.DiscardUnsavedAdditions(), Times.Never);
    }

    [Fact]
    public async Task DispatchAsync_StagesTheQueueItemsBeforeCommittingTheInAppRow()
    {
        // #4841: one save must persist the row that carries SourceEventId together with its deliveries.
        // Staged after the commit, nobody saved them and a redelivery of the same event skipped on the marker.
        var userId = Guid.NewGuid();
        var order = new List<string>();
        _queueRepoMock
            .Setup(r => r.AddRangeAsync(It.IsAny<IEnumerable<NotificationQueueItem>>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("stage-queue-items"))
            .Returns(Task.CompletedTask);
        _notificationRepoMock
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("commit-in-app-row"))
            .ReturnsAsync(true);

        await CreateSut().DispatchAsync(CreateMessage(recipientUserId: userId) with { SourceEventId = Guid.NewGuid() });

        order.Should().Equal("stage-queue-items", "commit-in-app-row");
    }

    [Fact]
    public async Task DispatchAsync_WhenAddAndCommitLosesRace_SwallowsAndDiscardsTheStagedQueueItems()
    {
        // Arrange — race-window: pre-check passes, but a concurrent caller commits
        // first; AddAndCommitAsync detects 23505 internally and returns false.
        var userId = Guid.NewGuid();
        var sourceEventId = Guid.NewGuid();
        var message = CreateMessage(recipientUserId: userId) with { SourceEventId = sourceEventId };

        _notificationRepoMock
            .Setup(r => r.ExistsBySourceEventIdAsync(userId, sourceEventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _notificationRepoMock
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var sut = CreateSut();

        // Act — MUST NOT throw; the lost race is the intended dedup outcome
        var act = async () => await sut.DispatchAsync(message);
        await act.Should().NotThrowAsync(
            "23505 surfacing in the calling MediatR handler is exactly the bug we are fixing");

        // Assert — the items were staged with the in-app row and the refused save took them down with it:
        // they are dropped so that no later save of this context creates deliveries for a notification
        // that belongs to the other caller
        _queueRepoMock.Verify(
            r => r.DiscardUnsavedAdditions(),
            Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_WhenAddAndCommitThrows_DiscardsTheStagedQueueItemsAndPropagates()
    {
        // #4841: a save that fails for any reason other than the unique index took the staged deliveries down
        // with the in-app row. They are dropped here (the repository detaches the row itself) and the failure
        // is the caller's to retry.
        var userId = Guid.NewGuid();
        var failure = new InvalidOperationException("the database went away");
        _notificationRepoMock
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure);

        var act = async () => await CreateSut().DispatchAsync(
            CreateMessage(recipientUserId: userId) with { SourceEventId = Guid.NewGuid() });

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        _queueRepoMock.Verify(r => r.DiscardUnsavedAdditions(), Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_WhenAddAndCommitLosesRace_LogsDedupReasonAtInformation()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var sourceEventId = Guid.NewGuid();
        var message = CreateMessage(recipientUserId: userId) with { SourceEventId = sourceEventId };

        _notificationRepoMock
            .Setup(r => r.ExistsBySourceEventIdAsync(userId, sourceEventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _notificationRepoMock
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var sut = CreateSut();

        // Act
        await sut.DispatchAsync(message);

        // Assert — a single Information-level log entry mentions the race-window
        // reason so operators can distinguish this from a normal dedup short-circuit.
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("race-window")),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    // #5111: the in-app text was payload.ToString(), the record's own representation ("ShareRequestPayload {
    // ShareRequestId = 584f1262-…"), and the notification list shows its first 50 characters. It is the words the
    // producer put in the payload; nothing is written here that the producer did not write.
    public static TheoryData<INotificationPayload, string> PayloadTexts => new()
    {
        { new ShareRequestPayload(Guid.NewGuid(), "Mario", "Catan", null), "Catan" },
        { new GameNightPayload(Guid.NewGuid(), "Serata Catan", new DateTime(2026, 12, 5, 20, 0, 0, DateTimeKind.Utc), "Mario"), "Serata Catan" },
        { new PdfProcessingPayload(Guid.NewGuid(), "regolamento.pdf", "Ready"), "regolamento.pdf" },
        { new BadgePayload(Guid.NewGuid(), "First Steps", "Made your first contribution"), "First Steps — Made your first contribution" },
        { new GenericPayload("New Share Request", "A new share request is waiting for review."), "A new share request is waiting for review." },
    };

    [Theory]
    [MemberData(nameof(PayloadTexts))]
    public async Task DispatchAsync_TheInAppText_IsWhatTheProducerWrote(INotificationPayload payload, string expected)
    {
        Notification? captured = null;
        _notificationRepoMock
            .Setup(r => r.AddAndCommitAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => captured = n)
            .ReturnsAsync(true);

        await CreateSut().DispatchAsync(CreateMessage(payload: payload));

        captured!.Message.Should().Be(expected);
        captured.Message.Should().NotContain(payload.GetType().Name).And.NotContain("{");
    }

    [Fact]
    public void EveryNotificationPayload_HasAnInAppTextCase()
    {
        // A payload type added to INotificationPayload without a case here would fall back to nothing readable.
        var declared = typeof(INotificationPayload)
            .GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonDerivedTypeAttribute), inherit: false)
            .Cast<System.Text.Json.Serialization.JsonDerivedTypeAttribute>()
            .Select(a => a.DerivedType);

        declared.Should().BeEquivalentTo(PayloadTexts.Select(row => row.Data.Item1.GetType()));
    }

    /// <summary>
    /// #5368: a seat proposal carries the name of a live game, free text of whoever proposes, and until #5447 anyone can
    /// propose to any account: it never leaves the app, not by email (also with no preferences, which otherwise default
    /// to email) nor by Slack DM.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DispatchAsync_SeatProposal_StaysInApp_WhateverThePreferences(bool withPreferences)
    {
        var userId = Guid.NewGuid();
        if (withPreferences)
        {
            _prefsRepoMock.Setup(r => r.GetByUserIdAsync(userId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new NotificationPreferences(userId));
            _slackConnRepoMock.Setup(r => r.GetActiveByUserIdAsync(userId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(SlackConnection.Create(userId, "U01ABC", "T01ABC", "TestWorkspace", "xoxb-token", "D01ABC"));
        }

        var message = CreateMessage(
            type: NotificationType.LiveSessionSeatProposed,
            recipientUserId: userId,
            payload: new GenericPayload("Ti hanno proposto un posto", "Anna ti ha proposto un posto nella partita «Catan»."));

        await CreateSut().DispatchAsync(message);

        _notificationRepoMock.Verify(
            r => r.AddAndCommitAsync(
                It.Is<Notification>(n => n.UserId == userId && n.Type == NotificationType.LiveSessionSeatProposed),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _queueRepoMock.Verify(
            r => r.AddRangeAsync(
                It.Is<IEnumerable<NotificationQueueItem>>(items => items.Any(i =>
                    i.ChannelType == NotificationChannelType.Email || i.ChannelType == NotificationChannelType.SlackUser)),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
