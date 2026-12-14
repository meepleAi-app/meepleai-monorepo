using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Queries;

/// <summary>
/// #5315: <c>GetKnowledgeBaseStatusQueryHandler</c> answers null when the caller may not read the game's rules, and both
/// routes turn that null into 404. It also answered null when reading the status failed, because a <c>catch</c> wrapped
/// the reads: a passing database fault then looked like a denial. The game page reads that 404 as «declare that you own
/// the game», and stops asking. A fault now leaves the handler (the global middleware answers 500), and a cancelled
/// request stays a cancellation.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5315")]
public sealed class GetKnowledgeBaseStatusFaultTests : IDisposable
{
    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Mock<IRagAccessService> _access = new();
    private readonly Mock<ILogger<GetKnowledgeBaseStatusQueryHandler>> _logger = new();
    private readonly GetKnowledgeBaseStatusQueryHandler _handler;
    private readonly Guid _me = Guid.NewGuid();
    private readonly Guid _game = Guid.NewGuid();

    public GetKnowledgeBaseStatusFaultTests()
    {
        _handler = new GetKnowledgeBaseStatusQueryHandler(
            _db,
            _access.Object,
            _logger.Object);
    }

    public void Dispose() => _db.Dispose();

    private void GrantAccess(bool granted) =>
        _access
            .Setup(a => a.CanAccessRagAsync(_me, _game, UserRole.User, It.IsAny<CancellationToken>()))
            .ReturnsAsync(granted);

    private void VerifyErrorsLogged(Times times) =>
        _logger.Verify(
            l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFaultReadingTheStatus_LeavesTheHandler_InsteadOfLookingLikeADenial(bool isPrivateGame)
    {
        GrantAccess(true);
        // The reads after the access check fail: the context is gone, as a connection would be.
        _db.Dispose();

        var act = () => _handler.Handle(
            new GetKnowledgeBaseStatusQuery(_game, _me, "User", IsPrivateGame: isPrivateGame), CancellationToken.None);

        await act.Should().ThrowAsync<ObjectDisposedException>(
            "null is the denial, which the routes answer 404; a fault is a 500");
        VerifyErrorsLogged(Times.Once());
    }

    [Fact]
    public async Task ACancelledRequest_StaysACancellation()
    {
        GrantAccess(true);

        var act = () => _handler.Handle(
            new GetKnowledgeBaseStatusQuery(_game, _me, "User", IsPrivateGame: false), new CancellationToken(canceled: true));

        await act.Should().ThrowAsync<OperationCanceledException>();
        // Not logged by the handler. The global middleware, which has no case for a cancellation, still answers and logs
        // it as on every other route: that is outside this handler.
        VerifyErrorsLogged(Times.Never());
    }

    [Fact]
    public async Task ADenial_IsStillNull()
    {
        GrantAccess(false);

        var status = await _handler.Handle(
            new GetKnowledgeBaseStatusQuery(_game, _me, "User", IsPrivateGame: false), CancellationToken.None);

        status.Should().BeNull();
    }
}
