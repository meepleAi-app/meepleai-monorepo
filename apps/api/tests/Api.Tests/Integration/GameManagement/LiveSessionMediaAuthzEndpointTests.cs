using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Application.Commands.SessionSnapshot;
using Api.BoundedContexts.GameManagement.Domain.Entities.SessionAttachment;
using Api.BoundedContexts.GameManagement.Domain.Entities.SessionSnapshot;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Services.Pdf;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using ImageMagick;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// Host e database per classe, come <see cref="LiveSessionParticipantAuthzHostFixture"/>: ogni test crea la propria
/// partita e i propri utenti, e asserisce solo su richieste e righe di quella partita. Lo storage è un doppio senza
/// stato, così il caricamento di una foto non dipende dal disco della macchina.
/// </summary>
public sealed class LiveSessionMediaAuthzHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "live_media_authz")
{
    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IBlobStorageService>();
            services.AddSingleton<IBlobStorageService, StatelessBlobStorage>();
        }));

    /// <summary>Accetta ogni scrittura e non conserva niente: i test leggono le righe, non i file.</summary>
    private sealed class StatelessBlobStorage : IBlobStorageService
    {
        public Task<BlobStorageResult> StoreAsync(
            Stream stream, string fileName, BlobCategory category, string resourceKey, CancellationToken ct = default)
        {
            var fileId = Guid.NewGuid().ToString("N");
            // La dimensione vera: SessionAttachment.Create rifiuta un file sotto 1 KB.
            var size = stream.CanSeek ? stream.Length : 0;
            return Task.FromResult(new BlobStorageResult(true, fileId, $"{category.ToS3Folder()}/{resourceKey}/{fileId}_{fileName}", size));
        }

        public Task<Stream?> RetrieveAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default)
            => Task.FromResult<Stream?>(null);

        public Task<bool> DeleteAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken ct = default)
            => Task.FromResult(true);

        public string GetStoragePath(string fileId, BlobCategory category, string resourceKey, string fileName)
            => $"{category.ToS3Folder()}/{resourceKey}/{fileId}_{fileName}";

        public Task<bool> ExistsAsync(string fileId, BlobCategory category, string resourceKey, CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        public Task<string?> GetPresignedDownloadUrlAsync(string fileId, BlobCategory category, string resourceKey, int? expirySeconds = null)
            => Task.FromResult<string?>(null);

        public Task<string?> GetPresignedUrlForRawKeyAsync(string rawKey, int? expirySeconds = null)
            => Task.FromResult<string?>(null);

        public Task<bool> DeleteRawKeyAsync(string rawKey, CancellationToken ct = default)
            => Task.FromResult(true);

        public Task<bool> StoreRawKeyAsync(string rawKey, Stream stream, string contentType, CancellationToken ct = default)
            => Task.FromResult(true);

        public Task<Stream?> RetrieveRawKeyAsync(string rawKey, CancellationToken ct = default)
            => Task.FromResult<Stream?>(null);
    }
}

/// <summary>
/// #5485 (1/2): le rotte degli allegati (<c>/live-sessions/{sessionId}/attachments*</c>) e delle istantanee dello stato
/// (<c>/sessions/{sessionId}/snapshots*</c>) avevano il solo <c>RequireAuthenticatedUser</c>. Chiunque avesse un account
/// e l'id di una partita poteva leggerne le foto, caricarne a nome di un altro giocatore, cancellarle e riportarne
/// indietro lo stato.
/// <para>
/// Le regole, decise il 2026-12-21:
/// <list type="bullet">
/// <item>tutte le rotte sono dei partecipanti (<c>RequireLiveSessionParticipant</c>);</item>
/// <item>creare e ripristinare un'istantanea spetta al creatore (E4);</item>
/// <item>una foto la carica il titolare del posto, oppure il creatore per un posto ospite (E2);</item>
/// <item>una foto la cancellano chi l'ha caricata e il creatore; il ruolo Host e il <c>?playerId=</c> scelto dal client
/// non contano (E3).</item>
/// </list>
/// </para>
/// <para>
/// Ogni caso negativo viola una sola regola, salvo le eccezioni qui sotto: il resto della richiesta è valido, ed è la
/// stessa richiesta che nel caso positivo passa. Ogni rifiuto su una partita che esiste controlla anche che la partita
/// non sia cambiata.
/// </para>
/// <para>
/// Le eccezioni sono volute. Su upload e DELETE chi non partecipa non è né il titolare del posto né l'autore della foto,
/// quindi lì <c>NonParticipant_Gets403_AndTheSessionIsUntouched</c> viola due regole: prova «403, e niente scritto», non
/// il filtro. Su quelle due rotte il filtro lo provano <c>NonParticipant_LearnsNothingAboutSeatsOrPhotos</c>, con un
/// posto e una foto che non esistono, e per la DELETE anche <c>Delete_ByARemovedAuthor_Gets403</c>, che viola solo il
/// filtro. <c>UnknownSession_Gets404</c> usa una partita che non esiste, per provare che il 404 viene prima del 403.
/// </para>
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5485")]
public sealed class LiveSessionMediaAuthzEndpointTests : IClassFixture<LiveSessionMediaAuthzHostFixture>
{
    private readonly WebApplicationFactory<Program> _factory;

    public LiveSessionMediaAuthzEndpointTests(LiveSessionMediaAuthzHostFixture host)
    {
        _factory = host.Factory;
    }

    public static TheoryData<string> AllRoutes() =>
    [
        "upload", "list", "get-by-id", "snapshot-photos", "delete",
        "snapshots", "snapshot-state", "create-snapshot", "restore-snapshot",
    ];

    public static TheoryData<string> ReadRoutes() =>
    [
        "list", "get-by-id", "snapshot-photos", "snapshots", "snapshot-state",
    ];

    // ── Chi non partecipa ─────────────────────────────────────────────────────────

    [Theory(DisplayName = "An authenticated user who does not take part gets 403 on every media route, and nothing changes")]
    [MemberData(nameof(AllRoutes))]
    public async Task NonParticipant_Gets403_AndTheSessionIsUntouched(string route)
    {
        var table = await CreateTableAsync();
        var (outsider, outsiderToken) = await CreateUserClientAsync();
        var before = await CountRowsAsync(table.SessionId);

        // Il DELETE porta il ?playerId= dell'autore: con quello, prima, passava chiunque.
        var response = await outsider.SendAsync(BuildRequest(route, table, outsiderToken, uploadForSeat: table.CreatorSeat, deleteAsSeat: table.CreatorSeat));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{route}: chi chiama non partecipa alla partita");
        (await CountRowsAsync(table.SessionId)).Should().Be(before, "il rifiuto non deve aver toccato allegati e istantanee");
    }

    [Theory(DisplayName = "A non-participant gets 403 where the handler alone would tell whether a seat or a photo exists")]
    [InlineData("upload")]
    [InlineData("delete")]
    public async Task NonParticipant_LearnsNothingAboutSeatsOrPhotos(string route)
    {
        // Su queste due rotte anche il gestore rifiuta chi non partecipa, ma solo dopo aver cercato il posto o la foto:
        // senza il filtro un id che non esiste risponde 404, e uno che esiste 403.
        var table = await CreateTableAsync();
        var (outsider, outsiderToken) = await CreateUserClientAsync();
        var before = await CountRowsAsync(table.SessionId);

        var response = await outsider.SendAsync(
            BuildRequest(route, table, outsiderToken, uploadForSeat: Guid.NewGuid(), attachment: Guid.NewGuid()));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{route}: la risposta non deve dipendere da cosa esiste");
        (await CountRowsAsync(table.SessionId)).Should().Be(before);
    }

    [Theory(DisplayName = "A linked player who is not the creator reads attachments and snapshots")]
    [MemberData(nameof(ReadRoutes))]
    public async Task LinkedPlayer_ReadsMedia(string route)
    {
        var table = await CreateTableAsync();

        var response = await table.PlayerClient.SendAsync(BuildRequest(route, table, table.PlayerToken));

        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{route}: B partecipa alla partita");
    }

    [Theory(DisplayName = "A route on a session that does not exist answers 404 before 403")]
    [InlineData("list")]
    [InlineData("snapshots")]
    public async Task UnknownSession_Gets404(string route)
    {
        var table = await CreateTableAsync();
        var (outsider, outsiderToken) = await CreateUserClientAsync();

        var response = await outsider.SendAsync(BuildRequest(route, table with { SessionId = Guid.NewGuid() }, outsiderToken));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── Istantanee dello stato: creare e ripristinare sono del creatore (E4) ───────────

    [Theory(DisplayName = "A linked player who is not the creator cannot create or restore a snapshot (E4)")]
    [InlineData("create-snapshot")]
    [InlineData("restore-snapshot")]
    public async Task LinkedPlayer_CannotWriteSnapshots(string route)
    {
        var table = await CreateTableAsync();
        var before = await CountRowsAsync(table.SessionId);

        var response = await table.PlayerClient.SendAsync(BuildRequest(route, table, table.PlayerToken));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{route}: B partecipa, ma non ha creato la partita");
        (await CountRowsAsync(table.SessionId)).Should().Be(before);
    }

    [Fact(DisplayName = "The creator creates a snapshot and restores one (E4)")]
    public async Task Creator_CreatesAndRestoresSnapshots()
    {
        var table = await CreateTableAsync();

        (await table.CreatorClient.SendAsync(BuildRequest("create-snapshot", table, table.CreatorToken))).StatusCode
            .Should().Be(HttpStatusCode.Created);
        (await table.CreatorClient.SendAsync(BuildRequest("restore-snapshot", table, table.CreatorToken))).StatusCode
            .Should().Be(HttpStatusCode.OK);
    }

    // ── Caricare una foto (E2) ────────────────────────────────────────────────────

    [Fact(DisplayName = "A player cannot upload a photo as another registered player (E2)")]
    public async Task Upload_ForAnotherRegisteredPlayersSeat_Gets403()
    {
        var table = await CreateTableAsync();
        var before = await CountRowsAsync(table.SessionId);

        var response = await table.PlayerClient.SendAsync(
            BuildRequest("upload", table, table.PlayerToken, uploadForSeat: table.CreatorSeat));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "il posto è del creatore, non di B");
        (await CountRowsAsync(table.SessionId)).Should().Be(before);
    }

    [Fact(DisplayName = "A player who is not the creator cannot upload a photo for a guest seat (E2)")]
    public async Task Upload_ForAGuestSeatByANonCreator_Gets403()
    {
        var table = await CreateTableAsync();
        var before = await CountRowsAsync(table.SessionId);

        var response = await table.PlayerClient.SendAsync(
            BuildRequest("upload", table, table.PlayerToken, uploadForSeat: table.GuestSeat));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "i posti ospite li carica il creatore");
        (await CountRowsAsync(table.SessionId)).Should().Be(before);
    }

    [Fact(DisplayName = "The creator cannot upload a photo as another registered player (E2)")]
    public async Task Upload_CreatorForARegisteredPlayersSeat_Gets403()
    {
        var table = await CreateTableAsync();
        var before = await CountRowsAsync(table.SessionId);

        var response = await table.CreatorClient.SendAsync(
            BuildRequest("upload", table, table.CreatorToken, uploadForSeat: table.PlayerSeat));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "il posto di B è di B, anche per chi ha creato la partita");
        (await CountRowsAsync(table.SessionId)).Should().Be(before);
    }

    [Fact(DisplayName = "A player uploads a photo for their own seat, the creator for a guest seat (E2)")]
    public async Task Upload_OwnSeatAndCreatorForGuest_Succeed()
    {
        var table = await CreateTableAsync();

        var own = await table.PlayerClient.SendAsync(BuildRequest("upload", table, table.PlayerToken, uploadForSeat: table.PlayerSeat));
        var forGuest = await table.CreatorClient.SendAsync(BuildRequest("upload", table, table.CreatorToken, uploadForSeat: table.GuestSeat));

        own.StatusCode.Should().Be(HttpStatusCode.Created, await own.Content.ReadAsStringAsync());
        forGuest.StatusCode.Should().Be(HttpStatusCode.Created, await forGuest.Content.ReadAsStringAsync());
    }

    // ── Cancellare una foto (E3) ──────────────────────────────────────────────────

    [Fact(DisplayName = "A player cannot delete someone else's photo by passing the author's seat (E3)")]
    public async Task Delete_SomeoneElsesPhotoWithTheAuthorsSeat_Gets403()
    {
        var table = await CreateTableAsync();

        var response = await table.PlayerClient.SendAsync(
            BuildRequest("delete", table, table.PlayerToken, deleteAsSeat: table.CreatorSeat));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "la foto è del creatore: il posto passato dal client non conta");
        (await AttachmentStillThereAsync(table.CreatorAttachment)).Should().BeTrue();
    }

    [Fact(DisplayName = "A player with the Host role who is not the creator cannot delete someone else's photo (E3)")]
    public async Task Delete_ByAHostRoleWhoIsNotTheCreator_Gets403()
    {
        var table = await CreateTableAsync(playerRole: PlayerRole.Host);

        var response = await table.PlayerClient.SendAsync(
            BuildRequest("delete", table, table.PlayerToken, deleteAsSeat: table.PlayerSeat));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "il ruolo Host non è chi ha creato la partita");
        (await AttachmentStillThereAsync(table.CreatorAttachment)).Should().BeTrue();
    }

    [Fact(DisplayName = "The author deletes their own photo without passing any seat (E3)")]
    public async Task Delete_ByTheAuthor_Succeeds()
    {
        var table = await CreateTableAsync();

        var response = await table.PlayerClient.SendAsync(
            BuildRequest("delete", table, table.PlayerToken, attachment: table.PlayerAttachment));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        (await AttachmentStillThereAsync(table.PlayerAttachment)).Should().BeFalse();
    }

    [Fact(DisplayName = "The creator deletes another player's photo without passing any seat (E3)")]
    public async Task Delete_ByTheCreator_Succeeds()
    {
        var table = await CreateTableAsync();

        var response = await table.CreatorClient.SendAsync(
            BuildRequest("delete", table, table.CreatorToken, attachment: table.PlayerAttachment));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        (await AttachmentStillThereAsync(table.PlayerAttachment)).Should().BeFalse();
    }

    [Fact(DisplayName = "A player removed from the session can no longer delete the photo they uploaded")]
    public async Task Delete_ByARemovedAuthor_Gets403()
    {
        // Per il gestore B resta l'autore: il suo posto c'è ancora, solo inattivo. Lo ferma il filtro dei partecipanti,
        // ed è l'unica regola che questo caso viola.
        var table = await CreateTableAsync();
        await RemovePlayerAsync(table.SessionId, table.PlayerSeat);

        var response = await table.PlayerClient.SendAsync(
            BuildRequest("delete", table, table.PlayerToken, attachment: table.PlayerAttachment));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "B non partecipa più alla partita");
        (await AttachmentStillThereAsync(table.PlayerAttachment)).Should().BeTrue();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private async Task RemovePlayerAsync(Guid sessionId, Guid seat)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new RemovePlayerFromLiveSessionCommand(sessionId, seat));
    }

    /// <summary>
    /// Una partita avviata con tre posti: il creatore (primo, quindi Host), B collegato a un account, e un ospite.
    /// Una foto del creatore e una di B, tutte e due legate all'istantanea 0, che esiste. Avviata perché upload e
    /// ripristino rispondono 409 a una partita non attiva: un caso negativo deve violare solo la regola che nomina.
    /// </summary>
    private sealed record Table(
        Guid SessionId,
        HttpClient CreatorClient,
        string CreatorToken,
        HttpClient PlayerClient,
        string PlayerToken,
        Guid CreatorSeat,
        Guid PlayerSeat,
        Guid GuestSeat,
        Guid CreatorAttachment,
        Guid PlayerAttachment);

    private async Task<Table> CreateTableAsync(PlayerRole playerRole = PlayerRole.Player)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var attachments = scope.ServiceProvider.GetRequiredService<ISessionAttachmentRepository>();

        var creatorId = await SeedUserAsync(db);
        var (_, creatorToken) = await TestSessionHelper.CreateUserSessionAsync(db, creatorId);
        var playerId = await SeedUserAsync(db);
        var (_, playerToken) = await TestSessionHelper.CreateUserSessionAsync(db, playerId);

        var sessionId = await mediator.Send(new CreateLiveSessionCommand(UserId: creatorId, GameName: "Media Authz Game", GameId: null));
        var creatorSeat = await mediator.Send(new AddPlayerToLiveSessionCommand(
            SessionId: sessionId, DisplayName: "Creatore", Color: PlayerColor.Red, UserId: creatorId));
        var playerSeat = await mediator.Send(new AddPlayerToLiveSessionCommand(
            SessionId: sessionId, DisplayName: "B", Color: PlayerColor.Blue, UserId: playerId, Role: playerRole));
        var guestSeat = await mediator.Send(new AddPlayerToLiveSessionCommand(
            SessionId: sessionId, DisplayName: "Ospite", Color: PlayerColor.Green, UserId: null));
        var creatorClient = ClientFor(creatorToken);
        var start = await creatorClient.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post, $"/api/v1/live-sessions/{sessionId}/start", creatorToken));
        start.StatusCode.Should().Be(HttpStatusCode.NoContent, await start.Content.ReadAsStringAsync());
        await mediator.Send(new CreateSnapshotCommand(sessionId, SnapshotTrigger.ManualSave, "inizio", creatorId));

        var creatorAttachment = SessionAttachment.Create(
            sessionId, creatorSeat, AttachmentType.BoardState, $"session-photos/{sessionId:N}/c.png", "image/png", 2048, snapshotIndex: 0);
        var playerAttachment = SessionAttachment.Create(
            sessionId, playerSeat, AttachmentType.BoardState, $"session-photos/{sessionId:N}/b.png", "image/png", 2048, snapshotIndex: 0);
        await attachments.AddAsync(creatorAttachment);
        await attachments.AddAsync(playerAttachment);
        await attachments.SaveChangesAsync();

        return new Table(
            sessionId,
            creatorClient, creatorToken,
            ClientFor(playerToken), playerToken,
            creatorSeat, playerSeat, guestSeat,
            creatorAttachment.Id, playerAttachment.Id);
    }

    /// <summary>
    /// La richiesta di una rotta, valida in tutto. <paramref name="attachment"/> è la foto letta o cancellata (quella
    /// del creatore se manca), <paramref name="uploadForSeat"/> il posto del form di upload (quello di B se manca), e
    /// <paramref name="deleteAsSeat"/> il <c>?playerId=</c> che il client passava al DELETE.
    /// </summary>
    private static HttpRequestMessage BuildRequest(
        string route, Table table, string token, Guid? uploadForSeat = null, Guid? deleteAsSeat = null, Guid? attachment = null)
    {
        var photo = attachment ?? table.CreatorAttachment;
        var live = $"/api/v1/live-sessions/{table.SessionId}";
        var snapshots = $"/api/v1/sessions/{table.SessionId}/snapshots";
        var request = route switch
        {
            "upload" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, $"{live}/attachments", token),
            "list" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"{live}/attachments", token),
            "get-by-id" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"{live}/attachments/{photo}", token),
            "snapshot-photos" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"{live}/snapshots/0/photos", token),
            "delete" => TestSessionHelper.CreateAuthenticatedRequest(
                HttpMethod.Delete,
                deleteAsSeat is { } seat
                    ? $"{live}/attachments/{photo}?playerId={seat}"
                    : $"{live}/attachments/{photo}",
                token),
            "snapshots" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, snapshots, token),
            "snapshot-state" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, $"{snapshots}/0", token),
            "create-snapshot" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, snapshots, token),
            "restore-snapshot" => TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, $"{snapshots}/0/restore", token),
            _ => throw new ArgumentOutOfRangeException(nameof(route), route, "unknown route"),
        };

        if (route == "upload")
        {
            request.Content = PhotoForm(uploadForSeat ?? table.PlayerSeat);
        }
        else if (route == "create-snapshot")
        {
            request.Content = JsonContent.Create(new { description = "salvataggio" });
        }

        return request;
    }

    /// <summary>Il form del frontend (<c>sessionAttachmentsClient.ts</c>): un PNG vero oltre 1 KB, tipo e posto.</summary>
    private static MultipartFormDataContent PhotoForm(Guid seat)
    {
        using var image = new MagickImage(MagickColors.Black, 64u, 64u);
        image.AddNoise(NoiseType.Random);
        image.Format = MagickFormat.Png;
        var bytes = image.ToByteArray();
        bytes.Length.Should().BeGreaterThan(1024, "the upload validator refuses files under 1 KB");

        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        return new MultipartFormDataContent
        {
            { file, "file", "plancia.png" },
            { new StringContent(nameof(AttachmentType.BoardState)), "attachmentType" },
            { new StringContent(seat.ToString()), "playerId" },
        };
    }

    /// <summary>Allegati non cancellati e istantanee della partita: ogni scrittura riuscita ne cambia uno.</summary>
    private async Task<(int Attachments, int Snapshots)> CountRowsAsync(Guid sessionId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var attachments = scope.ServiceProvider.GetRequiredService<ISessionAttachmentRepository>();
        var snapshots = scope.ServiceProvider.GetRequiredService<ISessionSnapshotRepository>();
        return ((await attachments.GetBySessionIdAsync(sessionId)).Count, await snapshots.GetSnapshotCountAsync(sessionId));
    }

    private async Task<bool> AttachmentStillThereAsync(Guid attachmentId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var attachments = scope.ServiceProvider.GetRequiredService<ISessionAttachmentRepository>();
        return await attachments.GetByIdAsync(attachmentId) is not null;
    }

    private HttpClient ClientFor(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{TestSessionHelper.SessionCookieName}={token}");
        return client;
    }

    private async Task<(HttpClient Client, string Token)> CreateUserClientAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, token) = await TestSessionHelper.CreateUserSessionAsync(db);
        return (ClientFor(token), token);
    }

    private static async Task<Guid> SeedUserAsync(MeepleAiDbContext db)
    {
        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"media-authz-{userId:N}@test.local",
            DisplayName = "Media Authz User",
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        return userId;
    }
}
