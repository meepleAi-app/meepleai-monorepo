using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.Administration.Application.Queries;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.SharedKernel.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.SharedKernel.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using Api.Tests.Constants;

namespace Api.Tests.Administration.AutoConfiguration;

[Trait("Category", TestCategories.Unit)]

public sealed class SeedAdminUserCommandHandlerTests
{
    private readonly Mock<IUserRepository> _userRepositoryMock;
    private readonly Mock<IUserAiConsentRepository> _consentRepositoryMock;
    private readonly Mock<IUnitOfWork> _unitOfWorkMock;
    private readonly Mock<IConfiguration> _configurationMock;
    private readonly Mock<ILogger<SeedAdminUserCommandHandler>> _loggerMock;
    private readonly SeedAdminUserCommandHandler _handler;

    public SeedAdminUserCommandHandlerTests()
    {
        _userRepositoryMock = new Mock<IUserRepository>();
        _consentRepositoryMock = new Mock<IUserAiConsentRepository>();
        _unitOfWorkMock = new Mock<IUnitOfWork>();
        _configurationMock = new Mock<IConfiguration>();
        _loggerMock = new Mock<ILogger<SeedAdminUserCommandHandler>>();

        _handler = new SeedAdminUserCommandHandler(
            _userRepositoryMock.Object,
            _consentRepositoryMock.Object,
            _unitOfWorkMock.Object,
            _configurationMock.Object,
            _loggerMock.Object
        );
    }

    [Fact]
    public async Task Handle_WhenAdminUserExists_ShouldSkipSeed()
    {
        // Arrange
        _userRepositoryMock
            .Setup(x => x.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var command = new SeedAdminUserCommand();

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _userRepositoryMock.Verify(
            x => x.AddAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()),
            Times.Never
        );

        _unitOfWorkMock.Verify(
            x => x.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Handle_WhenNoAdminExists_ShouldCreateAdminUser()
    {
        // Arrange
        _userRepositoryMock
            .Setup(x => x.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        _configurationMock.Setup(x => x["INITIAL_ADMIN_EMAIL"]).Returns("admin@test.com");
        _configurationMock.Setup(x => x["ADMIN_PASSWORD"]).Returns("UnusualAdm123!");
        _configurationMock.Setup(x => x["INITIAL_ADMIN_DISPLAY_NAME"]).Returns("Test Admin");

        var command = new SeedAdminUserCommand();

        // Act
        await _handler.Handle(command, CancellationToken.None);

        // Assert
        _userRepositoryMock.Verify(
            x => x.AddAsync(It.Is<User>(u =>
                u.Email.Value == "admin@test.com" &&
                u.DisplayName == "Test Admin" &&
                u.Role == Role.SuperAdmin
            ), It.IsAny<CancellationToken>()),
            Times.Once
        );

        _unitOfWorkMock.Verify(
            x => x.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task Handle_WhenEmailNotConfigured_ShouldThrowInvalidOperationException()
    {
        // Arrange
        _userRepositoryMock
            .Setup(x => x.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        _configurationMock.Setup(x => x["INITIAL_ADMIN_EMAIL"]).Returns((string?)null);

        // Clear env var fallback so handler sees null from both sources
        var previousValue = Environment.GetEnvironmentVariable("INITIAL_ADMIN_EMAIL");
        Environment.SetEnvironmentVariable("INITIAL_ADMIN_EMAIL", null);

        var command = new SeedAdminUserCommand();

        try
        {
            // Act & Assert
            var act = async () => await _handler.Handle(command, CancellationToken.None);
            await act.Should().ThrowAsync<InvalidOperationException>();
        }
        finally
        {
            // Restore
            Environment.SetEnvironmentVariable("INITIAL_ADMIN_EMAIL", previousValue);
        }
    }

    [Fact]
    public async Task Handle_WhenPasswordTooShort_ShouldThrowInvalidOperationException()
    {
        // Arrange
        _userRepositoryMock
            .Setup(x => x.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        _configurationMock.Setup(x => x["INITIAL_ADMIN_EMAIL"]).Returns("admin@test.com");
        _configurationMock.Setup(x => x["ADMIN_PASSWORD"]).Returns("Short1");

        var command = new SeedAdminUserCommand();

        // Act & Assert
        var act2 = async () => await _handler.Handle(command, CancellationToken.None);
        var exception = (await act2.Should().ThrowAsync<InvalidOperationException>()).Which;

        exception.Message.Should().Contain("at least 12 characters");
    }

    [Fact]
    public async Task Handle_WhenPasswordMissingUppercase_ShouldThrowInvalidOperationException()
    {
        // Arrange
        _userRepositoryMock
            .Setup(x => x.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        _configurationMock.Setup(x => x["INITIAL_ADMIN_EMAIL"]).Returns("admin@test.com");
        _configurationMock.Setup(x => x["ADMIN_PASSWORD"]).Returns("lowercase123");

        var command = new SeedAdminUserCommand();

        // Act & Assert
        var act3 = async () => await _handler.Handle(command, CancellationToken.None);
        var exception = (await act3.Should().ThrowAsync<InvalidOperationException>()).Which;

        exception.Message.Should().Contain("uppercase letter");
    }

    [Fact]
    public async Task Handle_WhenPasswordMissingDigit_ShouldThrowInvalidOperationException()
    {
        // Arrange
        _userRepositoryMock
            .Setup(x => x.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);

        _configurationMock.Setup(x => x["INITIAL_ADMIN_EMAIL"]).Returns("admin@test.com");
        _configurationMock.Setup(x => x["ADMIN_PASSWORD"]).Returns("NoDigitPasswd");

        var command = new SeedAdminUserCommand();

        // Act & Assert
        var act4 = async () => await _handler.Handle(command, CancellationToken.None);
        var exception = (await act4.Should().ThrowAsync<InvalidOperationException>()).Which;

        exception.Message.Should().Contain("digit");
    }

    // #5383: the admin's name is shown to other users. One with an «@», empty or blank becomes a generated name, with a
    // warning that does not repeat it; the seed goes on, since a throw here leaves the API without an admin.
    [Theory]
    [InlineData("admin@example.com")]
    [InlineData("Admin (admin@example.com)")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Handle_WhenTheDisplayNameIsBlankOrHasAnAt_SeedsAGeneratedName_AndWarnsWithoutTheValue(string configured)
    {
        var seeded = await SeedWithDisplayNameAsync(configured);

        GeneratedDisplayName.IsGenerated(seeded.DisplayName).Should().BeTrue($"«{configured}» was configured");
        var warnings = Logged(LogLevel.Warning);
        warnings.Should().ContainSingle().Which.Should().Contain(seeded.DisplayName);
        // The message names the «'@'» it refuses; the configured address must not follow it into the log.
        warnings.Single().Should().NotContain("example.com");
        _unitOfWorkMock.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("Test Admin")]
    [InlineData("José Ñúñez")]
    public async Task Handle_WhenTheDisplayNameHasNoAt_KeepsIt_WithoutAWarning(string configured)
    {
        var seeded = await SeedWithDisplayNameAsync(configured);

        seeded.DisplayName.Should().Be(configured);
        Logged(LogLevel.Warning).Should().BeEmpty();
    }

    private async Task<User> SeedWithDisplayNameAsync(string displayName)
    {
        _userRepositoryMock
            .Setup(x => x.CountAdminsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(0);
        _configurationMock.Setup(x => x["INITIAL_ADMIN_EMAIL"]).Returns("admin@test.com");
        _configurationMock.Setup(x => x["ADMIN_PASSWORD"]).Returns("UnusualAdm123!");
        _configurationMock.Setup(x => x["INITIAL_ADMIN_DISPLAY_NAME"]).Returns(displayName);
        User? added = null;
        _userRepositoryMock
            .Setup(x => x.AddAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .Callback<User, CancellationToken>((user, _) => added = user)
            .Returns(Task.CompletedTask);

        await _handler.Handle(new SeedAdminUserCommand(), CancellationToken.None);

        return added ?? throw new InvalidOperationException("No admin was added");
    }

    private List<string> Logged(LogLevel level) =>
        _loggerMock.Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log) && (LogLevel)i.Arguments[0] == level)
            .Select(i => i.Arguments[2]?.ToString() ?? string.Empty)
            .ToList();
}
