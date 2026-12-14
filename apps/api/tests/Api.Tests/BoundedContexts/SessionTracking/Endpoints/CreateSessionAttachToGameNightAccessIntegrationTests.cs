using System.Net;
using System.Net.Http.Json;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.KnowledgeBase.Application.DTOs;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.Middleware.Exceptions;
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
/// The host of <see cref="CreateSessionAttachToGameNightAccessIntegrationTests"/>: shared per class, a fresh
/// database per test (#4050). The KB readiness gate answers «ready» through a double without state, as in the
/// game night bridge tests: what these tests prove is who may attach a draft to a night, not the rulebook.
/// </summary>
public sealed class CreateSessionAttachToGameNightHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "attach_night")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddTransient<IRequestHandler<GetKbReadinessQuery, KbReadinessDto>, AlwaysReadyKbReadinessHandler>()));
}

/// <summary>
/// #5315 (F4): <c>POST /api/v1/game-sessions</c> with a <c>gameNightEventId</c> adds the game to the night's list and
/// hangs a draft on it. It checked only that the night existed and took sessions, so anyone who knew the id of
/// someone else's night could fill it with games and drafts. Now the caller must sit at the night's table — the
/// rule of every read of a night, written once in <c>GameNightParticipation</c> (#4759): the organizer, a member
/// with an RSVP row, or whoever accepted an email invitation with their own account. Anyone else gets a 403 and
/// the night stays as it was.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5315")]
public sealed class CreateSessionAttachToGameNightAccessIntegrationTests
    : IClassFixture<CreateSessionAttachToGameNightHostFixture>, IAsyncLifetime
{
    private static readonly DateTimeOffset SeededUpdatedAt = new(2026, 12, 1, 20, 0, 0, TimeSpan.Zero);

    private readonly CreateSessionAttachToGameNightHostFixture _host;

    private (Guid Id, string Token) _organizer;
    private (Guid Id, string Token) _member;
    private (Guid Id, string Token) _emailGuest;
    private (Guid Id, string Token) _stranger;
    private Guid _gameOfTheNight;
    private Guid _gameToAdd;
    private Guid _nightId;

    public CreateSessionAttachToGameNightAccessIntegrationTests(CreateSessionAttachToGameNightHostFixture host)
    {
        _host = host;
    }

    public async ValueTask InitializeAsync()
    {
        await _host.BeginTestAsync();

        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        _organizer = await TestSessionHelper.CreateUserSessionAsync(db);
        _member = await TestSessionHelper.CreateUserSessionAsync(db);
        _emailGuest = await TestSessionHelper.CreateUserSessionAsync(db);
        _stranger = await TestSessionHelper.CreateUserSessionAsync(db);
        _gameOfTheNight = await TestSessionHelper.SeedSharedGameAsync(db, "Gioco della serata");
        _gameToAdd = await TestSessionHelper.SeedSharedGameAsync(db, "Gioco da aggiungere");

        _nightId = Guid.NewGuid();
        db.GameNightEvents.Add(new GameNightEventEntity
        {
            Id = _nightId,
            OrganizerId = _organizer.Id,
            Title = "Serata di Marta",
            ScheduledAt = SeededUpdatedAt.AddDays(1),
            GameIdsJson = System.Text.Json.JsonSerializer.Serialize(new List<Guid> { _gameOfTheNight }),
            Status = nameof(GameNightStatus.Published),
            CreatedAt = SeededUpdatedAt,
            UpdatedAt = SeededUpdatedAt,
        });
        db.GameNightRsvps.Add(new GameNightRsvpEntity
        {
            Id = Guid.NewGuid(),
            EventId = _nightId,
            UserId = _member.Id,
            Status = "Accepted",
            RespondedAt = SeededUpdatedAt,
            CreatedAt = SeededUpdatedAt,
        });

        // The email guest answered the invitation sent to their own address while logged in: no RSVP row is
        // written on that path, and the invitation is what seats them (#4759).
        var guestEmail = await db.Users.AsNoTracking()
            .Where(u => u.Id == _emailGuest.Id)
            .Select(u => u.Email)
            .SingleAsync();
        db.GameNightInvitations.Add(new GameNightInvitationEntity
        {
            Id = Guid.NewGuid(),
            Token = Guid.NewGuid().ToString("N"),
            GameNightId = _nightId,
            Email = guestEmail.Trim().ToLowerInvariant(),
            Status = "Accepted",
            RespondedByUserId = _emailGuest.Id,
            RespondedAt = SeededUpdatedAt,
            ExpiresAt = SeededUpdatedAt.AddDays(7),
            CreatedAt = SeededUpdatedAt,
            CreatedBy = _organizer.Id,
        });
        await db.SaveChangesAsync();
    }

    // Host, client and database belong to the fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact(DisplayName = "A stranger who knows the night's id gets 403, and the night keeps its games, its date and no draft")]
    public async Task Stranger_Gets403_AndTheNightIsUntouched()
    {
        var response = await PostDraftAsync(_stranger.Token, _nightId);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "only who sits at the night's table may attach a draft to it, as only they may read it");
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("Serata di Marta", "the refusal names nothing of the night");

        await AssertNightUntouchedAsync(_stranger.Id);
    }

    /// <summary>
    /// The body is the client's: whatever user id it names — at the top, or on the owner participant — the rule
    /// is asked about the authenticated caller, never about an id the caller chose.
    /// </summary>
    [Fact(DisplayName = "A stranger who writes the organizer's id in the body is still a stranger: 403, night untouched")]
    public async Task Stranger_WithTheOrganizersIdInTheBody_Gets403_AndTheNightIsUntouched()
    {
        var response = await PostDraftAsync(_stranger.Token, _nightId, claimedUserId: _organizer.Id);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "the table is judged on who is logged in, not on the user id the body names");
        await AssertNightUntouchedAsync(_stranger.Id);
    }

    [Fact(DisplayName = "The organizer attaches a draft: the game joins the night's list and a link is written")]
    public async Task Organizer_AttachesADraft()
    {
        await AssertAttachesAsync(_organizer);
    }

    [Fact(DisplayName = "A member with an RSVP row attaches a draft")]
    public async Task MemberWithAnRsvpRow_AttachesADraft()
    {
        await AssertAttachesAsync(_member);
    }

    [Fact(DisplayName = "Whoever accepted an email invitation with their own account attaches a draft")]
    public async Task EmailGuestWhoAccepted_AttachesADraft()
    {
        await AssertAttachesAsync(_emailGuest);
    }

    [Fact(DisplayName = "An empty caller id is nobody: 403, and the night is untouched")]
    public async Task EmptyCallerId_IsRefused_AndTheNightIsUntouched()
    {
        // What an internal caller that forgot to derive the user would send; the endpoint answers 401 before
        // that, so the command goes through MediatR, as the orchestrators send it.
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var act = () => mediator.Send(new CreateSessionCommand(
            Guid.Empty,
            _gameToAdd,
            "Generic",
            SessionDate: null,
            Location: null,
            Participants: [new ParticipantDto { DisplayName = "Nessuno", IsOwner = true }],
            GameNightEventId: _nightId));

        await act.Should().ThrowAsync<ForbiddenException>();
        await AssertNightUntouchedAsync(Guid.Empty);
    }

    [Fact(DisplayName = "A night that does not exist is still a 404")]
    public async Task MissingNight_Is404()
    {
        var response = await PostDraftAsync(_organizer.Token, Guid.NewGuid());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.SessionTrackingSessions.AsNoTracking().CountAsync(s => s.UserId == _organizer.Id))
            .Should().Be(0);
    }

    /// <summary>
    /// The refusals of the attach path are part of the contract the OpenAPI document publishes: a client generated
    /// from it, or a reader of the Scalar page, must see the 403 of a caller who does not sit at the night, beside the
    /// 404 of a night that does not exist and the 409 of a night that takes no games.
    /// </summary>
    [Fact(DisplayName = "The endpoint declares the refusals of the attach path: 403, 404 and 409")]
    public void TheEndpoint_DeclaresTheRefusalsOfTheAttachPath()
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
                StatusCodes.Status403Forbidden,
                StatusCodes.Status404NotFound,
                StatusCodes.Status409Conflict,
            });
    }

    private async Task AssertAttachesAsync((Guid Id, string Token) caller)
    {
        var response = await PostDraftAsync(caller.Token, _nightId);

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var result = await response.Content.ReadFromJsonAsync<CreateSessionResult>();
        result!.GameNightEventId.Should().Be(_nightId);
        result.GameNightWasCreated.Should().BeFalse();

        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var night = await db.GameNightEvents.AsNoTracking().SingleAsync(e => e.Id == _nightId);
        System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(night.GameIdsJson)
            .Should().BeEquivalentTo(new[] { _gameOfTheNight, _gameToAdd });
        var link = await db.GameNightSessions.AsNoTracking()
            .SingleAsync(l => l.GameNightEventId == _nightId);
        link.SessionId.Should().Be(result.SessionId);
        link.Status.Should().Be(nameof(GameNightSessionStatus.Pending));
        (await db.SessionTrackingSessions.AsNoTracking().SingleAsync(s => s.Id == result.SessionId))
            .UserId.Should().Be(caller.Id);
    }

    private async Task AssertNightUntouchedAsync(Guid caller)
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var night = await db.GameNightEvents.AsNoTracking().SingleAsync(e => e.Id == _nightId);
        System.Text.Json.JsonSerializer.Deserialize<List<Guid>>(night.GameIdsJson)
            .Should().Equal(new[] { _gameOfTheNight }, "no game joins the list of a night the caller does not sit at");
        night.UpdatedAt.Should().Be(SeededUpdatedAt);
        night.Status.Should().Be(nameof(GameNightStatus.Published));

        (await db.GameNightSessions.AsNoTracking().CountAsync(l => l.GameNightEventId == _nightId))
            .Should().Be(0, "no draft hangs on the night");
        (await db.SessionTrackingSessions.AsNoTracking().CountAsync(s => s.UserId == caller))
            .Should().Be(0, "no tracking session is created for the refused caller");
        (await db.SessionEvents.AsNoTracking().CountAsync(e => e.GameNightId == _nightId))
            .Should().Be(0, "nothing is written in the night's diary");
    }

    private async Task<HttpResponseMessage> PostDraftAsync(string token, Guid nightId, Guid? claimedUserId = null)
    {
        var body = new
        {
            userId = claimedUserId,
            gameId = _gameToAdd,
            sessionType = "Generic",
            participants = new[] { new { displayName = "Chi crea", isOwner = true, userId = claimedUserId } },
            gameNightEventId = nightId,
        };

        return await _host.Client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, "/api/v1/game-sessions", token, body));
    }
}
