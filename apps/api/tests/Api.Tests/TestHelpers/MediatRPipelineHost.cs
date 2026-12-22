using Api.BoundedContexts.Administration.Application.Behaviors;
using Api.BoundedContexts.Authentication.Application.Configuration;
using Api.BoundedContexts.KbQuality.Application.Ports;
using Api.BoundedContexts.KbQuality.Application.Services;
using Api.Extensions;
using Api.Infrastructure;
using Api.Services;
using Api.SharedKernel.Application.Services;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Api.Tests.TestHelpers;

/// <summary>
/// #5310: the MediatR pipeline <c>Program</c> registers, the validators included (<c>AddFluentValidation</c>,
/// <c>AddMediatRPipeline</c>), with what its behaviors need. A request sent here goes through what a request of an
/// endpoint goes through, and a test says what a user gets.
/// </summary>
/// <remarks>
/// The database is the in-memory one: <c>AuditLoggingBehavior</c> takes it, and acts only on an
/// <c>[AuditableAction]</c> command. A test adds the dependencies of the handler it reaches, or a probe handler in its
/// place (<see cref="ProbeHandler{TRequest}"/>), registered after the assembly's and so the one the container gives.
/// </remarks>
internal static class MediatRPipelineHost
{
    public static ServiceProvider Build(
        Action<IServiceCollection>? handlerDependencies = null,
        HttpContext? httpContext = null,
        bool twoFactorStrictMode = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddFluentValidation();
        services.AddMediatRPipeline(licenseKey: null);

        var accessor = new Mock<IHttpContextAccessor>();
        accessor.Setup(a => a.HttpContext).Returns(httpContext);
        services.AddSingleton(accessor.Object);

        var twoFactor = new Mock<ITwoFactorEnforcementConfiguration>();
        twoFactor.Setup(c => c.GetStrictModeAsync(It.IsAny<CancellationToken>())).ReturnsAsync(twoFactorStrictMode);
        services.AddSingleton(twoFactor.Object);

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<MeepleAiDbContext>(_ => TestDbContextFactory.CreateInMemoryDbContext());
        services.AddScoped<AuditService>();
        services.AddScoped<ScopedAuditSnapshotSink>();
        services.AddSingleton(new Mock<IDomainEventCollector>().Object);

        // #5449: the behaviors that close only on a request with a response. They act on StartEvaluationCommand
        // alone and pass every other request on, but the container builds them for every request with a response.
        services.AddSingleton(new Mock<ILlmBudgetStatus>().Object);
        services.AddSingleton(new Mock<IEvaluationCostEstimator>().Object);
        services.AddSingleton(new Mock<IEvaluationRateLimitStore>().Object);

        handlerDependencies?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>Sends <paramref name="request"/> from a scope of its own, as an HTTP request does.</summary>
    public static async Task SendAsync(this ServiceProvider provider, IRequest request)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(request, TestContext.Current.CancellationToken);
    }

    /// <summary>The same, for a request with a response (#5449: <c>UpdateUserProfileCommand</c> gained one).</summary>
    public static async Task<TResponse> SendAsync<TResponse>(this ServiceProvider provider, IRequest<TResponse> request)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(request, TestContext.Current.CancellationToken);
    }
}

/// <summary>A handler that only records that the request reached it.</summary>
internal sealed class ProbeHandler<TRequest> : IRequestHandler<TRequest>
    where TRequest : IRequest
{
    public List<TRequest> Received { get; } = [];

    public Task Handle(TRequest request, CancellationToken cancellationToken)
    {
        Received.Add(request);
        return Task.CompletedTask;
    }
}
