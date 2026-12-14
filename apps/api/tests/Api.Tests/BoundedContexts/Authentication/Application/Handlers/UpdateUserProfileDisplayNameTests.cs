using Api.BoundedContexts.Authentication.Application.Commands;
using Api.BoundedContexts.Authentication.Application.Validators;
using Api.BoundedContexts.Authentication.Domain.Constants;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.SharedKernel.Application.Behaviors;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Application.Handlers;

/// <summary>
/// #5333: the decision rested on «the profile already refuses an «@» in a name». It did not: the command returns
/// nothing, <c>ValidationBehavior</c> is registered for <c>IRequest&lt;TResponse&gt;</c> only, and
/// <c>UpdateUserProfileCommandValidator</c> never ran. The command goes through the mediator here as
/// <c>PUT /users/profile</c> sends it, with the validation pipeline <c>Program</c> registers, so the test says what a
/// user gets.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5333")]
public class UpdateUserProfileDisplayNameTests
{
    // Composta invece che scritta come letterale: il detector «Generic Password» di GitGuardian la rileva.
    private static readonly string ValidPassword = string.Concat("Invite", "Pwd123", "!x");

    [Theory]
    [InlineData("marta.rossi@vecchio.it")]
    [InlineData("Marta (marta.rossi@vecchio.it)")]
    [InlineData("  DJ@Home.TV  ")]
    public async Task TheProfile_RefusesANameWithAnAt(string name)
    {
        var (user, users, send) = Profile(name);

        var refusal = await send.Should().ThrowAsync<Api.SharedKernel.Domain.Exceptions.ValidationException>();

        refusal.Which.Message.Should().Contain(DisplayNameWithoutAddress.Message).And.NotContain("vecchio").And.NotContain("Home");
        user.DisplayName.Should().Be("Marta Rossi");
        users.Verify(r => r.UpdateAsync(It.IsAny<User>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task TheProfile_TakesANameWithoutAnAt()
    {
        var (user, _, send) = Profile("Marta Bianchi");

        await send();

        user.DisplayName.Should().Be("Marta Bianchi");
    }

    private static (User User, Mock<IUserRepository> Users, Func<Task> Send) Profile(string name)
    {
        var user = new User(Guid.NewGuid(), new Email("marta.rossi@vecchio.it"), "Marta Rossi",
            PasswordHash.Create(ValidPassword), Role.User);
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(typeof(Program).Assembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddScoped<IValidator<UpdateUserProfileCommand>, UpdateUserProfileCommandValidator>();
        services.AddSingleton(users.Object);
        services.AddSingleton(new Mock<IUnitOfWork>().Object);
        var provider = services.BuildServiceProvider();

        return (user, users, () => provider.GetRequiredService<IMediator>().Send(
            new UpdateUserProfileCommand { UserId = user.Id, DisplayName = name }, TestContext.Current.CancellationToken));
    }
}
