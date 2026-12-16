using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using FluentAssertions;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Handlers;

/// <summary>
/// Tests for UpdateMessageCommandHandler.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class UpdateMessageCommandHandlerTests
{
    private readonly Mock<IChatThreadRepository> _mockRepository;
    private readonly Mock<IUnitOfWork> _mockUnitOfWork;
    private readonly Mock<ILogger<UpdateMessageCommandHandler>> _mockLogger;
    private readonly AuditService _auditService;
    private readonly UpdateMessageCommandHandler _handler;

    public UpdateMessageCommandHandlerTests()
    {
        _mockRepository = new Mock<IChatThreadRepository>();
        _mockUnitOfWork = new Mock<IUnitOfWork>();
        _mockLogger = new Mock<ILogger<UpdateMessageCommandHandler>>();

        // Create AuditService with null dependencies (won't be called in unit tests)
        _auditService = new AuditService(null!, Mock.Of<ILogger<AuditService>>());

        _handler = new UpdateMessageCommandHandler(
            _mockRepository.Object,
            _mockUnitOfWork.Object,
            _mockLogger.Object,
            _auditService);
    }

    [Fact]
    public async Task Handle_ValidRequest_UpdatesMessageAndReturnsDto()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var thread = new ChatThread(threadId, userId, gameId, "Test Thread");
        thread.AddUserMessage("Original message");
        var messageId = thread.Messages.First().Id;
        var newContent = "Updated message content";

        _mockRepository.Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(thread);

        var command = new UpdateMessageCommand(threadId, messageId, newContent, userId);

        // Act
        var result = await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(threadId);
        result.Messages.Should().ContainSingle();
        result.Messages[0].Content.Should().Be(newContent);
        result.Messages[0].UpdatedAt.Should().NotBeNull();

        _mockRepository.Verify(r => r.UpdateAsync(thread, It.IsAny<CancellationToken>()), Times.Once);
        _mockUnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// #5401 (#2568): the endpoint of this route does not read the thread first, so the 404 of a thread that is not
    /// there comes from here. It is a <see cref="NotFoundException"/>, a 404 by its type: the
    /// <see cref="InvalidOperationException"/> of before was a 404 only while its text said «not found».
    /// </summary>
    [Fact]
    [Trait("Issue", "5401")]
    public async Task Handle_ThreadNotFound_ThrowsNotFoundException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var messageId = Guid.NewGuid();

        _mockRepository.Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChatThread?)null);

        var command = new UpdateMessageCommand(threadId, messageId, "New content", userId);

        // Act & Assert
        Func<Task> act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;

        exception.ResourceType.Should().Be("ChatThread");
        exception.ResourceId.Should().Be(threadId.ToString());

        _mockRepository.Verify(r => r.UpdateAsync(It.IsAny<ChatThread>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockUnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UserNotOwner_ThrowsAccessDeniedException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var differentUserId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var thread = new ChatThread(threadId, ownerId, gameId, "Test Thread");
        thread.AddUserMessage("Original message");
        var messageId = thread.Messages.First().Id;

        _mockRepository.Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(thread);

        var command = new UpdateMessageCommand(threadId, messageId, "New content", differentUserId);

        // Act & Assert
        Func<Task> act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<AccessDeniedException>();

        _mockRepository.Verify(r => r.UpdateAsync(It.IsAny<ChatThread>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockUnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// #5401 (#2568): a message that is not there is a <see cref="NotFoundException"/>, not a
    /// <see cref="KeyNotFoundException"/>.
    /// </summary>
    [Fact]
    [Trait("Issue", "5401")]
    public async Task Handle_MessageNotFound_ThrowsNotFoundException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var thread = new ChatThread(threadId, userId, gameId, "Test Thread");
        var nonExistentMessageId = Guid.NewGuid();

        _mockRepository.Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(thread);

        var command = new UpdateMessageCommand(threadId, nonExistentMessageId, "New content", userId);

        // Act & Assert
        Func<Task> act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<NotFoundException>()).Which;

        exception.ResourceType.Should().Be("ChatMessage");
        exception.ResourceId.Should().Be(nonExistentMessageId.ToString());

        _mockRepository.Verify(r => r.UpdateAsync(It.IsAny<ChatThread>(), It.IsAny<CancellationToken>()), Times.Never);
        _mockUnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UpdateInvalidatesSubsequentAiResponses()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var threadId = Guid.NewGuid();
        var gameId = Guid.NewGuid();
        var thread = new ChatThread(threadId, userId, gameId, "Test Thread");
        thread.AddUserMessage("User message 1");
        var message1Id = thread.Messages.First().Id;
        thread.AddAssistantMessage("AI response 1");
        thread.AddUserMessage("User message 2");
        thread.AddAssistantMessage("AI response 2");

        _mockRepository.Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(thread);

        var command = new UpdateMessageCommand(threadId, message1Id, "Updated user message 1", userId);

        // Act
        var result = await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Messages.Count.Should().Be(4);

        // First message should be updated
        result.Messages[0].Content.Should().Be("Updated user message 1");
        result.Messages[0].UpdatedAt.Should().NotBeNull();

        // Subsequent AI response should be invalidated
        result.Messages[1].IsInvalidated.Should().BeTrue();

        // User messages are not invalidated (only AI responses)
        result.Messages[2].IsInvalidated.Should().BeFalse();

        // But the AI response after that user message should be invalidated
        result.Messages[3].IsInvalidated.Should().BeTrue();

        _mockRepository.Verify(r => r.UpdateAsync(thread, It.IsAny<CancellationToken>()), Times.Once);
        _mockUnitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_NullCommand_ThrowsArgumentNullException()
    {
        // Act & Assert
        Func<Task> act = () => _handler.Handle(null!, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ArgumentNullException>();
    }
}
