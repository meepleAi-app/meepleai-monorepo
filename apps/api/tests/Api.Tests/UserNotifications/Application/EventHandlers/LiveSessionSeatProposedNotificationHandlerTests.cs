using System.Text.Json;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Domain.Events;
using Api.BoundedContexts.UserNotifications.Application.EventHandlers;
using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.BoundedContexts.Authentication.TestHelpers;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.UserNotifications.Application.EventHandlers;

/// <summary>
/// #5368: l'account a cui è proposto un posto riceve una notifica in-app, con il nome pubblico di chi propone e la
/// partita, e con i metadati che servono ai pulsanti Accetta e Rifiuta. Una proposta che non c'è più non notifica.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5368")]
public sealed class LiveSessionSeatProposedNotificationHandlerTests : IAsyncLifetime
{
    private readonly Mock<INotificationDispatcher> _dispatcher = new();
    private readonly Mock<IUserRepository> _users = new();
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private LiveSessionSeatProposedNotificationHandler _sut = null!;

    private readonly Guid _sessionId = Guid.NewGuid();
    private readonly Guid _playerId = Guid.NewGuid();
    private readonly Guid _proposerId = Guid.NewGuid();
    private readonly Guid _proposedId = Guid.NewGuid();

    public ValueTask InitializeAsync()
    {
        _sut = new LiveSessionSeatProposedNotificationHandler(
            _db, _dispatcher.Object, _users.Object, NullLogger<LiveSessionSeatProposedNotificationHandler>.Instance);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _db.DisposeAsync();

    private async Task SeatAsync(Guid? proposedUserId, bool isActive = true)
    {
        _db.SessionPlayers.Add(new SessionPlayerEntity
        {
            Id = _playerId,
            LiveGameSessionId = _sessionId,
            DisplayName = "Luca",
            Color = "Blue",
            Role = "Player",
            ProposedUserId = proposedUserId,
            ProposedAt = proposedUserId is null ? null : DateTime.UtcNow,
            IsActive = isActive,
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private LiveSessionSeatProposedEvent Event() => new(_sessionId, _playerId, _proposedId, _proposerId, "Catan");

    [Fact]
    public async Task NotifiesTheProposedAccount_InApp_WithTheProposersPublicName_AndTheIdsOfTheAnswer()
    {
        await SeatAsync(_proposedId);
        _users.Setup(r => r.GetByIdAsync(_proposerId, It.IsAny<CancellationToken>())).ReturnsAsync(
            new UserBuilder().WithId(_proposerId).WithEmail("anna.verdi@example.test").WithDisplayName("Anna").Build());
        NotificationMessage? sent = null;
        _dispatcher.Setup(d => d.DispatchAsync(It.IsAny<NotificationMessage>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationMessage, CancellationToken>((m, _) => sent = m).Returns(Task.CompletedTask);
        var evt = Event();

        await _sut.Handle(evt, TestContext.Current.CancellationToken);

        sent.Should().NotBeNull();
        sent!.Type.Should().Be(NotificationType.LiveSessionSeatProposed);
        sent.RecipientUserId.Should().Be(_proposedId);
        sent.SourceEventId.Should().Be(evt.EventId, "the dispatcher deduplicates a second delivery by it");
        sent.DeepLinkPath.Should().BeNull("the game stays closed to the account until it accepts");
        var body = sent.Payload.Should().BeOfType<GenericPayload>().Subject.Body;
        body.Should().Contain("Anna").And.Contain("«Catan»");
        using var metadata = JsonDocument.Parse(JsonSerializer.Serialize(sent.Metadata));
        metadata.RootElement.GetProperty("liveSessionId").GetGuid().Should().Be(_sessionId);
        metadata.RootElement.GetProperty("playerId").GetGuid().Should().Be(_playerId);
    }

    [Fact]
    public async Task NamesAProposerWhoseNameIsTheirAddress_Neutrally()
    {
        await SeatAsync(_proposedId);
        _users.Setup(r => r.GetByIdAsync(_proposerId, It.IsAny<CancellationToken>())).ReturnsAsync(
            new UserBuilder().WithId(_proposerId).WithEmail("anna.verdi@example.test").WithDisplayName("anna.verdi").Build());
        NotificationMessage? sent = null;
        _dispatcher.Setup(d => d.DispatchAsync(It.IsAny<NotificationMessage>(), It.IsAny<CancellationToken>()))
            .Callback<NotificationMessage, CancellationToken>((m, _) => sent = m).Returns(Task.CompletedTask);

        await _sut.Handle(Event(), TestContext.Current.CancellationToken);

        var body = ((GenericPayload)sent!.Payload).Body;
        body.Should().NotContain("anna.verdi").And.StartWith(LiveSessionSeatProposedNotificationHandler.UnknownProposer);
    }

    [Theory]
    [InlineData(false, true)]  // declined, or never proposed to this account
    [InlineData(true, false)]  // the seat was removed
    public async Task SendsNothing_WhenTheProposalIsGone(bool stillProposed, bool isActive)
    {
        await SeatAsync(stillProposed ? _proposedId : null, isActive);

        await _sut.Handle(Event(), TestContext.Current.CancellationToken);

        _dispatcher.Verify(d => d.DispatchAsync(It.IsAny<NotificationMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
