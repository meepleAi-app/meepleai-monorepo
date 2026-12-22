using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.Authentication.Application.Attributes;
using Api.BoundedContexts.Authentication.Application.Behaviors;
using Api.BoundedContexts.Authentication.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Commands;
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
/// #5310: every validator registered for a request runs, and so does every <c>[RequireTwoFactor]</c>; #5387: the
/// validators of streaming requests too.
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

        // Not vacuous: the commands without a response the defect hid are among them. (UpdateUserProfileCommand was one
        // until #5449 gave it a response.)
        validated.Should().Contain([typeof(ChangePasswordCommand), typeof(DeleteUserCommand)]);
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
    [Trait("Issue", "5387")]
    public void EveryValidatorOfAStreamingRequest_IsReachedByTheStreamValidationBehavior()
    {
        // A streaming request (IStreamRequest) is not an IBaseRequest: MediatR sends it through the stream pipeline,
        // which none of the request behaviors reaches. Until #5387 that pipeline was empty, and the validator of the
        // playground chat never ran. The check is the container's again: MakeGenericType on (request, item).
        var streamed = Registrations
            .Where(d => d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IValidator<>))
            .Select(d => d.ServiceType.GetGenericArguments()[0])
            .Where(t => StreamItemOf(t) is not null)
            .Distinct()
            .ToList();

        streamed.Should().Contain(typeof(PlaygroundChatCommand), "the playground chat is the request #5387 is about");
        Registrations.Should().Contain(
            d => d.ServiceType == typeof(IStreamPipelineBehavior<,>) && d.ImplementationType == typeof(StreamValidationBehavior<,>),
            "the validators of streaming requests run only if the stream behavior is in the pipeline");

        var unreached = streamed
            .Where(request => !ClosesStream(request))
            .Select(request => request.FullName)
            .Order(StringComparer.Ordinal);

        string.Join(Environment.NewLine, unreached).Should().BeEmpty(
            "the container leaves out a stream behavior it cannot close on (request, item), so the validators of these "
            + "streaming requests never run; do not constrain StreamValidationBehavior to IBaseRequest");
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

    private static Type? StreamItemOf(Type request) =>
        request.GetInterfaces()
            .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IStreamRequest<>))
            .Select(i => i.GetGenericArguments()[0])
            .SingleOrDefault();

    private static bool ClosesStream(Type request)
    {
        try
        {
            typeof(StreamValidationBehavior<,>).MakeGenericType(request, StreamItemOf(request)!);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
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
