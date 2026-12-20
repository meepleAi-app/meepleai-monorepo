using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.SharedKernel.Exceptions;
using Api.SharedKernel.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Application.Commands.LiveSessions;

/// <summary>
/// #5397 (#5286: no purchase offers, anywhere): a plan without the session save is told so, and offered no plan.
/// The plan is the creator's: an editor or admin creator has no limits, which is why the double refuses the creator.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
public sealed class SaveCompleteSessionStateCommandHandlerTests
{
    [Fact]
    [Trait("Issue", "5397")]
    public async Task APlanWithoutTheSessionSave_IsRefusedWithoutAnOffer_AndNothingIsSaved()
    {
        var creatorId = Guid.NewGuid();
        var session = LiveGameSession.Create(Guid.NewGuid(), creatorId, "Catan", TimeProvider.System);
        var sessions = new Mock<ILiveSessionRepository>();
        sessions.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        // Only the creator's plan refuses: a handler that asked about someone else would be let through and fail.
        var tier = new Mock<ITierEnforcementService>();
        tier.Setup(t => t.CanPerformAsync(It.IsAny<Guid>(), TierAction.SaveSession, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        tier.Setup(t => t.CanPerformAsync(creatorId, TierAction.SaveSession, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var mediator = new Mock<IMediator>(MockBehavior.Strict);
        var handler = new SaveCompleteSessionStateCommandHandler(
            sessions.Object, mediator.Object, tier.Object, Mock.Of<ILogger<SaveCompleteSessionStateCommandHandler>>());

        var refused = await Assert.ThrowsAsync<TierLimitExceededException>(() => handler.Handle(
            new SaveCompleteSessionStateCommand(session.Id), TestContext.Current.CancellationToken));

        refused.Message.Should().Contain("not available on your current plan");
        refused.Message.Should().NotContainEquivalentOf("upgrade").And.NotContainEquivalentOf("Premium");
    }
}
