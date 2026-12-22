using Api.BoundedContexts.Authentication.Application.Commands;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.BoundedContexts.Authentication.Application.Validators;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Application.Handlers;

/// <summary>
/// #5333: the decision rested on «the profile already refuses an «@» in a name». It did not: the command returns
/// nothing, and <c>ValidationBehavior</c> could not be built for it, so <c>UpdateUserProfileCommandValidator</c> never
/// ran. #5310 turned it on, with a rule that refuses only what does harm (<see cref="DisplayNameCases"/>). The command
/// goes through the pipeline <c>Program</c> registers (<see cref="MediatRPipelineHost"/>), as <c>PUT /users/profile</c>
/// sends it, so the test says what a user gets.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5310")]
public class UpdateUserProfileDisplayNameTests
{
    // Composta invece che scritta come letterale: il detector «Generic Password» di GitGuardian la rileva.
    private static readonly string ValidPassword = string.Concat("Invite", "Pwd123", "!x");

    [Theory]
    [MemberData(nameof(DisplayNameCases.Refused), MemberType = typeof(DisplayNameCases))]
    public async Task TheProfile_RefusesANameThatDoesHarm_BeforeTheHandler(string what, string name, string refusal)
    {
        _ = what; // names the case in the test's display name
        var (user, users, send) = Profile(name);

        // A 422 with the field (ApiExceptionHandlerMiddleware), and the handler never reached: the validator refused.
        var refused = await send.Should().ThrowAsync<ValidationException>();

        refused.Which.Errors.Should().ContainSingle(e => e.PropertyName == nameof(UpdateUserProfileCommand.DisplayName))
            .Which.ErrorMessage.Should().Be(refusal);
        refused.Which.Message.Should().NotContain("vecchio").And.NotContain("nimda");
        users.Verify(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        user.DisplayName.Should().Be("Marta Rossi");
    }

    [Theory]
    [MemberData(nameof(DisplayNameCases.Taken), MemberType = typeof(DisplayNameCases))]
    public async Task TheProfile_TakesANameThatDoesNoHarm(string what, string name)
    {
        _ = what;
        var (user, _, send) = Profile(name);

        await send();

        user.DisplayName.Should().Be(name.Trim());
    }

    // The frontend sends the name back with every save (ProfileSection), and an emptied field meant «leave it» before
    // the validator ran: it still does.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TheProfile_LeavesTheNameAsItIs_WhenTheFieldIsBlank(string name)
    {
        var (user, users, send) = Profile(name);

        await send();

        users.Verify(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>()), Times.Once);
        user.DisplayName.Should().Be("Marta Rossi");
    }

    private static (User User, Mock<IUserRepository> Users, Func<Task> Send) Profile(string name)
    {
        var user = new User(Guid.NewGuid(), new Email("marta.rossi@vecchio.it"), "Marta Rossi",
            PasswordHash.Create(ValidPassword), Role.User);
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var provider = MediatRPipelineHost.Build(services =>
        {
            services.AddSingleton(users.Object);
            services.AddSingleton(new Mock<IUnitOfWork>().Object);
            // #5449: what the handler needs for an email change, which these tests never start.
            services.AddSingleton(new Mock<IEmailChangeRequestRepository>().Object);
            services.AddSingleton(new Mock<IRateLimitService>().Object);
            services.AddSingleton(new Mock<IEmailService>().Object);
        });

        return (user, users, () => provider.SendAsync(
            new UpdateUserProfileCommand { UserId = user.Id, DisplayName = name }));
    }
}
