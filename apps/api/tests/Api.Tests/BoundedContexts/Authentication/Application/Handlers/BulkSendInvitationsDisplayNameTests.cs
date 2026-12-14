using Api.BoundedContexts.Authentication.Application.Commands.Invitation;
using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.Tests.Constants;
using FluentAssertions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Application.Handlers;

/// <summary>
/// #5333: every row of the invitation CSV goes through <see cref="ProvisionAndInviteUserCommand"/>, whose validator
/// refuses a name with an «@». The double runs that validator as the pipeline does, so a refused row is the
/// validator's verdict; the row is reported without its name, which may be an address.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5333")]
public class BulkSendInvitationsDisplayNameTests
{
    [Fact]
    public async Task Handle_ARowWhoseNameHoldsAnAt_IsRefused_AndTheOthersAreInvited()
    {
        var sender = new Mock<ISender>();
        var invited = new List<string>();
        sender
            .Setup(s => s.Send(It.IsAny<ProvisionAndInviteUserCommand>(), It.IsAny<CancellationToken>()))
            .Returns<ProvisionAndInviteUserCommand, CancellationToken>((command, _) =>
            {
                new ProvisionAndInviteUserCommandValidator().ValidateAndThrow(command);
                invited.Add(command.DisplayName);
                return Task.FromResult(new InvitationDto(
                    Guid.NewGuid(), command.Email, command.Role, "Pending",
                    DateTime.UtcNow.AddDays(7), DateTime.UtcNow, null, command.InvitedByUserId));
            });
        var handler = new BulkSendInvitationsCommandHandler(sender.Object, NullLogger<BulkSendInvitationsCommandHandler>.Instance);
        const string csv = "email,role,displayName\nmarta@test.com,User,marta.rossi@casa.it\nanna@test.com,User,Anna Bianchi";

        var response = await handler.Handle(new BulkSendInvitationsCommand(csv, Guid.NewGuid()), CancellationToken.None);

        invited.Should().Equal("Anna Bianchi");
        var failure = response.Failed.Should().ContainSingle().Which;
        failure.Email.Should().Be("marta@test.com");
        failure.Error.Should().Be("Invalid email, role or display name").And.NotContain("casa");
    }
}
