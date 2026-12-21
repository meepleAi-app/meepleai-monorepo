using System.Net;
using System.Net.Http.Headers;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Services.Pdf;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using ImageMagick;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Endpoints;

/// <summary>
/// Host e database per classe: ogni test semina la propria sessione e i propri utenti, e asserisce solo su richieste e
/// righe di quella sessione. Lo storage è un doppio senza stato, così il caricamento di una foto non scrive su disco.
/// </summary>
public sealed class SessionVisionAndDeckReadAuthzHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "st_vision_deck_authz")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService, StatelessBlobStorage>();
        }));
}

/// <summary>
/// #5485 (2/2): le istantanee di visione (<c>/live-sessions/{sessionId}/vision-snapshots*</c>) e le tre letture dei
/// mazzi (<c>/game-sessions/{sessionId}/decks*</c>) avevano il solo <c>RequireAuthenticatedUser</c>. Chiunque avesse
/// un account e l'id di una sessione poteva caricarne foto consumandone la quota, leggerne le foto e lo stato estratto,
/// e leggere la mano nascosta di ogni giocatore. Le scritture sugli stessi mazzi chiamavano già la guardia (#3756).
/// <para>
/// La sessione è quella di SessionTracking, non una partita live: è quella che i gestori cercano, e su cui la guardia
/// decide (E5). Il tavolo ha un proprietario, un partecipante registrato e un ospite, un mazzo con la mano del
/// partecipante e uno scarto, e un'istantanea con una foto e uno stato estratto.
/// </para>
/// <para>
/// Ogni caso negativo viola una sola regola: chi chiama non siede al tavolo, oppure la sessione non esiste. Il resto
/// della richiesta è quello che nel caso positivo passa, compreso il mazzo vero. I casi positivi provano anche che
/// l'endpoint passa il chiamante vero: con <c>Guid.Empty</c> la guardia rifiuterebbe pure proprietario e partecipante.
/// </para>
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5485")]
public sealed class SessionVisionAndDeckReadAuthzIntegrationTests
    : IClassFixture<SessionVisionAndDeckReadAuthzHostFixture>, IDisposable
{
    private static readonly string[] Routes =
    [
        "vision-create", "vision-list", "vision-game-state", "decks", "hand", "discard",
    ];

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public SessionVisionAndDeckReadAuthzIntegrationTests(SessionVisionAndDeckReadAuthzHostFixture host)
    {
        _factory = host.Factory;
        _client = _factory.CreateClient();
    }

    public void Dispose() => _client.Dispose();

    public static TheoryData<string> AllRoutes() => new(Routes);

    public static TheoryData<string, string> AllRoutesForOwnerAndParticipant()
    {
        var data = new TheoryData<string, string>();
        foreach (var route in Routes)
        {
            data.Add(route, "owner");
            data.Add(route, "participant");
        }

        return data;
    }

    [Theory(DisplayName = "An authenticated user who is not at the table gets 403 on every vision and deck route, and no vision snapshot is saved")]
    [MemberData(nameof(AllRoutes))]
    public async Task Outsider_Gets403_AndNoSnapshotIsSaved(string route)
    {
        // Qui si vede solo la riga: lo storage è un doppio senza stato. Che il rifiuto arrivi anche prima della quota,
        // dell'elaborazione delle immagini e del blob lo prova VisionAndDeckReadAccessGuardTests.
        var table = await SeedTableAsync();
        var before = await CountSnapshotsAsync(table.SessionId);

        var response = await SendAsync(route, table, table.OutsiderToken);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{route}: chi chiama non siede al tavolo");
        (await CountSnapshotsAsync(table.SessionId)).Should().Be(before, "il rifiuto non deve aver scritto istantanee");
    }

    [Theory(DisplayName = "The owner and a registered participant reach every vision and deck route")]
    [MemberData(nameof(AllRoutesForOwnerAndParticipant))]
    public async Task OwnerAndParticipant_Get2xx(string route, string who)
    {
        var table = await SeedTableAsync();
        var token = who == "owner" ? table.OwnerToken : table.ParticipantToken;

        var response = await SendAsync(route, table, token);

        var expected = route == "vision-create" ? HttpStatusCode.Created : HttpStatusCode.OK;
        response.StatusCode.Should().Be(expected, $"{route} ({who}): {await response.Content.ReadAsStringAsync()}");
    }

    [Theory(DisplayName = "A session that does not exist answers 404, before the deck is looked up")]
    [MemberData(nameof(AllRoutes))]
    public async Task UnknownSession_Gets404(string route)
    {
        // Il mazzo è quello vero, e chi chiama siede al tavolo vero: con la ricerca del mazzo prima della guardia,
        // mano e scarti risponderebbero 403 («il mazzo non è di questa sessione»).
        var table = await SeedTableAsync();

        var response = await SendAsync(route, table with { SessionId = Guid.NewGuid() }, table.ParticipantToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, route);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private sealed record Table(
        Guid SessionId,
        Guid DeckId,
        Guid ParticipantSeat,
        string OwnerToken,
        string ParticipantToken,
        string OutsiderToken);

    private async Task<Table> SeedTableAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var (ownerId, ownerToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        var (participantId, participantToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        var (_, outsiderToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        var gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Vision Deck Authz Game");

        var sessionId = Guid.NewGuid();
        var participantSeat = Guid.NewGuid();
        db.SessionTrackingSessions.Add(new SessionEntity
        {
            Id = sessionId,
            UserId = ownerId,
            GameId = gameId,
            Status = "Active",
            SessionCode = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            SessionType = "Generic",
            SessionDate = DateTime.UtcNow.AddMinutes(-30),
            CreatedAt = DateTime.UtcNow,
            CreatedBy = ownerId,
            Participants = new List<ParticipantEntity>
            {
                new() { Id = Guid.NewGuid(), SessionId = sessionId, UserId = ownerId, DisplayName = "Proprietario", IsOwner = true, JoinOrder = 1, CreatedAt = DateTime.UtcNow },
                new() { Id = participantSeat, SessionId = sessionId, UserId = participantId, DisplayName = "B", JoinOrder = 2, CreatedAt = DateTime.UtcNow },
                new() { Id = Guid.NewGuid(), SessionId = sessionId, UserId = null, DisplayName = "Ospite", JoinOrder = 3, CreatedAt = DateTime.UtcNow },
            },
        });
        await db.SaveChangesAsync();

        var decks = scope.ServiceProvider.GetRequiredService<ISessionDeckRepository>();
        var deck = SessionDeck.CreateStandardDeck(sessionId, "Mazzo");
        var drawn = deck.DrawCards(participantSeat, 3);
        deck.DiscardCards(participantSeat, [drawn[0]]);
        await decks.AddAsync(deck);
        await decks.SaveChangesAsync();

        var snapshots = scope.ServiceProvider.GetRequiredService<IVisionSnapshotRepository>();
        var snapshot = VisionSnapshot.Create(sessionId, ownerId, 1, "plancia");
        snapshot.AddImage($"vision-snapshots/{sessionId:N}/plancia.jpg", "image/jpeg", 64, 64);
        snapshot.UpdateGameState("{\"round\":1}");
        await snapshots.AddAsync(snapshot);
        await snapshots.SaveChangesAsync();

        return new Table(sessionId, deck.Id, participantSeat, ownerToken, participantToken, outsiderToken);
    }

    private async Task<int> CountSnapshotsAsync(Guid sessionId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IVisionSnapshotRepository>().CountBySessionIdAsync(sessionId);
    }

    /// <summary>
    /// La richiesta di una rotta, valida in tutto. La POST porta il form del frontend
    /// (<c>sessionSnapshotsClient.ts</c>): un'immagine vera, il turno e una didascalia.
    /// </summary>
    private Task<HttpResponseMessage> SendAsync(string route, Table table, string token)
    {
        var vision = $"/api/v1/live-sessions/{table.SessionId}/vision-snapshots";
        var decks = $"/api/v1/game-sessions/{table.SessionId}/decks";
        var request = route switch
        {
            "vision-create" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, vision, token),
            "vision-list" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, vision, token),
            "vision-game-state" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"{vision}/game-state", token),
            "decks" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, decks, token),
            "hand" => TestSessionHelper.CreateAuthenticatedRequest(
                HttpMethod.Get, $"{decks}/{table.DeckId}/hand/{table.ParticipantSeat}", token),
            "discard" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"{decks}/{table.DeckId}/discard", token),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "unknown route"),
        };

        if (route == "vision-create")
        {
            request.Content = BoardPhotoForm();
        }

        return _client.SendAsync(request);
    }

    private static MultipartFormDataContent BoardPhotoForm()
    {
        using var image = new MagickImage(MagickColors.Black, 64u, 64u);
        image.AddNoise(NoiseType.Random);
        image.Format = MagickFormat.Png;
        var photo = new ByteArrayContent(image.ToByteArray());
        photo.Headers.ContentType = new MediaTypeHeaderValue("image/png");

        return new MultipartFormDataContent
        {
            { photo, "images", "plancia.png" },
            { new StringContent("1"), "turnNumber" },
            { new StringContent("plancia"), "caption" },
        };
    }
}
