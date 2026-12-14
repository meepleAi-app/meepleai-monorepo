using System.Net;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Commands.PlayRecords;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>La fixture di <see cref="PlayRecordSharePublicNamesEndpointTests"/>: host per classe, database fresco per test.</summary>
public sealed class PlayRecordShareNamesHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "playrecord_share_names");

/// <summary>
/// #5323: <c>GET /api/v1/play-records/shared/{token}</c> is anonymous, the token is the only credential, and it lists
/// the players of a play record by their seat names. Those are snapshots: a game closed from a live session copies the
/// seats the server wrote through <c>ForOthers</c>, which keep the part of the address before the «@» that an accepted
/// invitation stores as the name; a player added by hand carries the name as typed, which can be the address. On this
/// route a name goes through <c>ForPublic</c>, judged against the address of the linked user, and a guest by shape.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5323")]
public sealed class PlayRecordSharePublicNamesEndpointTests
    : IClassFixture<PlayRecordShareNamesHostFixture>, IAsyncLifetime
{
    // The players' names and the addresses of the users they are linked to (one per user: users.Email is unique).
    private const string AnnaAddress = "anna.verdi@example.test";        // the creator, «Anna»: fit to show
    private const string PaoloAddress = "paolo.neri@example.test";       // named with the part before the @
    private const string MartaAddress = "marta.rossi@example.test";      // named with the address
    private const string LucaAddress = "luca.bianchi@example.test";      // named with a name that holds the address
    private const string OtherPaoloAddress = "paolo.neri@altro.test";    // named «paolo.neri (2)»
    private const string GiuliaAddress = "giulia+games@example.test";    // named as an invitation stores it
    private const string GuestAddress = "ospite.gialli@example.test";    // a guest (no account) typed it as the name
    private const string OtherGuestAddress = "lia.rosa@example.test";    // a guest whose typed name holds it

    private readonly PlayRecordShareNamesHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public PlayRecordSharePublicNamesEndpointTests(PlayRecordShareNamesHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        // No session cookie: the shared record is read by anyone holding the token.
        _client = _hostFixture.Client;
    }

    // Host, client e database appartengono alla fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task SharedRecord_shows_no_address_nor_its_part_before_the_at_and_keeps_scores_and_winner()
    {
        Guid annaId, paoloId, martaId, lucaId, otherPaoloId, giuliaId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            annaId = AddUser(db, AnnaAddress, "Anna");
            paoloId = AddUser(db, PaoloAddress, "paolo.neri");
            martaId = AddUser(db, MartaAddress, MartaAddress);
            lucaId = AddUser(db, LucaAddress, $"Luca ({LucaAddress})");
            otherPaoloId = AddUser(db, OtherPaoloAddress, "paolo.neri");
            giuliaId = AddUser(db, GiuliaAddress, "giuliagames");
            await db.SaveChangesAsync(Ct);
        }

        // Each command in a scope of its own, as each HTTP request would run it.
        var recordId = await SendAsync(new CreatePlayRecordCommand(
            annaId, null, "Brass", DateTime.UtcNow.AddHours(-2), PlayRecordVisibility.Private,
            ScoringDimensions: ["points", "wins"]));
        (Guid? UserId, string Name, int Points)[] players =
        [
            (annaId, "Anna", 40),
            (paoloId, "paolo.neri", 60),
            (martaId, MartaAddress, 50),
            (lucaId, $"Luca ({LucaAddress})", 30),
            (otherPaoloId, "paolo.neri (2)", 20),
            (giuliaId, "giuliagames", 10),
            (null, GuestAddress, 5),
            (null, $"Lia ({OtherGuestAddress})", 3),
        ];
        foreach (var (userId, name, _) in players)
        {
            await SendAsync(new AddPlayerToRecordCommand(recordId, annaId, userId, name));
        }

        Dictionary<string, Guid> seatIds;
        using (var scope = _factory.Services.CreateScope())
        {
            seatIds = await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().PlayRecords.AsNoTracking()
                .Where(r => r.Id == recordId)
                .SelectMany(r => r.Players)
                .ToDictionaryAsync(p => p.DisplayName, p => p.Id, Ct);
        }
        foreach (var (_, name, points) in players)
        {
            await SendAsync(new RecordScoreCommand(recordId, annaId, seatIds[name], "points", points));
        }
        await SendAsync(new RecordScoreCommand(recordId, annaId, seatIds["paolo.neri"], "wins", 1));
        var token = (await SendAsync(new GeneratePlayRecordShareTokenCommand(recordId, annaId))).ShareToken;

        var response = await _client.GetAsync($"/api/v1/play-records/shared/{token}", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        foreach (var address in new[]
                 {
                     AnnaAddress, PaoloAddress, MartaAddress, LucaAddress, OtherPaoloAddress, GiuliaAddress, GuestAddress,
                     OtherGuestAddress,
                 })
        {
            ShouldNotExposeTheAddress(body, address);
        }
        body.Should().NotContainEquivalentOf("giuliagames", "nor that part as an accepted invitation stores it");

        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("id").GetGuid().Should().Be(recordId);
        var shown = json.RootElement.GetProperty("players").EnumerateArray()
            .ToDictionary(
                p => p.GetProperty("id").GetGuid(),
                p => (Name: p.GetProperty("displayName").GetString()!, Score: p.GetProperty("totalScore").GetInt32()));
        shown.Should().BeEquivalentTo(
            new Dictionary<Guid, (string Name, int Score)>
            {
                [seatIds["Anna"]] = ("Anna", 40),
                [seatIds["paolo.neri"]] = ("Giocatore", 60),
                [seatIds[MartaAddress]] = ("Giocatore", 50),
                [seatIds[$"Luca ({LucaAddress})"]] = ("Giocatore", 30),
                [seatIds["paolo.neri (2)"]] = ("Giocatore", 20),
                [seatIds["giuliagames"]] = ("Giocatore", 10),
                [seatIds[GuestAddress]] = ("Giocatore", 5),
                [seatIds[$"Lia ({OtherGuestAddress})"]] = ("Giocatore", 3),
            },
            "nobody leaves the record and scores stay with their player: only an unfit name becomes neutral");
        json.RootElement.GetProperty("winnerPlayerIds").EnumerateArray().Select(w => w.GetGuid())
            .Should().Equal(new[] { seatIds["paolo.neri"] }, "the winner keys on the player's id, not on the name");
    }

    /// <summary>
    /// #5338: a player linked to an account carries the name whoever seated them wrote — the creator of the record, or
    /// the host of the live game the record was closed from. Judged against the account's address, that name made the
    /// page an oracle on the part before the «@». A linked player shows the account's profile name instead.
    /// </summary>
    [Fact]
    [Trait("Issue", "5338")]
    public async Task SharedRecord_names_a_linked_player_by_the_profile_whatever_the_seat_says()
    {
        Guid annaId, martaId, paoloId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            annaId = AddUser(db, AnnaAddress, "Anna");
            martaId = AddUser(db, MartaAddress, "Marta");          // a name fit to show
            paoloId = AddUser(db, PaoloAddress, "paolo.neri");     // the part before the @
            await db.SaveChangesAsync(Ct);
        }

        (string Marta, string Paolo)[] seatNames =
        [
            ("marta.rossi", "paolo.neri"),                                               // the part before the @
            ("Il Capitano", "La Vedetta"),                                               // any name
            ("m (" + new string('7', 46) + ")", "p (" + new string('7', 46) + ")"),      // a probe for its start
        ];
        foreach (var (marta, paolo) in seatNames)
        {
            var recordId = await SendAsync(new CreatePlayRecordCommand(
                annaId, null, "Brass", DateTime.UtcNow.AddHours(-2), PlayRecordVisibility.Private));
            await SendAsync(new AddPlayerToRecordCommand(recordId, annaId, martaId, marta));
            await SendAsync(new AddPlayerToRecordCommand(recordId, annaId, paoloId, paolo));
            var token = (await SendAsync(new GeneratePlayRecordShareTokenCommand(recordId, annaId))).ShareToken;

            var response = await _client.GetAsync($"/api/v1/play-records/shared/{token}", Ct);
            var body = await response.Content.ReadAsStringAsync(Ct);

            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            using var json = JsonDocument.Parse(body);
            json.RootElement.GetProperty("players").EnumerateArray()
                .ToDictionary(p => p.GetProperty("userId").GetGuid(), p => p.GetProperty("displayName").GetString())
                .Should().BeEquivalentTo(
                    new Dictionary<Guid, string?> { [martaId] = "Marta", [paoloId] = "Giocatore" },
                    $"the seats say «{marta}» and «{paolo}», and a stranger reads the profiles");
            body.Should().NotContain(marta).And.NotContain(paolo);
        }
    }

    [Fact]
    public async Task Unknown_token_is_404_to_an_anonymous_caller()
    {
        var response = await _client.GetAsync("/api/v1/play-records/shared/this-token-does-not-exist", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<TResult> SendAsync<TResult>(IRequest<TResult> request)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request, Ct);
    }

    private async Task SendAsync(IRequest request)
    {
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request, Ct);
    }

    private static void ShouldNotExposeTheAddress(string body, string address)
    {
        body.Should().NotContainEquivalentOf(address, "an anonymous route never shows a user's address");
        var localPart = address[..address.IndexOf('@', StringComparison.Ordinal)];
        body.Should().NotContainEquivalentOf(localPart, "nor the part of it before the @");
    }

    private static Guid AddUser(MeepleAiDbContext db, string email, string displayName)
    {
        var user = new UserEntity
        {
            Id = Guid.NewGuid(),
            Email = email,
            DisplayName = displayName,
            Role = "user",
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        return user.Id;
    }
}
