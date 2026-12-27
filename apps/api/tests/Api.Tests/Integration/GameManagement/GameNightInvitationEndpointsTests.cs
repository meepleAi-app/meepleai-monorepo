using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="GameNightInvitationEndpointsTests"/>.
/// </summary>
/// <remarks>
/// <para>
/// #4050. Host condiviso per la classe, database fresco per test. L'host di questa classe non e'
/// quello di default — porta due chiavi di configurazione e sostituisce il servizio email — ed e'
/// il motivo per cui la fixture ha i ganci <see cref="ExtraConfiguration"/> e
/// <see cref="ConfigureHost"/>: senza, una classe cosi' resterebbe a costruirsi l'host per test.
/// </para>
/// <para>
/// Il doppio del servizio email vive quanto la classe, non quanto il test, perche' l'host e'
/// costruito una volta: un <c>Verify</c> conta anche le chiamate dei test precedenti della stessa
/// classe. Questa classe non lo interroga, serve soltanto a non aprire una connessione SMTP.
/// <see cref="GameNightGuestInvitationResendEndpointsTests"/> (#4706) si', e per questo conta solo
/// le chiamate verso l'indirizzo, unico, di ciascun test; ogni classe ha la sua istanza della fixture.
/// </para>
/// </remarks>
public sealed class GameNightInvitationHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "game_night_invite_e2e")
{
    private readonly Mock<IGameNightEmailService> _emailServiceMock = new();

    /// <summary>The email double, for the tests that count what was sent (#4706).</summary>
    internal Mock<IGameNightEmailService> EmailService => _emailServiceMock;

    protected override Dictionary<string, string?>? ExtraConfiguration => new()
    {
        ["App:BaseUrl"] = "https://meepleai.test",
        ["GameNight:InvitationExpiryDays"] = "14",
    };

    protected override WebApplicationFactory<Program> ConfigureHost(
        WebApplicationFactory<Program> factory)
    {
        _emailServiceMock
            .Setup(s => s.SendGameNightInvitationEmailAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<string?>(), It.IsAny<IReadOnlyList<string>>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<GameNightEmailLocale>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        return factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll(typeof(IGameNightEmailService));
            s.AddSingleton(_emailServiceMock.Object);
        }));
    }
}

/// <summary>
/// E2E integration tests for the public token-based RSVP endpoints introduced in
/// Issue #607 (Wave A.5a). Validates the full HTTP surface (status codes, request/response
/// shape, idempotency D2 b, anonymous access) end-to-end against a real PostgreSQL database
/// via Testcontainers. Mocks <see cref="IGameNightEmailService"/> to avoid SMTP I/O.
/// </summary>
/// <remarks>
/// Endpoints covered:
/// <list type="bullet">
///   <item><c>GET  /api/v1/game-nights/invitations/{token}</c></item>
///   <item><c>POST /api/v1/game-nights/invitations/{token}/respond</c></item>
///   <item><c>POST /api/v1/game-nights/{gameNightId}/invitations</c></item>
/// </list>
/// Idempotency contract D2 b: same-state response → 200 no-op; switch Accepted ⇄ Declined →
/// 409 Conflict; pending past-expiry / terminal Expired or Cancelled → 410 Gone.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "GameManagement")]
public sealed partial class GameNightInvitationEndpointsTests
    : IClassFixture<GameNightInvitationHostFixture>, IAsyncLifetime
{
    private readonly GameNightInvitationHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public GameNightInvitationEndpointsTests(GameNightInvitationHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    // #4050. Host, configurazione e doppio del servizio email vengono dalla fixture, pagati una
    // volta per classe; qui resta un database clonato dal template. La migrazione e' sparita
    // perche' il template e' gia' migrato.
    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        _client = _hostFixture.Client;
    }

    // Host, client e database appartengono alla fixture: disporli qui li toglierebbe ai test
    // successivi.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ────────────────────────────────────────────────────────────────────
    // Helpers
    // ────────────────────────────────────────────────────────────────────

    private async Task<Guid> SeedGameNightAsync(Guid organizerId, string title = "Test Night", string status = "Published")
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        // #5515: organizer_id ha la chiave verso users. Un organizzatore inventato dal test diventa un utente vero; uno
        // che ha già una sessione resta com'è.
        if (!await dbContext.Users.AnyAsync(u => u.Id == organizerId))
        {
            await TestSessionHelper.CreateUserSessionAsync(dbContext, organizerId);
            dbContext.ChangeTracker.Clear();
        }

        var eventId = Guid.NewGuid();
        dbContext.GameNightEvents.Add(new GameNightEventEntity
        {
            Id = eventId,
            OrganizerId = organizerId,
            Title = title,
            ScheduledAt = DateTimeOffset.UtcNow.AddDays(7),
            Location = "Home",
            MaxPlayers = 6,
            GameIdsJson = "[]",
            Status = status,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await dbContext.SaveChangesAsync();
        return eventId;
    }

    private async Task<GameNightInvitationEntity> SeedInvitationAsync(
        Guid gameNightId,
        Guid createdBy,
        string email = "guest@example.com",
        string status = "Pending",
        DateTimeOffset? expiresAt = null,
        DateTimeOffset? respondedAt = null,
        Guid? respondedByUserId = null)
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        // #5515: created_by ha la chiave verso users. Un organizzatore inventato dal test diventa un utente vero;
        // uno che ha già una sessione resta com'è.
        if (!await dbContext.Users.AnyAsync(u => u.Id == createdBy))
        {
            await TestSessionHelper.CreateUserSessionAsync(dbContext, createdBy);
            dbContext.ChangeTracker.Clear();
        }

        var entity = new GameNightInvitationEntity
        {
            Id = Guid.NewGuid(),
            Token = GenerateToken(),
            UnsubscribeKey = GenerateToken(),
            GameNightId = gameNightId,
            Email = email.Trim().ToLowerInvariant(),
            Status = status,
            ExpiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddDays(14),
            RespondedAt = respondedAt,
            RespondedByUserId = respondedByUserId,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedBy = createdBy
        };
        dbContext.GameNightInvitations.Add(entity);
        await dbContext.SaveChangesAsync();
        return entity;
    }

    private static string GenerateToken()
    {
        // 22-char base62 — matches InvitationToken.Generate() shape. Crypto RNG (CA5394).
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        var chars = new char[22];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(chars);
    }

    // ────────────────────────────────────────────────────────────────────
    // GET /game-nights/invitations/{token} — public lookup
    // ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetInvitationByToken_UnknownToken_Returns404()
    {
        var response = await _client.GetAsync("/api/v1/game-nights/invitations/nonexistent-token-1234567");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task GetInvitationByToken_PendingInvitation_Returns200WithPublicDto()
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.GetAsync($"/api/v1/game-nights/invitations/{invitation.Token}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
        dto.Should().NotBeNull();
        dto!.Token.Should().Be(invitation.Token);
        dto.Status.Should().Be("Pending");
        dto.GameNightId.Should().Be(gameNightId);
        dto.AlreadyRespondedAs.Should().BeNull();
    }

    [Fact]
    public async Task GetInvitationByToken_AnonymousRequest_AllowedNoAuthRequired()
    {
        // Sanity check: no cookie header — no auth — should still resolve.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var request = new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/game-nights/invitations/{invitation.Token}");
        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetInvitationByToken_AcceptedInvitation_DtoReportsAlreadyRespondedAs()
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId,
            status: "Accepted",
            respondedAt: DateTimeOffset.UtcNow);

        var response = await _client.GetAsync($"/api/v1/game-nights/invitations/{invitation.Token}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
        dto!.Status.Should().Be("Accepted");
        dto.AlreadyRespondedAs.Should().Be("Accepted");
    }

    // A link that is no longer alive shows nothing of the night (#4745, #4856).

    [Theory]
    [InlineData("Cancelled")]
    [InlineData("Expired")]
    public async Task GetInvitationByToken_AnInvitationNoLongerAlive_ShowsOnlyItsStateAndTheHost(string status)
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId, title: "Secret Night");
        var invitation = await SeedInvitationAsync(gameNightId, organizerId, status: status);

        var response = await _client.GetAsync($"/api/v1/game-nights/invitations/{invitation.Token}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("Secret Night", "the title of the night is not shown to a link that is not alive");
        var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
        dto!.Status.Should().Be(status);
        dto.Title.Should().BeEmpty();
        dto.Location.Should().BeNull("the place of the night is not shown either");
        dto.ScheduledAt.Should().Be(default(DateTimeOffset));
        dto.GameNightId.Should().Be(Guid.Empty);
        dto.ExpectedPlayers.Should().Be(0);
        dto.AcceptedSoFar.Should().Be(0);
        dto.NightCancelled.Should().BeFalse();
    }

    [Fact]
    public async Task GetInvitationByToken_ACancelledNight_SaysSo_AndShowsNothingOfTheNight()
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId, title: "Secret Night", status: "Cancelled");
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId, status: "Accepted", respondedAt: DateTimeOffset.UtcNow);

        var response = await _client.GetAsync($"/api/v1/game-nights/invitations/{invitation.Token}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("Secret Night");
        var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
        dto!.Location.Should().BeNull();
        dto.ScheduledAt.Should().Be(default(DateTimeOffset));
        dto.NightCancelled.Should().BeTrue();
        dto.Status.Should().Be("Accepted", "the invitation keeps its own state: it is the night that was cancelled");
        dto.AlreadyRespondedAs.Should().BeNull();
    }

    [Theory]
    [InlineData("Pending", "Accepted")]
    [InlineData("Accepted", "Accepted")]
    [InlineData("Accepted", "Declined")]
    public async Task RespondByToken_ACancelledNight_Returns410_AndLeavesTheInvitationAsItWas(string stored, string answer)
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId, status: "Cancelled");
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId,
            status: stored,
            respondedAt: stored == "Pending" ? null : DateTimeOffset.UtcNow);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = answer });

        response.StatusCode.Should().Be(HttpStatusCode.Gone);
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var after = await dbContext.GameNightInvitations.AsNoTracking().SingleAsync(i => i.Id == invitation.Id);
        after.Status.Should().Be(stored);
    }

    // ────────────────────────────────────────────────────────────────────
    // POST /game-nights/invitations/{token}/respond — public RSVP
    // ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RespondByToken_AcceptAnonymous_Returns200WithUpdatedDto()
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
        dto!.Status.Should().Be("Accepted");
        dto.RespondedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task RespondByToken_DeclineAnonymous_Returns200()
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Declined" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
        dto!.Status.Should().Be("Declined");
    }

    [Fact]
    public async Task RespondByToken_AuthenticatedUser_PopulatesRespondedByUserId()
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        Guid responderId;
        string sessionToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (responderId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        }

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post,
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            sessionToken,
            new { Response = "Accepted" });

        var response = await _client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify persistence layer captured the responder
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var persisted = await dbContext.GameNightInvitations
                .AsNoTracking()
                .FirstAsync(i => i.Id == invitation.Id);
            persisted.Status.Should().Be("Accepted");
            persisted.RespondedByUserId.Should().Be(responderId);
        }
    }

    [Fact]
    public async Task RespondByToken_UnknownToken_Returns404()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/v1/game-nights/invitations/UnknownTokenAbcdef1234/respond",
            new { Response = "Accepted" });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RespondByToken_InvalidResponseValue_Returns400()
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Maybe" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Expired")]
    [InlineData("Cancelled")]
    public async Task RespondByToken_RejectsSystemSetStatusValue_Returns400(string systemStatus)
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = systemStatus });

        // Endpoint enum guard rejects non-Accept/Decline values with 400.
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RespondByToken_SameStateRepeat_Returns200NoOp()
    {
        // Idempotency D2 b: repeating the current response is a no-op (200, not 409).
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId,
            status: "Accepted",
            respondedAt: DateTimeOffset.UtcNow);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task RespondByToken_SwitchAcceptedToDeclined_Returns409Conflict()
    {
        // Idempotency D2 b: switching Accepted ⇄ Declined surfaces as 409 Conflict.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId,
            status: "Accepted",
            respondedAt: DateTimeOffset.UtcNow);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Declined" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task RespondByToken_OnExpiredInvitation_Returns410Gone()
    {
        // D2 b: terminal Expired surfaces as 410 Gone.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId,
            status: "Expired",
            expiresAt: DateTimeOffset.UtcNow.AddDays(-1));

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted" });

        response.StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task RespondByToken_OnCancelledInvitation_Returns410Gone()
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId,
            status: "Cancelled");

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted" });

        response.StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task RespondByToken_PendingPastExpiry_Returns410Gone()
    {
        // D2 b: pending invitation past ExpiresAt cutoff is treated as terminal-Expired
        // by the handler (transitions on read) → 410 Gone on respond attempt.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId,
            status: "Pending",
            expiresAt: DateTimeOffset.UtcNow.AddDays(-1));

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted" });

        response.StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    // ────────────────────────────────────────────────────────────────────
    // POST /game-nights/{gameNightId}/invitations — organizer create
    // ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateInvitationByEmail_Anonymous_Returns401()
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/{gameNightId}/invitations",
            new { Email = "guest@example.com" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreateInvitationByEmail_AsOrganizer_Returns201WithDto_AndNotTheRsvpToken()
    {
        // Authenticate as a user whose ID is the organizer of the seeded game night.
        Guid organizerId;
        string sessionToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (organizerId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        }
        var gameNightId = await SeedGameNightAsync(organizerId);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post,
            $"/api/v1/game-nights/{gameNightId}/invitations",
            sessionToken,
            new { Email = "guest@example.com" });

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var body = await response.Content.ReadAsStringAsync();
        var dto = System.Text.Json.JsonSerializer.Deserialize<GameNightInvitationDto>(
            body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        dto.Should().NotBeNull();
        dto!.GameNightId.Should().Be(gameNightId);
        dto.Email.Should().Be("guest@example.com");
        dto.Status.Should().Be("Pending");

        // #4874: the RSVP token is the anonymous credential of /respond; the organizer must not get it back. The
        // check is on the wire (no field by that name, and not the value) and not on the C# type alone.
        using var json = System.Text.Json.JsonDocument.Parse(body);
        json.RootElement.EnumerateObject().Select(p => p.Name)
            .Should().NotContain(name => name.Contains("token", StringComparison.OrdinalIgnoreCase));
        string storedToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            storedToken = await dbContext.GameNightInvitations
                .AsNoTracking()
                .Where(i => i.Id == dto.Id)
                .Select(i => i.Token)
                .SingleAsync();
        }

        storedToken.Should().NotBeNullOrWhiteSpace();
        body.Should().NotContain(storedToken);
    }

    [Fact]
    public async Task CreateInvitationByEmail_AsNonOrganizer_Returns403()
    {
        var organizerId = Guid.NewGuid(); // fake organizer (no session)
        var gameNightId = await SeedGameNightAsync(organizerId);

        // Authenticate as a different user (not the organizer)
        Guid otherUserId;
        string sessionToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (otherUserId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        }

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post,
            $"/api/v1/game-nights/{gameNightId}/invitations",
            sessionToken,
            new { Email = "guest@example.com" });

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task CreateInvitationByEmail_UnknownGameNight_Returns404()
    {
        Guid userId;
        string sessionToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (userId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        }

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post,
            $"/api/v1/game-nights/{Guid.NewGuid()}/invitations",
            sessionToken,
            new { Email = "guest@example.com" });

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CreateInvitationByEmail_DuplicatePending_Returns409()
    {
        Guid organizerId;
        string sessionToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (organizerId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        }
        var gameNightId = await SeedGameNightAsync(organizerId);
        await SeedInvitationAsync(gameNightId, organizerId, email: "guest@example.com");

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post,
            $"/api/v1/game-nights/{gameNightId}/invitations",
            sessionToken,
            new { Email = "GUEST@EXAMPLE.COM" }); // case-insensitive de-dup

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    // ────────────────────────────────────────────────────────────────────
    // Issue #1169: ResponderDisplayName persistence + validation
    // ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RespondByToken_WithDisplayName_PersistsRespondedByName()
    {
        // Issue #1169: guest types a name → persisted on the invitation row and
        // echoed back via the PublicGameNightInvitationDto.RespondedByName.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted", DisplayName = "Marco" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
        dto!.RespondedByName.Should().Be("Marco");

        // Verify persistence layer captured the name (round-trip through DB).
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var persisted = await dbContext.GameNightInvitations
            .AsNoTracking()
            .FirstAsync(i => i.Id == invitation.Id);
        persisted.RespondedByName.Should().Be("Marco");
    }

    [Fact]
    public async Task RespondByToken_WithoutDisplayName_PersistsNull()
    {
        // Issue #1169: omitting DisplayName must leave responded_by_name = NULL.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
        dto!.RespondedByName.Should().BeNull();

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var persisted = await dbContext.GameNightInvitations
            .AsNoTracking()
            .FirstAsync(i => i.Id == invitation.Id);
        persisted.RespondedByName.Should().BeNull();
    }

    [Fact]
    public async Task RespondByToken_WithWhitespaceOnlyDisplayName_PersistsNull()
    {
        // Whitespace-only is normalized to null at the endpoint (trim) and again
        // by the aggregate's NormalizeRespondedByName guard.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted", DisplayName = "   " });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var persisted = await dbContext.GameNightInvitations
            .AsNoTracking()
            .FirstAsync(i => i.Id == invitation.Id);
        persisted.RespondedByName.Should().BeNull();
    }

    [Fact]
    public async Task RespondByToken_WithDisplayNameOver120Chars_Returns422()
    {
        // Issue #1169: payload-level length cap. #5310: RespondToGameNightInvitationByTokenCommandValidator's, in
        // ValidationBehavior, since the validators of the commands without a response run (422 with the field); the
        // endpoint checked it by hand until then (400).
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var tooLongName = new string('A', 121); // 121 chars > MaxRespondedByNameLength (120)

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted", DisplayName = tooLongName });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await response.Content.ReadAsStringAsync()).Should().Contain("ResponderDisplayName");

        // Persistence must be untouched on validation failure.
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var persisted = await dbContext.GameNightInvitations
            .AsNoTracking()
            .FirstAsync(i => i.Id == invitation.Id);
        persisted.Status.Should().Be("Pending");
        persisted.RespondedByName.Should().BeNull();
    }

    [Fact]
    public async Task RespondByToken_DisplayNameIsTrimmedBeforePersistence()
    {
        // Leading/trailing whitespace must be stripped so the DB row matches
        // what the UI will echo back via RespondedByName.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted", DisplayName = "  Anna  " });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await response.Content.ReadFromJsonAsync<PublicGameNightInvitationDto>();
        dto!.RespondedByName.Should().Be("Anna");
    }

    [Fact]
    public async Task RespondByToken_SameStateRepeatWithDifferentName_DoesNotOverwriteName()
    {
        // Idempotent D2(b) same-state replay: a second Accept must NOT overwrite
        // the previously persisted display name. The first responder's identity
        // is the one of record; replays are no-ops.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        // First Accept with "Marco"
        var first = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted", DisplayName = "Marco" });
        first.StatusCode.Should().Be(HttpStatusCode.OK);

        // Replay Accept with "Hacker" — no transition, no overwrite.
        var second = await _client.PostAsJsonAsync(
            $"/api/v1/game-nights/invitations/{invitation.Token}/respond",
            new { Response = "Accepted", DisplayName = "Hacker" });
        second.StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var persisted = await dbContext.GameNightInvitations
            .AsNoTracking()
            .FirstAsync(i => i.Id == invitation.Id);
        persisted.RespondedByName.Should().Be("Marco");
    }

    // ────────────────────────────────────────────────────────────────────
    // Original test suite continues below
    // ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateInvitationByEmail_InvalidEmailFormat_ReturnsValidationError()
    {
        Guid organizerId;
        string sessionToken;
        using (var scope = _factory.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (organizerId, sessionToken) = await TestSessionHelper.CreateUserSessionAsync(dbContext);
        }
        var gameNightId = await SeedGameNightAsync(organizerId);

        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post,
            $"/api/v1/game-nights/{gameNightId}/invitations",
            sessionToken,
            new { Email = "not-an-email" });

        var response = await _client.SendAsync(request);

        // FluentValidation pipeline surfaces invalid email as 400 BadRequest or 422 UnprocessableEntity
        // depending on configuration; both indicate validation failure.
        ((int)response.StatusCode).Should().BeOneOf(400, 422);
    }

    // ────────────────────────────────────────────────────────────────────
    // POST /game-nights/guest-unsubscribe/{key} — #4846
    // ────────────────────────────────────────────────────────────────────

    private async Task<string[]> OptedOutAddressesAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await dbContext.GameNightGuestEmailOptOuts
            .AsNoTracking()
            .Select(o => o.Email)
            .ToArrayAsync();
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Accepted")]
    [InlineData("Declined")]
    [InlineData("Cancelled")]
    [InlineData("Expired")]
    public async Task UnsubscribeByToken_Anonymous_Returns204AndPutsTheAddressOnTheList_WhateverTheInvitationState(
        string status)
    {
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId,
            email: "Stop.Me@Example.com",
            status: status,
            expiresAt: status == "Expired" ? DateTimeOffset.UtcNow.AddDays(-1) : null);

        var response = await _client.PostAsync(
            $"/api/v1/game-nights/guest-unsubscribe/{invitation.UnsubscribeKey}", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await OptedOutAddressesAsync()).Should().Equal("stop.me@example.com");
    }

    [Fact]
    public async Task UnsubscribeByToken_TwiceForTheSameAddress_StaysOnSuccessAndKeepsOneEntry()
    {
        var organizerId = Guid.NewGuid();
        var firstNight = await SeedGameNightAsync(organizerId, "First");
        var secondNight = await SeedGameNightAsync(organizerId, "Second");
        var first = await SeedInvitationAsync(firstNight, organizerId, email: "guest@example.com");
        var second = await SeedInvitationAsync(secondNight, organizerId, email: "guest@example.com");

        var one = await _client.PostAsync($"/api/v1/game-nights/guest-unsubscribe/{first.UnsubscribeKey}", content: null);
        var two = await _client.PostAsync($"/api/v1/game-nights/guest-unsubscribe/{second.UnsubscribeKey}", content: null);

        one.StatusCode.Should().Be(HttpStatusCode.NoContent);
        two.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await OptedOutAddressesAsync()).Should().Equal("guest@example.com");
    }

    [Fact]
    public async Task UnsubscribeByToken_UnknownToken_Returns404AndStoresNothing()
    {
        var response = await _client.PostAsync(
            "/api/v1/game-nights/guest-unsubscribe/UnknownKeyAbcdef1234567", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await OptedOutAddressesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task UnsubscribeByToken_DoesNotTouchTheInvitationItself()
    {
        // «Stop writing to me» is not «decline»: a guest who accepted and then stopped the emails still holds
        // their seat, and the organizer's view of the night does not change.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(
            gameNightId, organizerId, status: "Accepted", respondedAt: DateTimeOffset.UtcNow);

        var response = await _client.PostAsync(
            $"/api/v1/game-nights/guest-unsubscribe/{invitation.UnsubscribeKey}", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var scope = _factory.Services.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var persisted = await dbContext.GameNightInvitations.AsNoTracking().FirstAsync(i => i.Id == invitation.Id);
        persisted.Status.Should().Be("Accepted");
    }

    [Fact]
    public async Task UnsubscribeByKey_TheRsvpToken_IsNotTheKey_TheOrganizerHoldsIt()
    {
        // The token comes back to the organizer in the 201 of the creation. If it opted the address out, any member
        // could silence any address for every organizer by inviting it and calling this endpoint.
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);

        var response = await _client.PostAsync(
            $"/api/v1/game-nights/guest-unsubscribe/{invitation.Token}", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await OptedOutAddressesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task UnsubscribeByKey_TwoTapsAtTheSameTime_BothSucceed_AndTheListHasOneEntry()
    {
        // Both can read «not yet on the list»; the unique index lets one insert win and the other must still end
        // as the success the guest asked for. (Whether the two really collide depends on the timing; the unit test
        // of the handler fakes the 23505. This is the same path against the real index.)
        var organizerId = Guid.NewGuid();
        var gameNightId = await SeedGameNightAsync(organizerId);
        var invitation = await SeedInvitationAsync(gameNightId, organizerId);
        var url = $"/api/v1/game-nights/guest-unsubscribe/{invitation.UnsubscribeKey}";

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _client.PostAsync(url, content: null)));

        responses.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.NoContent);
        (await OptedOutAddressesAsync()).Should().Equal("guest@example.com");
    }
}
