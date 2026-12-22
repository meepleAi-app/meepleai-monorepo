using Api.BoundedContexts.Authentication.Application.Commands;
using Api.BoundedContexts.Authentication.Application.Commands.EmailChange;
using Api.BoundedContexts.Authentication.Application.Queries;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.SharedKernel.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Middleware.Exceptions;
using Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using FluentAssertions;
using Api.Tests.Constants;

namespace Api.Tests.BoundedContexts.Authentication.Application;

/// <summary>
/// Application layer tests for user profile management handlers.
/// Tests handler logic with mocked dependencies.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class UserProfileHandlerTests
{
    private const string TestPassword = "UniqueT3stPwd!";

    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<IUnitOfWork> _unitOfWorkMock;
    private readonly Mock<IEmailChangeRequestRepository> _emailChangeRequestsMock;
    private readonly Mock<IRateLimitService> _rateLimitMock;
    private readonly Mock<IEmailService> _emailServiceMock;
    private readonly List<EmailChangeRequest> _addedRequests = [];

    public UserProfileHandlerTests()
    {
        _userRepositoryMock = new Mock<IUserRepository>();
        _unitOfWorkMock = new Mock<IUnitOfWork>();
        _emailChangeRequestsMock = new Mock<IEmailChangeRequestRepository>();
        _emailChangeRequestsMock
            .Setup(r => r.GetOpenByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _emailChangeRequestsMock
            .Setup(r => r.AddAsync(It.IsAny<EmailChangeRequest>(), It.IsAny<CancellationToken>()))
            .Callback<EmailChangeRequest, CancellationToken>((request, _) => _addedRequests.Add(request))
            .Returns(Task.CompletedTask);
        _rateLimitMock = new Mock<IRateLimitService>();
        _rateLimitMock
            .Setup(r => r.CheckRateLimitAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<double>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RateLimitResult(true, 4, 0));
        _emailServiceMock = new Mock<IEmailService>();
    }

    private UpdateUserProfileCommandHandler NewUpdateHandler() => new(
        _userRepositoryMock.Object,
        _emailChangeRequestsMock.Object,
        _unitOfWorkMock.Object,
        _rateLimitMock.Object,
        _emailServiceMock.Object,
        TimeProvider.System,
        NullLogger<UpdateUserProfileCommandHandler>.Instance);

    private GetUserProfileQueryHandler NewProfileHandler() => new(
        _userRepositoryMock.Object,
        _emailChangeRequestsMock.Object,
        TimeProvider.System);
    [Fact]
    public async Task GetUserProfile_UserExists_ReturnsProfileDto()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var handler = NewProfileHandler();
        var query = new GetUserProfileQuery { UserId = userId };

        // Act
        var result = await handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().Be(userId);
        result.Email.Should().Be(user.Email.Value);
        result.DisplayName.Should().Be(user.DisplayName);
        result.Role.Should().Be(user.Role.Value);
        result.HasPassword.Should().BeTrue();
        result.PendingEmail.Should().BeNull();
    }

    // #5449: the profile says whether the account has a password to ask for, and what address is waiting.
    [Fact]
    [Trait("Issue", "5449")]
    public async Task GetUserProfile_CarriesTheWaitingAddress_AndWhetherThereIsAPassword()
    {
        var userId = Guid.NewGuid();
        var user = User.CreateForOAuth(
            userId, new Email("oauth@example.com"), "OAuth User", Role.User, tier: null, "google", TimeProvider.System);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _emailChangeRequestsMock
            .Setup(r => r.GetPendingNewEmailAsync(userId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("waiting@example.com");

        var result = await NewProfileHandler().Handle(new GetUserProfileQuery { UserId = userId }, TestContext.Current.CancellationToken);

        result!.Email.Should().Be("oauth@example.com");
        result.PendingEmail.Should().Be("waiting@example.com");
        result.HasPassword.Should().BeFalse();
    }

    [Fact]
    public async Task GetUserProfile_UserNotFound_ReturnsNull()
    {
        // Arrange
        var userId = Guid.NewGuid();
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var handler = NewProfileHandler();
        var query = new GetUserProfileQuery { UserId = userId };

        // Act
        var result = await handler.Handle(query, TestContext.Current.CancellationToken);

        // Assert
        result.Should().BeNull();
    }
    [Fact]
    public async Task UpdateProfile_DisplayNameOnly_UpdatesSuccessfully()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var handler = NewUpdateHandler();
        var command = new UpdateUserProfileCommand
        {
            UserId = userId,
            DisplayName = "New Display Name",
            Email = null
        };

        // Act
        await handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        user.DisplayName.Should().Be("New Display Name");
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // #5449: a new address with the password does not move the account; it starts a change, and both mails go out.
    [Fact]
    [Trait("Issue", "5449")]
    public async Task UpdateProfile_NewEmailWithThePassword_StaysOnTheOldAddress_AndStartsAChange()
    {
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _userRepositoryMock
            .Setup(r => r.ExistsByEmailAsync(It.IsAny<Email>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        user.VerifyEmail();

        var result = await NewUpdateHandler().Handle(
            new UpdateUserProfileCommand { UserId = userId, Email = "NewEmail@test.com", CurrentPassword = TestPassword },
            TestContext.Current.CancellationToken);

        result.EmailChangePending.Should().BeTrue();
        user.Email.Value.Should().Be("test@example.com", "the account moves only when the new address confirms");
        user.EmailVerified.Should().BeTrue("the old address keeps the verification it had");
        var request = _addedRequests.Should().ContainSingle().Which;
        request.CurrentEmail.Should().Be("test@example.com");
        request.NewEmail.Should().Be("newemail@test.com");
        request.UserId.Should().Be(userId);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _emailServiceMock.Verify(e => e.SendEmailChangeNoticeEmailAsync(
            "test@example.com", It.IsAny<string>(), "newemail@test.com", It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        _emailServiceMock.Verify(e => e.SendEmailChangeConfirmationEmailAsync(
            "newemail@test.com", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // #5449: the address of another account gets the same answer and the same request; only the confirmation is not sent.
    [Fact]
    [Trait("Issue", "5449")]
    public async Task UpdateProfile_EmailOfAnotherAccount_AnswersTheSame_AndSendsNoConfirmation()
    {
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _userRepositoryMock
            .Setup(r => r.ExistsByEmailAsync(It.IsAny<Email>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await NewUpdateHandler().Handle(
            new UpdateUserProfileCommand { UserId = userId, Email = "existing@test.com", CurrentPassword = TestPassword },
            TestContext.Current.CancellationToken);

        result.EmailChangePending.Should().BeTrue();
        _addedRequests.Should().ContainSingle();
        _emailServiceMock.Verify(e => e.SendEmailChangeNoticeEmailAsync(
            "test@example.com", It.IsAny<string>(), "existing@test.com", It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        _emailServiceMock.Verify(e => e.SendEmailChangeConfirmationEmailAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [Trait("Issue", "5449")]
    [InlineData(null, EmailChangeErrorCodes.CurrentPasswordRequired)]
    [InlineData("", EmailChangeErrorCodes.CurrentPasswordRequired)]
    [InlineData("NotThePassword1!", EmailChangeErrorCodes.CurrentPasswordIncorrect)]
    public async Task UpdateProfile_NewEmailWithoutTheRightPassword_IsRefused_AndNothingIsStarted(string? password, string code)
    {
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var act = () => NewUpdateHandler().Handle(
            new UpdateUserProfileCommand { UserId = userId, Email = "new@test.com", CurrentPassword = password },
            TestContext.Current.CancellationToken);

        var refusal = (await act.Should().ThrowAsync<HttpException>()).Which;
        refusal.StatusCode.Should().Be(400);
        refusal.ErrorCode.Should().Be(code);
        _addedRequests.Should().BeEmpty();
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
        _emailServiceMock.VerifyNoOtherCalls();
    }

    // #5449: an account made with OAuth alone has no password to ask for.
    [Fact]
    [Trait("Issue", "5449")]
    public async Task UpdateProfile_AccountWithoutAPassword_StartsTheChangeWithoutOne()
    {
        var userId = Guid.NewGuid();
        var user = User.CreateForOAuth(
            userId, new Email("oauth@example.com"), "OAuth User", Role.User, tier: null, "google", TimeProvider.System);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await NewUpdateHandler().Handle(
            new UpdateUserProfileCommand { UserId = userId, Email = "new@test.com" },
            TestContext.Current.CancellationToken);

        result.EmailChangePending.Should().BeTrue();
        user.Email.Value.Should().Be("oauth@example.com");
        _addedRequests.Should().ContainSingle();
    }

    // #5449: the same address, in another case, is not a change: no password, no request, no mail.
    [Fact]
    [Trait("Issue", "5449")]
    public async Task UpdateProfile_TheSameAddressAgain_ChangesNothing()
    {
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await NewUpdateHandler().Handle(
            new UpdateUserProfileCommand { UserId = userId, Email = " TEST@example.com ", DisplayName = "Renamed" },
            TestContext.Current.CancellationToken);

        result.EmailChangePending.Should().BeFalse();
        user.DisplayName.Should().Be("Renamed");
        _addedRequests.Should().BeEmpty();
        _rateLimitMock.VerifyNoOtherCalls();
        _emailServiceMock.VerifyNoOtherCalls();
    }

    // #5449: a later request voids the open ones, so only the last link works.
    [Fact]
    [Trait("Issue", "5449")]
    public async Task UpdateProfile_ASecondChange_SupersedesTheOpenOne()
    {
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);
        var earlier = EmailChangeRequest.Create(userId, "test@example.com", "first@test.com", "confirm-hash", "cancel-hash", DateTime.UtcNow);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _emailChangeRequestsMock
            .Setup(r => r.GetOpenByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([earlier]);

        await NewUpdateHandler().Handle(
            new UpdateUserProfileCommand { UserId = userId, Email = "second@test.com", CurrentPassword = TestPassword },
            TestContext.Current.CancellationToken);

        earlier.SupersededAt.Should().NotBeNull();
        earlier.IsOpen.Should().BeFalse();
        _emailChangeRequestsMock.Verify(r => r.UpdateAsync(earlier, It.IsAny<CancellationToken>()), Times.Once);
        _addedRequests.Should().ContainSingle().Which.NewEmail.Should().Be("second@test.com");
    }

    // #5449: the limit comes before the password, so it also bounds password guesses through this route.
    [Fact]
    [Trait("Issue", "5449")]
    public async Task UpdateProfile_OverTheLimit_IsRefusedBeforeThePasswordIsChecked()
    {
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _rateLimitMock
            .Setup(r => r.CheckRateLimitAsync($"email_change:{userId}", UpdateUserProfileCommandHandler.MaxEmailChangesPerHour, It.IsAny<double>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RateLimitResult(false, 0, 600));

        var act = () => NewUpdateHandler().Handle(
            new UpdateUserProfileCommand { UserId = userId, Email = "new@test.com", CurrentPassword = "NotThePassword1!" },
            TestContext.Current.CancellationToken);

        var refusal = (await act.Should().ThrowAsync<TooManyRequestsException>()).Which;
        refusal.ErrorCode.Should().Be(EmailChangeErrorCodes.RateLimited);
        _addedRequests.Should().BeEmpty();
    }

    // #5449: a mail that cannot be sent does not change the answer: the request is stored and the user can ask again.
    [Fact]
    [Trait("Issue", "5449")]
    public async Task UpdateProfile_AMailThatFails_DoesNotChangeTheAnswer()
    {
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);
        _emailServiceMock
            .Setup(e => e.SendEmailChangeConfirmationEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("smtp down"));

        var result = await NewUpdateHandler().Handle(
            new UpdateUserProfileCommand { UserId = userId, Email = "new@test.com", CurrentPassword = TestPassword },
            TestContext.Current.CancellationToken);

        result.EmailChangePending.Should().BeTrue();
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateProfile_UserNotFound_ThrowsDomainException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var handler = NewUpdateHandler();
        var command = new UpdateUserProfileCommand
        {
            UserId = userId,
            DisplayName = "New Name",
            Email = null
        };

        // Act & Assert
        var act = () =>
            handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<DomainException>()).Which;
        exception.Message.Should().Contain("User not found");
    }
    [Fact]
    public async Task ChangePassword_CorrectCurrentPassword_ChangesSuccessfully()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var currentPassword = "OldUnusualPwd123!";
        var user = CreateTestUser(userId, currentPassword);

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var handler = new ChangePasswordCommandHandler(_userRepositoryMock.Object, Mock.Of<Api.BoundedContexts.Authentication.Infrastructure.Persistence.ISessionRepository>(), _unitOfWorkMock.Object, Mock.Of<Api.BoundedContexts.SecurityAudit.Application.Services.IAuditLogger>());
        var command = new ChangePasswordCommand
        {
            UserId = userId,
            CurrentPassword = currentPassword,
            NewPassword = "NewUnusualPwd456!"
        };

        // Act
        await handler.Handle(command, TestContext.Current.CancellationToken);

        // Assert
        user.VerifyPassword("NewUnusualPwd456!").Should().BeTrue();
        user.VerifyPassword(currentPassword).Should().BeFalse();
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ChangePassword_IncorrectCurrentPassword_ThrowsDomainException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId, "OldUnusualPwd123!");

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var handler = new ChangePasswordCommandHandler(_userRepositoryMock.Object, Mock.Of<Api.BoundedContexts.Authentication.Infrastructure.Persistence.ISessionRepository>(), _unitOfWorkMock.Object, Mock.Of<Api.BoundedContexts.SecurityAudit.Application.Services.IAuditLogger>());
        var command = new ChangePasswordCommand
        {
            UserId = userId,
            CurrentPassword = "WrongPassword!",
            NewPassword = "NewUnusualPwd456!"
        };

        // Act & Assert
        var act = () =>
            handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<DomainException>()).Which;
        exception.Message.Should().Contain("Current password is incorrect");
    }

    [Fact]
    public async Task ChangePassword_EmptyNewPassword_ThrowsValidationException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = CreateTestUser(userId);

        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var handler = new ChangePasswordCommandHandler(_userRepositoryMock.Object, Mock.Of<Api.BoundedContexts.Authentication.Infrastructure.Persistence.ISessionRepository>(), _unitOfWorkMock.Object, Mock.Of<Api.BoundedContexts.SecurityAudit.Application.Services.IAuditLogger>());
        var command = new ChangePasswordCommand
        {
            UserId = userId,
            CurrentPassword = "OldUnusualPwd123!",
            NewPassword = ""
        };

        // Act & Assert
        var act = () =>
            handler.Handle(command, TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    public async Task ChangePassword_UserNotFound_ThrowsDomainException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        _userRepositoryMock
            .Setup(r => r.GetByIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var handler = new ChangePasswordCommandHandler(_userRepositoryMock.Object, Mock.Of<Api.BoundedContexts.Authentication.Infrastructure.Persistence.ISessionRepository>(), _unitOfWorkMock.Object, Mock.Of<Api.BoundedContexts.SecurityAudit.Application.Services.IAuditLogger>());
        var command = new ChangePasswordCommand
        {
            UserId = userId,
            CurrentPassword = "OldUnusualPwd123!",
            NewPassword = "NewUnusualPwd456!"
        };

        // Act & Assert
        var act = () =>
            handler.Handle(command, TestContext.Current.CancellationToken);
        var exception = (await act.Should().ThrowAsync<DomainException>()).Which;
        exception.Message.Should().Contain("User not found");
    }
    private static User CreateTestUser(Guid? userId = null, string password = "UniqueT3stPwd!")
    {
        return new User(
            id: userId ?? Guid.NewGuid(),
            email: new Email("test@example.com"),
            displayName: "Test User",
            passwordHash: PasswordHash.Create(password),
            role: Role.User
        );
    }
}
