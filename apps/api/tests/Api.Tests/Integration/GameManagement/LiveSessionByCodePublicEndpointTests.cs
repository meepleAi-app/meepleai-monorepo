using System.Net;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// Fixture della classe: host e database costruiti una volta sola. Il perche', i numeri e le
/// condizioni per applicare lo stesso schema altrove stanno in <see cref="IntegrationHostFixture"/>.
///
/// <para>
/// La guardia <c>WaitForPostgresReadyAsync</c> che questa classe chiamava prima di costruire l'host
/// non e' andata persa: e' nella base, subito dopo la creazione del database isolato.
/// </para>
/// <para>
/// 🔴 <b>Perche' condividere il database e' sicuro QUI.</b> Ogni test crea la propria sessione con
/// <c>CreateSessionWithCodeAsync</c> (utente nuovo, <c>CreateLiveSessionCommand</c>, codice
/// restituito dal dominio) e interroga <c>GET /code/{code}/public</c> con <b>quel</b> codice: la
/// risposta riguarda una sola sessione, non una lista. Il test del 404 usa il letterale
/// <c>ZZZZZZ</c>, che nessun test della classe semina.
/// </para>
/// </summary>
public sealed class LiveSessionByCodePublicHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "live_codepublic");

/// <summary>
/// Integration tests for the public lobby-by-code endpoint (#2590):
///   GET /api/v1/live-sessions/code/{code}/public
/// Anonymous, narrow read-only projection. Proves the guest QR-join path works without auth,
/// the body omits sensitive fields, unknown codes 404, and the old authenticated route is unchanged.
/// Mirrors LiveSessionParticipantAuthzEndpointTests (Testcontainers fixture, IMediator setup).
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "2590")]
public sealed class LiveSessionByCodePublicEndpointTests : IClassFixture<LiveSessionByCodePublicHostFixture>
{
    private readonly Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _factory;

    public LiveSessionByCodePublicEndpointTests(LiveSessionByCodePublicHostFixture host)
    {
        _factory = host.Factory;
    }


    [Fact(DisplayName = "GET /code/{code}/public returns 200 to an anonymous caller with the narrow body")]
    public async Task Anonymous_ValidCode_Returns200_NarrowBody()
    {
        var code = await CreateSessionWithCodeAsync();
        var anon = _factory.CreateClient();

        var resp = await anon.GetAsync($"/api/v1/live-sessions/code/{code}/public");

        resp.StatusCode.Should().Be(HttpStatusCode.OK, "the public lobby endpoint must work without auth");
        var body = await resp.Content.ReadAsStringAsync();
        body.Should().Contain("\"gameName\"").And.Contain("Catan");
        body.Should().Contain("\"players\"");
    }

    [Fact(DisplayName = "GET /code/{code}/public body omits all sensitive fields")]
    public async Task Anonymous_ValidCode_BodyOmitsSensitiveFields()
    {
        var code = await CreateSessionWithCodeAsync();
        var anon = _factory.CreateClient();

        var resp = await anon.GetAsync($"/api/v1/live-sessions/code/{code}/public");
        var body = await resp.Content.ReadAsStringAsync();

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().NotContain("createdByUserId")
            .And.NotContain("\"userId\"")
            .And.NotContain("notes")
            .And.NotContain("roundScores")
            .And.NotContain("teams")
            .And.NotContain("visibility")
            .And.NotContain("groupId");
    }

    [Fact(DisplayName = "GET /code/{code}/public returns 404 for an unknown code")]
    public async Task UnknownCode_Returns404()
    {
        var anon = _factory.CreateClient();

        var resp = await anon.GetAsync("/api/v1/live-sessions/code/ZZZZZZ/public");

        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact(DisplayName = "The old GET /code/{code} (no /public) still requires auth (401 anonymous)")]
    public async Task OldRoute_StillRequiresAuth()
    {
        var code = await CreateSessionWithCodeAsync();
        var anon = _factory.CreateClient();

        var resp = await anon.GetAsync($"/api/v1/live-sessions/code/{code}");

        resp.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "the authenticated full-DTO route must be unchanged by #2590");
    }

    /// <summary>
    /// #5323: a seat name is a snapshot. Seated by the server it went through ForOthers, which keeps the part of the
    /// address before the «@» that an accepted invitation stores as the name; seated by the wizard or the host it is
    /// the name as typed, which can be the address. The anonymous lobby judges it with ForPublic against the address
    /// of the linked user, and a guest by shape. Nobody leaves the scoreboard: only an unfit name becomes neutral.
    /// </summary>
    [Fact(DisplayName = "#5323: GET /code/{code}/public shows no address nor its part before the @, and keeps every seat")]
    public async Task Anonymous_SeatNames_ShowNoAddressNorItsPartBeforeTheAt()
    {
        // users.Email is unique and this class shares one database: a domain of its own for this test.
        var domain = $"{Guid.NewGuid():N}"[..8] + ".example.test";
        var anna = $"anna.verdi@{domain}";              // the creator, seated as «Anna»: fit to show
        var paolo = $"paolo.neri@{domain}";             // seated with the part before the @ (an accepted invitation)
        var marta = $"marta.rossi@{domain}";            // seated with the address itself (typed)
        var luca = $"luca.bianchi@{domain}";            // seated with a name that holds the address
        var otherPaolo = $"paolo.neri@altro.{domain}";  // same part before the @, seated as «paolo.neri (2)»
        var giulia = $"giulia+games@{domain}";          // seated as the invitation stores it: «giuliagames»
        var guest = $"ospite.gialli@{domain}";          // a guest (no account) typed it as the name

        string code;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var repo = scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>();

            var annaId = await SeedUserAsync(db, anna, "Anna");
            var paoloId = await SeedUserAsync(db, paolo, "paolo.neri");
            var martaId = await SeedUserAsync(db, marta, marta);
            var lucaId = await SeedUserAsync(db, luca, $"Luca ({luca})");
            var otherPaoloId = await SeedUserAsync(db, otherPaolo, "paolo.neri");
            var giuliaId = await SeedUserAsync(db, giulia, "giuliagames");

            var sessionId = await mediator.Send(new CreateLiveSessionCommand(
                UserId: annaId, GameName: "Catan", GameId: null));
            (Guid? UserId, string Seat, PlayerColor Color)[] seats =
            [
                (annaId, "Anna", PlayerColor.Red),
                (paoloId, "paolo.neri", PlayerColor.Blue),
                (martaId, marta, PlayerColor.Green),
                (lucaId, $"Luca ({luca})", PlayerColor.Yellow),
                (otherPaoloId, "paolo.neri (2)", PlayerColor.Purple),
                (giuliaId, "giuliagames", PlayerColor.Orange),
                (null, guest, PlayerColor.Pink),
            ];
            foreach (var (userId, seat, color) in seats)
            {
                await mediator.Send(new AddPlayerToLiveSessionCommand(sessionId, seat, color, userId, null, null));
            }

            code = (await repo.GetByIdAsync(sessionId))!.SessionCode;
        }

        var resp = await _factory.CreateClient().GetAsync($"/api/v1/live-sessions/code/{code}/public");
        var body = await resp.Content.ReadAsStringAsync();

        resp.StatusCode.Should().Be(HttpStatusCode.OK, body);
        foreach (var address in new[] { anna, paolo, marta, luca, otherPaolo, giulia, guest })
        {
            body.Should().NotContainEquivalentOf(address, "an anonymous route never shows a user's address");
            var localPart = address[..address.IndexOf('@', StringComparison.Ordinal)];
            body.Should().NotContainEquivalentOf(localPart, "nor the part of it before the @");
        }
        body.Should().NotContainEquivalentOf("giuliagames", "nor that part as an accepted invitation stores it");

        // The order of the seats in the body is not fixed: each seat is found again by its colour.
        using var json = System.Text.Json.JsonDocument.Parse(body);
        var players = json.RootElement.GetProperty("players").EnumerateArray()
            .Select(p => (
                Id: p.GetProperty("id").GetGuid(),
                Color: p.GetProperty("color").GetString()!,
                Name: p.GetProperty("displayName").GetString()!))
            .ToList();
        players.ToDictionary(p => p.Color, p => p.Name).Should().BeEquivalentTo(
            new Dictionary<string, string>
            {
                [nameof(PlayerColor.Red)] = "Anna",
                [nameof(PlayerColor.Blue)] = "Giocatore",
                [nameof(PlayerColor.Green)] = "Giocatore",
                [nameof(PlayerColor.Yellow)] = "Giocatore",
                [nameof(PlayerColor.Purple)] = "Giocatore",
                [nameof(PlayerColor.Orange)] = "Giocatore",
                [nameof(PlayerColor.Pink)] = "Giocatore",
            },
            "nobody leaves the scoreboard: only an unfit name becomes neutral, a fit one stays");
        players.Select(p => p.Id).Should().OnlyHaveUniqueItems("each seat keeps its own id, so two «Giocatore» are told apart");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    /// <summary>Seeds a user + a live session (game "Catan") with one linked player, returns the SessionCode.</summary>
    private async Task<string> CreateSessionWithCodeAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var repo = scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>();

        var userId = await SeedUserAsync(db);
        var sessionId = await mediator.Send(new CreateLiveSessionCommand(
            UserId: userId, GameName: "Catan", GameId: null));
        await mediator.Send(new AddPlayerToLiveSessionCommand(
            sessionId, "Alice", PlayerColor.Red, userId, null, null));

        var session = await repo.GetByIdAsync(sessionId);
        return session!.SessionCode;
    }

    private static Task<Guid> SeedUserAsync(MeepleAiDbContext db)
    {
        var userId = Guid.NewGuid();
        return SeedUserAsync(db, $"codepublic-{userId:N}@test.local", "Code Public Test User", userId);
    }

    private static async Task<Guid> SeedUserAsync(
        MeepleAiDbContext db, string email, string displayName, Guid? id = null)
    {
        var userId = id ?? Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = email,
            DisplayName = displayName,
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        return userId;
    }
}
