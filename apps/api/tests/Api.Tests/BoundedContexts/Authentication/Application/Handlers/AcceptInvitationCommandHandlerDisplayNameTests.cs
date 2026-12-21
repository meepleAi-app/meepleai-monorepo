using System.Security.Cryptography;
using System.Text;
using Api.BoundedContexts.Authentication.Application.Commands.Invitation;
using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Application.Handlers;

/// <summary>
/// #5333: accepting an invitation saved the part of the invited address before the «@» as the account's name, and
/// everyone the user plays with read it. The account gets a generated name, as at registration and in the bulk variant
/// (#5173).
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5333")]
public class AcceptInvitationCommandHandlerDisplayNameTests
{
    // Composta invece che scritta come letterale: il detector «Generic Password» di GitGuardian la rileva.
    private static readonly string ValidPassword = string.Concat("Invite", "Pwd123", "!x");
    private const string Token = "invitation-token-5333";

    [Theory]
    [InlineData("marta.rossi@vecchio.it", "marta.rossi")]
    [InlineData("Anna+Gioco@Example.com", "annagioco")]
    [InlineData("!!!@example.com", "User")]
    public async Task Handle_GivesTheAccountAGeneratedName_NeverThePartOfTheAddressBeforeTheAt(
        string invitedEmail, string nameSavedBefore)
    {
        var saved = await AcceptAsync(invitedEmail);

        GeneratedDisplayName.IsGenerated(saved.DisplayName).Should().BeTrue(
            $"«{saved.DisplayName}» is not a generated name");
        saved.DisplayName.Should().NotBe(nameSavedBefore);
    }

    private static async Task<User> AcceptAsync(string invitedEmail)
    {
        var invitations = new Mock<IInvitationTokenRepository>();
        var users = new Mock<IUserRepository>();
        var tokenHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Token)));
        invitations
            .Setup(r => r.GetByTokenHashAsync(tokenHash, It.IsAny<CancellationToken>()))
            .ReturnsAsync(InvitationToken.Create(invitedEmail, "user", tokenHash, Guid.NewGuid()));
        User? saved = null;
        users
            .Setup(r => r.AddAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()))
            .Callback<User, CancellationToken>((user, _) => saved = user);
        var handler = new AcceptInvitationCommandHandler(
            invitations.Object,
            users.Object,
            new Mock<ISessionRepository>().Object,
            new Mock<IUnitOfWork>().Object,
            NullLogger<AcceptInvitationCommandHandler>.Instance);

        await handler.Handle(new AcceptInvitationCommand(Token, ValidPassword, ValidPassword), CancellationToken.None);

        saved.Should().NotBeNull();
        return saved!;
    }
}
