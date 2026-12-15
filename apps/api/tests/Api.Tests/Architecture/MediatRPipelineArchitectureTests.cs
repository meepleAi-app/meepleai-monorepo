using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.Authentication.Application.Attributes;
using Api.BoundedContexts.Authentication.Application.Behaviors;
using Api.BoundedContexts.Authentication.Application.Commands;
using Api.Extensions;
using Api.SharedKernel.Application.Behaviors;
using Api.Tests.Constants;
using FluentAssertions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5310: every validator registered for a request runs, and so does every <c>[RequireTwoFactor]</c>.
/// <para>
/// For a request MediatR asks the container for <c>IPipelineBehavior&lt;TRequest, TResponse&gt;</c>, with
/// <c>TResponse</c> = <see cref="MediatR.Unit"/> for a command without a response, and the container closes each open behavior
/// on those two types. When a behavior's constraint does not hold (it was <c>where TRequest : IRequest&lt;TResponse&gt;</c>,
/// and <see cref="IRequest"/> is not <c>IRequest&lt;Unit&gt;</c>) the container leaves it out without a word, even with
/// <c>ValidateOnBuild</c>: the validators of every command without a response were registered, passed their own tests,
/// and never ran; the 2FA was never asked on <c>DeleteUserCommand</c> and <c>ResetUserPasswordCommand</c>.
/// </para>
/// <para>
/// The check is the container's: <see cref="Type.MakeGenericType"/> on the two types, which throws where the container
/// skips. It reads the registrations <c>Program</c> makes (<c>AddFluentValidation</c>, <c>AddMediatRPipeline</c>), not a
/// copy of them.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("Issue", "5310")]
public sealed class MediatRPipelineArchitectureTests
{
    private static readonly IReadOnlyList<ServiceDescriptor> Registrations = Register();

    private static IReadOnlyList<ServiceDescriptor> Register()
    {
        var services = new ServiceCollection();
        services.AddFluentValidation();
        services.AddMediatRPipeline(licenseKey: null);
        return services.ToList();
    }

    [Fact]
    public void EveryValidatorOfARequest_IsReachedByTheValidationBehavior()
    {
        var validated = Registrations
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IValidator<>))
            .Select(d => d.ServiceType.GetGenericArguments()[0])
            .Where(t => typeof(IBaseRequest).IsAssignableFrom(t))
            .Distinct()
            .ToList();

        // Not vacuous: the commands without a response the defect hid are among them.
        validated.Should().Contain([typeof(UpdateUserProfileCommand), typeof(DeleteUserCommand)]);
        IsInThePipeline(typeof(ValidationBehavior<,>)).Should().BeTrue();

        var unreached = validated
            .Where(request => !Closes(typeof(ValidationBehavior<,>), request))
            .Select(request => $"{request.FullName} -> {ResponseOf(request).Name}")
            .Order(StringComparer.Ordinal);

        string.Join(Environment.NewLine, unreached).Should().BeEmpty(
            "the container leaves out a behavior it cannot close on (request, response), so the validators of these " +
            "requests never run; constrain ValidationBehavior to IBaseRequest");
    }

    [Fact]
    public void TheValidatorsOfStreamingRequests_AreTheKnownGap()
    {
        // A streaming request (IStreamRequest) is not an IBaseRequest, and no IStreamPipelineBehavior is registered: it
        // goes through no behavior, so its validator does not run either. #5387 decides how to turn it on. Until then
        // the list is closed, so a new one shows up here and not in production.
        var streamed = Registrations
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IValidator<>))
            .Select(d => d.ServiceType.GetGenericArguments()[0])
            .Where(t => t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IStreamRequest<>)))
            .Select(t => t.Name)
            .Distinct()
            .Order(StringComparer.Ordinal);

        streamed.Should().Equal(["PlaygroundChatCommand"],
            "a validator of a streaming request does not run (#5387): write the rule in the handler, or turn on a " +
            "stream behavior and remove the request from this list");
    }

    [Fact]
    public void EveryRequestThatRequiresTwoFactor_IsReachedByTheTwoFactorBehavior()
    {
        var decorated = typeof(Program).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<RequireTwoFactorAttribute>() is not null)
            .ToList();

        decorated.Should().Contain([typeof(DeleteUserCommand), typeof(ResetUserPasswordCommand)]);
        IsInThePipeline(typeof(TwoFactorEnforcementBehavior<,>)).Should().BeTrue();

        var unguarded = decorated
            .Where(request => !typeof(IBaseRequest).IsAssignableFrom(request)
                || !Closes(typeof(TwoFactorEnforcementBehavior<,>), request))
            .Select(request => request.FullName)
            .Order(StringComparer.Ordinal);

        string.Join(Environment.NewLine, unguarded).Should().BeEmpty(
            "[RequireTwoFactor] is read by TwoFactorEnforcementBehavior only, so on a type MediatR does not send, or on " +
            "a request the behavior cannot be closed on, it guards nothing");
    }

    [Fact]
    public void TheValidationBehavior_IsTheOutermost()
    {
        // A refused input stops the request before the audit, the 2FA audit row or a rate-limit slot are spent on it.
        var behaviors = Registrations
            .Where(d => d.ServiceType == typeof(IPipelineBehavior<,>))
            .Select(d => d.ImplementationType)
            .ToList();

        behaviors.Should().NotBeEmpty();
        behaviors[0].Should().Be(typeof(ValidationBehavior<,>));
    }

    private static bool IsInThePipeline(Type openBehavior) =>
        Registrations.Any(d => d.ServiceType == typeof(IPipelineBehavior<,>) && d.ImplementationType == openBehavior);

    private static Type ResponseOf(Type request) =>
        request.GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))
            .Select(i => i.GetGenericArguments()[0])
            .SingleOrDefault() ?? typeof(MediatR.Unit);

    private static bool Closes(Type openBehavior, Type request)
    {
        try
        {
            openBehavior.MakeGenericType(request, ResponseOf(request));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
