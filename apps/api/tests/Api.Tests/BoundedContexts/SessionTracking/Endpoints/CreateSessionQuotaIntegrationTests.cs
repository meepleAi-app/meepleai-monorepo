using System.Net;
using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.Integration.GameManagement;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Endpoints;

/// <summary>
/// The host of <see cref="CreateSessionQuotaIntegrationTests"/>: shared per class, a fresh database per test
/// (#4050). The KB readiness gate answers «ready» through a double without state, as in the attach tests: what these
/// tests prove is what a full quota answers, not the rulebook.
/// </summary>
public sealed class CreateSessionQuotaHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "session_quota")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddTransient<IRequestHandler<GetKbReadinessQuery, KbReadinessDto>, AlwaysReadyKbReadinessHandler>()));
}

/// <summary>
/// #5362: the tracking-session quota of a Free user is 3. The fourth <c>POST /api/v1/game-sessions</c> threw a
/// <c>SessionQuotaExceededException</c>, which was an <see cref="InvalidOperationException"/>, so the middleware
/// answered its fallback: a 500 for a refusal the player can fix by closing a session. It is now a
/// <c>QuotaExceededException</c>: the 400 <c>quota_exceeded</c> that the live-session quota already answers
/// (#5315), with the message written for the player. The quota is filled the way a user fills it, with real
/// ad-hoc <c>POST</c>s, so the count the check reads is the one the endpoint writes.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5362")]
public sealed class CreateSessionQuotaIntegrationTests
    : IClassFixture<CreateSessionQuotaHostFixture>, IAsyncLifetime
{
    private const int FreeTierSessionLimit = 3;

    private readonly CreateSessionQuotaHostFixture _host;

    private (Guid Id, string Token) _me;
    private Guid _game;

    public CreateSessionQuotaIntegrationTests(CreateSessionQuotaHostFixture host)
    {
        _host = host;
    }

    public async ValueTask InitializeAsync()
    {
        await _host.BeginTestAsync();

        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        _me = await TestSessionHelper.CreateUserSessionAsync(db);
        _game = await TestSessionHelper.SeedSharedGameAsync(db, "Gioco della quota");
    }

    // Host, client and database belong to the fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact(DisplayName = "The fourth session of a Free user is a 400 quota_exceeded, and nothing is created")]
    public async Task CreateSession_OverTheTrackingQuota_Is400QuotaExceeded_AndCreatesNothing()
    {
        await FillTheQuotaAsync();

        var response = await PostAdHocAsync(_me.Token);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("error").GetString().Should().Be("quota_exceeded");
        body.RootElement.GetProperty("message").GetString()
            .Should().StartWith("Concurrent session limit reached")
            .And.NotContainEquivalentOf("upgrade", "#5286: no purchase offers, anywhere");

        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.SessionTrackingSessions.AsNoTracking().CountAsync(s => s.UserId == _me.Id))
            .Should().Be(FreeTierSessionLimit, "the refused session is not created");
        (await db.GameNightEvents.AsNoTracking().CountAsync(e => e.OrganizerId == _me.Id))
            .Should().Be(FreeTierSessionLimit, "the refused session opens no night of its own");
    }

    /// <summary>
    /// The campaign creates its non-live tracking session through the same command, so it meets the same quota: the
    /// answer is the same 400, and the transaction that wrote the campaign rolls it back.
    /// </summary>
    [Fact(DisplayName = "A gamebook campaign over the quota is a 400 quota_exceeded, and no campaign is left")]
    public async Task CreateGamebookCampaign_OverTheTrackingQuota_Is400QuotaExceeded_AndLeavesNoCampaign()
    {
        await FillTheQuotaAsync();

        var response = await _host.Client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post,
            "/api/v1/gamebook/campaigns",
            _me.Token,
            new { gameId = _game, title = "Campagna oltre la quota" }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("error").GetString().Should().Be("quota_exceeded");

        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.GamebookCampaignSessions.AsNoTracking().CountAsync(c => c.OwnerUserId == _me.Id))
            .Should().Be(0, "the campaign and its session commit together: a refused session leaves no campaign");
        (await db.SessionTrackingSessions.AsNoTracking().CountAsync(s => s.UserId == _me.Id))
            .Should().Be(FreeTierSessionLimit);
    }

    /// <summary>
    /// The refusals of the create path are part of the contract the OpenAPI document publishes: the quota (400) and
    /// the rulebook that is not ready yet (422, <c>kb_not_ready</c>) are answers a client generated from it has to
    /// know, beside the 403, 404 and 409 of the attach path.
    /// </summary>
    [Fact(DisplayName = "The endpoint declares the quota and the rulebook that is not ready: 400 and 422")]
    public void TheEndpoint_DeclaresTheQuotaAndTheRulesNotReady()
    {
        var endpoints = _host.Factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => string.Equals(e.RoutePattern.RawText, "/api/v1/game-sessions", StringComparison.Ordinal)
                && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("POST") == true)
            .ToList();

        endpoints.Should().ContainSingle("POST /api/v1/game-sessions must exist: a renamed route would skip this check");
        endpoints[0].Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>()
            .Select(m => m.StatusCode)
            .Should().Contain(new[]
            {
                StatusCodes.Status400BadRequest,
                StatusCodes.Status422UnprocessableEntity,
            });
    }

    private async Task FillTheQuotaAsync()
    {
        for (var i = 0; i < FreeTierSessionLimit; i++)
        {
            var response = await PostAdHocAsync(_me.Token);
            response.StatusCode.Should().Be(HttpStatusCode.Created,
                $"session {i + 1} of {FreeTierSessionLimit} is inside the Free tier: " + await response.Content.ReadAsStringAsync());
        }
    }

    private async Task<HttpResponseMessage> PostAdHocAsync(string token)
    {
        var body = new
        {
            gameId = _game,
            sessionType = "Generic",
            participants = new[] { new { displayName = "Chi crea", isOwner = true } },
        };

        return await _host.Client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, "/api/v1/game-sessions", token, body));
    }
}
