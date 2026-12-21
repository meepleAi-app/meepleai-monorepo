using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Moq;
using Xunit;
using FluentAssertions;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Handlers;

/// <summary>
/// Tests for UpdateChatThreadTitleCommandHandler.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class UpdateChatThreadTitleCommandHandlerTests
{
    private readonly Mock<IChatThreadRepository> _mockRepository;
    private readonly Mock<IUnitOfWork> _mockUnitOfWork;
    private readonly UpdateChatThreadTitleCommandHandler _handler;

    public UpdateChatThreadTitleCommandHandlerTests()
    {
        _mockRepository = new Mock<IChatThreadRepository>();
        _mockUnitOfWork = new Mock<IUnitOfWork>();
        _handler = new UpdateChatThreadTitleCommandHandler(_mockRepository.Object, _mockUnitOfWork.Object);
    }

    [Fact]
    public async Task Handle_WithValidTitle_UpdatesSuccessfully()
    {
        // Arrange
        var threadId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var thread = new ChatThread(threadId, userId);
        var newTitle = "Updated Thread Title";

        _mockRepository
            .Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(thread);

        var command = new UpdateChatThreadTitleCommand(threadId, newTitle);

        // Act
        var result = await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(threadId);
        result.Title.Should().Be(newTitle);

        _mockRepository.Verify(r => r.UpdateAsync(thread, It.IsAny<CancellationToken>()), Times.Once);
        _mockUnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// #5367: the web puts the answer of the rename in place of the thread it holds. Without the intent, a «Tutor»
    /// conversation read «Stile: Auto» after a rename, until the thread was read again; the next answer still came in
    /// Tutor. The answer carries the intent, as the switch of #4998 and the read by id do.
    /// </summary>
    [Fact]
    [Trait("Issue", "5367")]
    public async Task Handle_ReturnsTheThreadWithItsIntent()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid(), gameId: Guid.NewGuid(), agentType: "tutor");
        _mockRepository
            .Setup(r => r.GetByIdAsync(thread.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(thread);

        var result = await _handler.Handle(
            new UpdateChatThreadTitleCommand(thread.Id, "Seguaci"), TestContext.Current.CancellationToken);

        result.Title.Should().Be("Seguaci");
        result.AgentType.Should().Be("tutor", "a rename leaves the intent as it was, and says so");
    }

    /// <summary>
    /// #5401 (#2568): a thread that is not there is a <see cref="NotFoundException"/>, a 404 by its type. The
    /// <see cref="InvalidOperationException"/> of before was a 404 only while its text said «not found».
    /// </summary>
    [Fact]
    [Trait("Issue", "5401")]
    public async Task Handle_WithNonExistentThread_ThrowsNotFoundException()
    {
        // Arrange
        var threadId = Guid.NewGuid();
        _mockRepository
            .Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChatThread?)null);

        var command = new UpdateChatThreadTitleCommand(threadId, "New Title");

        // Act & Assert
        Func<Task> act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;
        exception.ResourceType.Should().Be("ChatThread");
        exception.ResourceId.Should().Be(threadId.ToString());
        _mockUnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WithNullCommand_ThrowsArgumentNullException()
    {
        // Act & Assert
        Func<Task> act = () => _handler.Handle(null!, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }
}
