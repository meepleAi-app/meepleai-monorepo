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
/// #5401 (#2568): closing or reopening a thread that is not there is a <see cref="NotFoundException"/>, a 404 by its
/// type. The handlers threw an <see cref="InvalidOperationException"/>, which the middleware turned into a 404 only
/// while its text said «not found»: rewording the message would have made it a 500. The 409 of a thread already in
/// the wanted state is in <see cref="ThreadLifecycleConflictTests"/>.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5401")]
public sealed class ThreadLifecycleNotFoundTests
{
    private readonly Mock<IChatThreadRepository> _threadRepoMock = new();
    private readonly Mock<IUnitOfWork> _uowMock = new();

    [Fact]
    public async Task CloseThread_AThreadThatIsNotThere_ThrowsNotFoundException()
    {
        var threadId = Guid.NewGuid();
        _threadRepoMock.Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>())).ReturnsAsync((ChatThread?)null);

        var handler = new CloseThreadCommandHandler(_threadRepoMock.Object, _uowMock.Object);
        Func<Task> act = () => handler.Handle(new CloseThreadCommand(threadId), CancellationToken.None);

        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;
        exception.ResourceType.Should().Be("ChatThread");
        exception.ResourceId.Should().Be(threadId.ToString());
        _uowMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReopenThread_AThreadThatIsNotThere_ThrowsNotFoundException()
    {
        var threadId = Guid.NewGuid();
        _threadRepoMock.Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>())).ReturnsAsync((ChatThread?)null);

        var handler = new ReopenThreadCommandHandler(_threadRepoMock.Object, _uowMock.Object);
        Func<Task> act = () => handler.Handle(new ReopenThreadCommand(threadId), CancellationToken.None);

        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;
        exception.ResourceType.Should().Be("ChatThread");
        exception.ResourceId.Should().Be(threadId.ToString());
        _uowMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
