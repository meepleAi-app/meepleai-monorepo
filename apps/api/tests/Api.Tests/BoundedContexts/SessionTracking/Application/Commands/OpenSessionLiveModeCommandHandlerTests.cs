using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Application.Commands;

/// <summary>
/// Unit tests for <see cref="OpenSessionLiveModeCommandHandler"/> (WS1 DEC-1/6, issue #2647):
/// opens live mode on a tracking Session, idempotent when already live, NotFound when missing.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
public sealed class OpenSessionLiveModeCommandHandlerTests
{
    private readonly Mock<ISessionRepository> _repo = new();
    private readonly Mock<IUnitOfWork> _uow = new();

    private OpenSessionLiveModeCommandHandler CreateHandler() => new(_repo.Object, _uow.Object);

    private static Session NewSession() =>
        Session.Create(Guid.NewGuid(), Guid.NewGuid(), SessionType.GameSpecific);

    [Fact]
    public async Task Handle_OpensLiveMode_SetsStartedAt_AndSaves()
    {
        var session = NewSession();
        _repo.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);

        await CreateHandler().Handle(new OpenSessionLiveModeCommand(session.Id), CancellationToken.None);

        session.IsLive.Should().BeTrue();
        session.StartedAt.Should().NotBeNull();
        _repo.Verify(r => r.UpdateAsync(session, It.IsAny<CancellationToken>()), Times.Once);
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// #5196 — two go-lives of the same link open live mode at once: both read the session not yet live, and the
    /// second save loses on xmin. A sibling opened it, which is what this call wanted: a success, not a conflict.
    /// </summary>
    [Fact]
    public async Task Handle_LosingTheRaceToASiblingThatOpenedIt_IsASuccess()
    {
        var notYetLive = NewSession();
        var openedBySibling = NewSession();
        openedBySibling.OpenLiveMode();
        _repo.SetupSequence(r => r.GetByIdAsync(notYetLive.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(notYetLive)
            .ReturnsAsync(openedBySibling);
        _uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException("xmin"));

        var act = async () =>
            await CreateHandler().Handle(new OpenSessionLiveModeCommand(notYetLive.Id), CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    /// <summary>#5196 — a lost save against a session that is still not live is a real conflict: it is not swallowed.</summary>
    [Fact]
    public async Task Handle_LosingTheRaceToSomethingElse_StillThrows()
    {
        var notYetLive = NewSession();
        // Every read finds the session not live: the first, and the one after the lost save.
        _repo.Setup(r => r.GetByIdAsync(notYetLive.Id, It.IsAny<CancellationToken>())).ReturnsAsync(() => NewSession());
        _uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException("xmin"));

        var act = async () =>
            await CreateHandler().Handle(new OpenSessionLiveModeCommand(notYetLive.Id), CancellationToken.None);

        await act.Should().ThrowAsync<Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task Handle_WhenAlreadyLive_IsIdempotent_NoThrow_NoSave()
    {
        var session = NewSession();
        session.OpenLiveMode(); // already live
        _repo.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);

        var act = async () =>
            await CreateHandler().Handle(new OpenSessionLiveModeCommand(session.Id), CancellationToken.None);

        await act.Should().NotThrowAsync();
        _repo.Verify(r => r.UpdateAsync(It.IsAny<Session>(), It.IsAny<CancellationToken>()), Times.Never);
        _uow.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_WhenSessionMissing_ThrowsNotFound()
    {
        _repo.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Session?)null);

        var act = async () =>
            await CreateHandler().Handle(new OpenSessionLiveModeCommand(Guid.NewGuid()), CancellationToken.None);

        await act.Should().ThrowAsync<NotFoundException>();
    }
}
