using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Handlers;

/// <summary>
/// #4998 — <c>PATCH /chat-threads/{id}/agent</c> answers with the thread it changed, intent included. Before, the
/// DTO left <c>AgentType</c> out, so the caller could not see the intent it had just written; the GET by id
/// returned it.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "4998")]
public sealed class SwitchThreadAgentCommandHandlerTests
{
    private readonly Mock<IChatThreadRepository> _threadRepoMock = new();
    private readonly Mock<IUnitOfWork> _uowMock = new();

    [Fact]
    public async Task Handle_ReturnsTheThreadWithTheIntentItWrote_Normalized()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid(), gameId: Guid.NewGuid());
        _threadRepoMock.Setup(r => r.GetByIdAsync(thread.Id, It.IsAny<CancellationToken>())).ReturnsAsync(thread);
        var handler = new SwitchThreadAgentCommandHandler(_threadRepoMock.Object, _uowMock.Object);

        var result = await handler.Handle(new SwitchThreadAgentCommand(thread.Id, " Secca "), CancellationToken.None);

        result.AgentType.Should().Be("secca");
        _uowMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// #5401 (#2568): a thread that is not there is a <see cref="NotFoundException"/>, a 404 by its type, not an
    /// <see cref="InvalidOperationException"/> that is a 404 only while its text says «not found».
    /// </summary>
    [Fact]
    [Trait("Issue", "5401")]
    public async Task Handle_AThreadThatIsNotThere_ThrowsNotFoundException()
    {
        var threadId = Guid.NewGuid();
        _threadRepoMock.Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>())).ReturnsAsync((ChatThread?)null);
        var handler = new SwitchThreadAgentCommandHandler(_threadRepoMock.Object, _uowMock.Object);

        Func<Task> act = () => handler.Handle(new SwitchThreadAgentCommand(threadId, "tutor"), CancellationToken.None);

        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;
        exception.ResourceType.Should().Be("ChatThread");
        exception.ResourceId.Should().Be(threadId.ToString());
        _uowMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
