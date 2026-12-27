using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.Administration.Application.Queries;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.DocumentProcessing.Application.Commands;
using Api.BoundedContexts.GameManagement.Application.Commands.GameNights;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SharedGameCatalog.Application.Commands;
using Api.BoundedContexts.UserNotifications.Application.Commands;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.BoundedContexts.Authentication.TestHelpers;
using MediatR;
using Moq;
using Xunit;
using FluentAssertions;
using Api.Tests.Constants;
using AuthRole = Api.SharedKernel.Domain.ValueObjects.Role;

namespace Api.Tests.BoundedContexts.Administration.Application.Handlers;

/// <summary>
/// Comprehensive tests for DeleteUserCommandHandler.
/// Tests user deletion with business rules: no self-deletion, preserve last admin.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class DeleteUserCommandHandlerTests
{
    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<IUnitOfWork> _unitOfWorkMock;
    private readonly Mock<IMediator> _mediatorMock;
    private readonly DeleteUserCommandHandler _handler;

    public DeleteUserCommandHandlerTests()
    {
        _userRepositoryMock = new Mock<IUserRepository>();
        _unitOfWorkMock = new Mock<IUnitOfWork>();
        _mediatorMock = new Mock<IMediator>();
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<DeleteUserLlmDataCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DeleteUserLlmDataResult(0, 0, true, DateTime.UtcNow));
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<DeleteDepartingUserPdfsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DepartingUserPdfs([], []));
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<DeleteDepartingUserPhotoBatchesCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        _handler = new DeleteUserCommandHandler(
            _userRepositoryMock.Object,
            _unitOfWorkMock.Object,
            _mediatorMock.Object);
    }

    [Fact]
    public async Task Handle_DeletesTheUsersLlmDataPdfsAndPhotoBatches_AndReleasesTheirReviews_BeforeTheUserRow()
    {
        // #5369: i PDF passano dalla cancellazione canonica prima della riga dell'utente; dopo, la chiave esterna li
        // avrebbe solo scollegati, lasciando passaggi, embedding e file di un PDF privato. #5515: prima ancora i dati
        // LLM, come dalla cancellazione del proprio account, e dopo i lotti di foto, i cui file la cascata lascerebbe.
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var user = new UserBuilder().WithId(userId).WithEmail("leaving@example.com").Build();
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var order = new List<string>();
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<DeleteUserLlmDataCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("llm"))
            .ReturnsAsync(new DeleteUserLlmDataResult(0, 0, true, DateTime.UtcNow));
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<DeleteDepartingUserPdfsCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("pdfs"))
            .ReturnsAsync(new DepartingUserPdfs([], []));
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<DeleteDepartingUserPhotoBatchesCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("photos"))
            .ReturnsAsync(0);
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<CloseDepartingOrganizerGameNightsCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("nights"))
            .Returns(Task.CompletedTask);
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<RevokeDepartingUserSlackTokensCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("slack"))
            .ReturnsAsync(0);
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<DeleteDepartingUserGamebookPhotoFilesCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("gamebook"))
            .ReturnsAsync(0);
        _mediatorMock
            .Setup(m => m.Send(It.IsAny<ReleaseDepartingReviewerReviewsCommand>(), It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("reviews"))
            .ReturnsAsync(0);
        _userRepositoryMock
            .Setup(r => r.DeleteAsync(user, It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("user"))
            .Returns(Task.CompletedTask);
        _unitOfWorkMock
            .Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("save"))
            .ReturnsAsync(1);

        await _handler.Handle(
            new DeleteUserCommand(UserId: userId.ToString(), RequestingUserId: requestingUserId.ToString()),
            TestContext.Current.CancellationToken);

        _mediatorMock.Verify(
            m => m.Send(
                It.Is<DeleteUserLlmDataCommand>(c =>
                    c.UserId == userId && c.RequestedByUserId == requestingUserId && c.IsAdminRequest),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _mediatorMock.Verify(
            m => m.Send(It.Is<DeleteDepartingUserPdfsCommand>(c => c.UserId == userId), It.IsAny<CancellationToken>()),
            Times.Once);
        _mediatorMock.Verify(
            m => m.Send(
                It.Is<DeleteDepartingUserPhotoBatchesCommand>(c => c.UserId == userId), It.IsAny<CancellationToken>()),
            Times.Once);
        // #5515 (D2): le revisioni in corso si rilasciano per ultime, e le scrive lo stesso salvataggio della riga.
        _mediatorMock.Verify(
            m => m.Send(
                It.Is<ReleaseDepartingReviewerReviewsCommand>(c => c.AdminId == userId), It.IsAny<CancellationToken>()),
            Times.Once);
        // #5515: i token Slack si leggono prima della riga; la revoca aspetta il commit della transazione [AtomicAudit].
        _mediatorMock.Verify(
            m => m.Send(
                It.Is<RevokeDepartingUserSlackTokensCommand>(c => c.UserId == userId), It.IsAny<CancellationToken>()),
            Times.Once);
        // #5515, gruppo I: le chiavi delle foto dei gamebook si leggono prima della riga, che le porta via per cascata;
        // i file aspettano il commit della transazione [AtomicAudit].
        _mediatorMock.Verify(
            m => m.Send(
                It.Is<DeleteDepartingUserGamebookPhotoFilesCommand>(c => c.UserId == userId), It.IsAny<CancellationToken>()),
            Times.Once);
        // #5515 (D1): le sue serate aperte si chiudono prima della riga che le lascia senza organizzatore, nella stessa
        // transazione [AtomicAudit].
        _mediatorMock.Verify(
            m => m.Send(
                It.Is<CloseDepartingOrganizerGameNightsCommand>(c => c.UserId == userId), It.IsAny<CancellationToken>()),
            Times.Once);
        order.Should().Equal("llm", "pdfs", "photos", "nights", "slack", "gamebook", "reviews", "user", "save");
    }

    [Fact]
    public async Task Handle_RefusedDeletion_LeavesThePdfsAlone()
    {
        // #5369: il controllo dell'ultimo admin viene prima: una cancellazione rifiutata non tocca i PDF. #5515: né i
        // dati LLM né i lotti di foto.
        var userId = Guid.NewGuid();
        var lastAdmin = new UserBuilder().WithId(userId).WithEmail("last@example.com").AsAdmin().Build();
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lastAdmin);
        _userRepositoryMock
            .Setup(r => r.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var act = () => _handler.Handle(
            new DeleteUserCommand(UserId: userId.ToString(), RequestingUserId: Guid.NewGuid().ToString()),
            TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<DomainException>();
        _mediatorMock.Verify(
            m => m.Send(It.IsAny<DeleteDepartingUserPdfsCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mediatorMock.Verify(
            m => m.Send(It.IsAny<DeleteUserLlmDataCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mediatorMock.Verify(
            m => m.Send(It.IsAny<DeleteDepartingUserPhotoBatchesCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mediatorMock.Verify(
            m => m.Send(It.IsAny<CloseDepartingOrganizerGameNightsCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mediatorMock.Verify(
            m => m.Send(It.IsAny<ReleaseDepartingReviewerReviewsCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mediatorMock.Verify(
            m => m.Send(It.IsAny<RevokeDepartingUserSlackTokensCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _mediatorMock.Verify(
            m => m.Send(It.IsAny<DeleteDepartingUserGamebookPhotoFilesCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
    [Fact]
    public async Task Handle_RegularUser_DeletesSuccessfully()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid(); // Different user
        var user = new UserBuilder()
            .WithId(userId)
            .WithEmail("user@example.com")
            .Build(); // Regular user role

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act
        await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        _userRepositoryMock.Verify(
            r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()),
            Times.Once);
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(user, It.IsAny<CancellationToken>()),
            Times.Once);
        _unitOfWorkMock.Verify(
            u => u.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_EditorUser_DeletesSuccessfully()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var user = new UserBuilder()
            .WithId(userId)
            .WithEmail("editor@example.com")
            .AsEditor()
            .Build();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act
        await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(user, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_AdminUser_WhenMultipleAdmins_DeletesSuccessfully()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var adminUser = new UserBuilder()
            .WithId(userId)
            .WithEmail("admin@example.com")
            .AsAdmin()
            .Build();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(adminUser);

        _userRepositoryMock
            .Setup(r => r.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(3); // Multiple admins exist

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act
        await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        _userRepositoryMock.Verify(
            r => r.CountAdminsAsync(It.IsAny<CancellationToken>()),
            Times.Once);
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(adminUser, It.IsAny<CancellationToken>()),
            Times.Once);
    }
    [Fact]
    public async Task Handle_SelfDeletion_ThrowsDomainException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: userId.ToString()); // Same user

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<DomainException>()).Which;

        exception.Message.Should().Be("Cannot delete your own account");

        // Verify user was NOT deleted
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_LastAdmin_ThrowsDomainException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var lastAdminUser = new UserBuilder()
            .WithId(userId)
            .WithEmail("last-admin@example.com")
            .AsAdmin()
            .Build();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(lastAdminUser);

        _userRepositoryMock
            .Setup(r => r.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1); // Only one admin

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<DomainException>()).Which;

        exception.Message.Should().Be("Cannot delete the last admin user");

        // Verify user was NOT deleted
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Handle_NonExistentUser_ThrowsDomainException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<DomainException>()).Which;

        exception.Message.Should().Contain($"User {userId} not found");

        // Verify delete was NOT called
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
    [Fact]
    public async Task Handle_AdminCountExactlyOne_PreventsDelete()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var adminUser = new UserBuilder()
            .WithId(userId)
            .AsAdmin()
            .Build();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(adminUser);

        _userRepositoryMock
            .Setup(r => r.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1); // Exactly 1 admin

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<DomainException>();
    }

    [Fact]
    public async Task Handle_AdminCountTwo_AllowsDelete()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var adminUser = new UserBuilder()
            .WithId(userId)
            .AsAdmin()
            .Build();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(adminUser);

        _userRepositoryMock
            .Setup(r => r.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(2); // 2 admins (can delete one)

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act
        await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert - Should succeed
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(adminUser, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Handle_RegularUser_DoesNotCheckAdminCount()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var regularUser = new UserBuilder()
            .WithId(userId)
            .Build(); // Regular user role

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(regularUser);

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act
        await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert - CountAdminsAsync should NOT be called for non-admin users
        _userRepositoryMock.Verify(
            r => r.CountAdminsAsync(It.IsAny<CancellationToken>()),
            Times.Never);
    }
    [Fact]
    public async Task Handle_WithCancellationToken_PassesToRepository()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var user = new UserBuilder()
            .WithId(userId)
            .Build();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        using var cts = new CancellationTokenSource();
        var cancellationToken = cts.Token;

        // Act
        await _handler.Handle(command, cancellationToken);

        // Assert
        _userRepositoryMock.Verify(
            r => r.GetByIdAsync(userId, cancellationToken),
            Times.Once);
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(user, cancellationToken),
            Times.Once);
        _unitOfWorkMock.Verify(
            u => u.SaveChangesAsync(cancellationToken),
            Times.Once);
    }

    // === VALIDATION FAILURE TESTS (Week 10-11: Validation branch coverage) ===

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Handle_EmptyUserId_ThrowsValidationException(string emptyUserId)
    {
        // Arrange
        var command = new DeleteUserCommand(
            UserId: emptyUserId,
            RequestingUserId: Guid.NewGuid().ToString());

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<Api.SharedKernel.Domain.Exceptions.ValidationException>();

        _userRepositoryMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Handle_EmptyRequestingUserId_ThrowsValidationException(string emptyRequestingUserId)
    {
        // Arrange
        var command = new DeleteUserCommand(
            UserId: Guid.NewGuid().ToString(),
            RequestingUserId: emptyRequestingUserId);

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<Api.SharedKernel.Domain.Exceptions.ValidationException>();

        _userRepositoryMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_InvalidUserIdGuid_ThrowsValidationException()
    {
        // Arrange
        var command = new DeleteUserCommand(
            UserId: "not-a-guid",
            RequestingUserId: Guid.NewGuid().ToString());

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<Api.SharedKernel.Domain.Exceptions.ValidationException>();

        _userRepositoryMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_InvalidRequestingUserIdGuid_ThrowsValidationException()
    {
        // Arrange
        var command = new DeleteUserCommand(
            UserId: Guid.NewGuid().ToString(),
            RequestingUserId: "not-a-guid");

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<Api.SharedKernel.Domain.Exceptions.ValidationException>();

        _userRepositoryMock.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Handle_UserNotFound_ThrowsDomainException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: Guid.NewGuid().ToString());

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<DomainException>();

        _userRepositoryMock.Verify(r => r.DeleteAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }
    #region #3873 — PROTEGGE: the last-privileged-account guard must include superadmin

    /// <summary>
    /// #3873 DoD 5 — superadmin as the subject. Trigger and counter disagreed: the trigger at
    /// DeleteUserCommandHandler.cs:49 was <c>Role.IsAdmin()</c> (exact match on "admin", since renamed
    /// <c>IsExactlyAdmin()</c>), while
    /// <c>CountAdminsAsync</c> counts <c>admin OR superadmin</c>. A lone superadmin was therefore
    /// counted as the last privileged account by the counter but never reached it. The trigger now names both roles.
    /// </summary>
    [Theory]
    [InlineData("admin")]
    [InlineData("superadmin")]  // #3873: was not guarded, the trigger was an exact match
    public async Task Handle_LastPrivilegedAccount_ThrowsDomainException(string roleValue)
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var user = new UserBuilder()
            .WithId(userId)
            .WithEmail($"last-{roleValue}@example.com")
            .WithRole(AuthRole.Parse(roleValue))
            .Build();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        // CountAdminsAsync counts admin OR superadmin: 1 means this account IS the last one.
        _userRepositoryMock
            .Setup(r => r.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act & Assert
        var act = () => _handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<DomainException>();

        _userRepositoryMock.Verify(
            r => r.DeleteAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _unitOfWorkMock.Verify(
            u => u.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// The good direction, which must stay green: with a second privileged account left the guard
    /// must not fire. Pins the boundary (<c>adminCount &lt;= 1</c>) so widening the trigger to
    /// superadmin does not become an over-block.
    /// </summary>
    [Theory]
    [InlineData("admin")]
    [InlineData("superadmin")]
    public async Task Handle_PrivilegedAccount_WithAnotherPrivilegedAccountLeft_DeletesSuccessfully(string roleValue)
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var user = new UserBuilder()
            .WithId(userId)
            .WithRole(AuthRole.Parse(roleValue))
            .Build();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _userRepositoryMock
            .Setup(r => r.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(2);

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act
        await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(user, It.IsAny<CancellationToken>()),
            Times.Once);
        _unitOfWorkMock.Verify(
            u => u.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Anti-widening net: the guard protects privileged accounts only. An unprivileged account is
    /// deletable even when a single admin remains in the system.
    /// </summary>
    [Theory]
    [InlineData("user")]
    [InlineData("editor")]
    [InlineData("creator")]
    public async Task Handle_UnprivilegedAccount_IsNotProtectedByTheLastAdminGuard(string roleValue)
    {
        // Arrange
        var userId = Guid.NewGuid();
        var requestingUserId = Guid.NewGuid();
        var user = new UserBuilder()
            .WithId(userId)
            .WithRole(AuthRole.Parse(roleValue))
            .Build();

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        // Even with a single admin left in the system, this account is not the one being protected.
        _userRepositoryMock
            .Setup(r => r.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var command = new DeleteUserCommand(
            UserId: userId.ToString(),
            RequestingUserId: requestingUserId.ToString());

        // Act
        await _handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        _userRepositoryMock.Verify(
            r => r.DeleteAsync(user, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion
}
