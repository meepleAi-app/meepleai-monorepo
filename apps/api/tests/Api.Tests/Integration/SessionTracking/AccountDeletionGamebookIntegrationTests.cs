using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.ValueObjects;
using Api.BoundedContexts.SessionTracking.Infrastructure.Services;
using Api.Infrastructure;
using Api.Routing;
using Api.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.SessionTracking;

/// <summary>
/// La fixture di <see cref="AccountDeletionGamebookIntegrationTests"/>: host per classe, database per test, con lo storage
/// delle foto dei gamebook e il modello che traduce sostituiti da doppi.
/// </summary>
/// <remarks>
/// I doppi vivono quanto la classe: registrano le chiamate di tutti i test, e i test le leggono per le chiavi e i testi
/// loro, che sono unici.
/// </remarks>
public sealed class AccountDeletionGamebookHostFixture : SharedHostPerTestDatabaseFixture
{
    public AccountDeletionGamebookHostFixture(SharedTestcontainersFixture shared)
        : base(shared, "gamebook_cascade")
    {
        Storage = new RecordingGamebookPhotoStorage(() => CurrentConnectionString);
        Llm = new Mock<ILlmService>();
        Llm.Setup(l => l.GenerateCompletionStreamAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string userPrompt, RequestSource _, CancellationToken _) =>
            {
                Prompts.Enqueue(userPrompt);
                return Translation();
            });
    }

    internal RecordingGamebookPhotoStorage Storage { get; }

    internal Mock<ILlmService> Llm { get; }

    /// <summary>The source texts the model was asked to translate.</summary>
    public ConcurrentQueue<string> Prompts { get; } = new();

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGamebookPhotoStorage>();
            services.AddSingleton<IGamebookPhotoStorage>(Storage);
            services.RemoveAll<ILlmService>();
            services.AddScoped(_ => Llm.Object);
        }));

    private static async IAsyncEnumerable<StreamChunk> Translation()
    {
        yield return new StreamChunk("L'alveare si risveglia.", IsFinal: false);
        await Task.Yield();
        yield return new StreamChunk(null, IsFinal: true, Usage: new LlmUsage(50, 10, 60));
    }
}

/// <summary>
/// Lo storage finto delle foto dei gamebook. A ogni cancellazione registra la chiave e quante righe di
/// <c>gamebook_photo_artifacts</c> la portano ancora, lette su una connessione sua: zero vuol dire che la riga se n'è
/// andata ed è stato fatto commit, perché una DELETE non ancora confermata, da un'altra connessione, non si vede.
/// </summary>
internal sealed class RecordingGamebookPhotoStorage(Func<string?> connectionString) : IGamebookPhotoStorage
{
    private readonly ConcurrentDictionary<string, bool> _failing = new(StringComparer.Ordinal);
    private int _armed;

    public ConcurrentQueue<(Guid CampaignId, string Key)> Uploads { get; } = new();

    public ConcurrentQueue<(string Key, long RowsLeft)> Deletions { get; } = new();

    /// <summary>
    /// Makes the first deletion of one of these keys fail, after recording it: whatever the order the files come in,
    /// there are files after the one that fails.
    /// </summary>
    public void FailTheFirstOf(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            _failing[key] = true;
        }

        Interlocked.Exchange(ref _armed, 1);
    }

    public Task<string> UploadAsync(
        Stream photoStream, string contentType, Guid campaignId, Guid photoId, CancellationToken cancellationToken)
    {
        var key = $"gamebook-photos/{campaignId:N}|{photoId:N}";
        Uploads.Enqueue((campaignId, key));
        return Task.FromResult(key);
    }

    public Task<Stream> RetrieveAsync(string storageKey, CancellationToken cancellationToken) =>
        Task.FromResult<Stream>(new MemoryStream([0xFF, 0xD8, 0xFF]));

    public async Task DeleteAsync(string storageKey, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString());
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM session_tracking.gamebook_photo_artifacts WHERE s3_key = @key", connection);
        command.Parameters.AddWithValue("key", storageKey);
        var rowsLeft = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        Deletions.Enqueue((storageKey, rowsLeft));

        if (_failing.ContainsKey(storageKey) && Interlocked.Exchange(ref _armed, 0) == 1)
        {
            throw new IOException("the storage refused the delete (#5515 test)");
        }
    }
}

/// <summary>
/// #5515, gruppo I: il progresso e le foto dei gamebook hanno chiavi <c>CASCADE</c> verso la campagna e verso il libro.
/// La cancellazione di un account, da tutte e due le strade (<c>DELETE /users/me</c> e <c>DELETE /admin/users/{id}</c>),
/// porta via le sue campagne e i suoi libri personali, e con loro il progresso e le foto, anche quelle delle campagne degli
/// altri sui suoi libri; i file delle foto si cancellano dopo il commit, e un errore dello storage non ferma la
/// cancellazione. Se la cancellazione non va a buon fine, righe e file restano. I tre comandi che ricevono il libro dal
/// client rispondono 404 a un libro che non c'è, prima di scrivere.
/// </summary>
/// <remarks>
/// La cancellazione si fa fallire con un trigger che rifiuta la DELETE della riga dell'utente, come in
/// <c>AccountDeletionNotificationsAndSlackIntegrationTests</c>: è l'ultimo passo, quindi tutto il resto è già successo.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionGamebookIntegrationTests
    : IClassFixture<AccountDeletionGamebookHostFixture>, IAsyncLifetime
{
    private readonly AccountDeletionGamebookHostFixture _fixture;

    public AccountDeletionGamebookIntegrationTests(AccountDeletionGamebookHostFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 🔴 BeginTestAsync DEVE precedere ogni uso dell'host (#4050).
    public ValueTask InitializeAsync() => _fixture.BeginTestAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ---- account deletion ----

    [Fact]
    public async Task DeletingOnesOwnAccount_TakesItsGamebookProgressAndPhotos_AndDeletesTheFilesAfterTheCommit()
    {
        var world = await SeedWorldAsync();

        var response = await SendAsync(world.DepartingToken, HttpMethod.Delete, "/api/v1/users/me");

        await ShouldHaveGoneAsync(response, world);
    }

    [Fact]
    public async Task AnAdminDeletingTheAccount_TakesItsGamebookProgressAndPhotos_AndDeletesTheFilesAfterTheCommit()
    {
        var world = await SeedWorldAsync();
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));

        var response = await SendAsync(adminToken, HttpMethod.Delete, $"/api/v1/admin/users/{world.DepartingId}");

        await ShouldHaveGoneAsync(response, world);
    }

    [Fact]
    public async Task DeletingOnesOwnAccount_WhenTheUserRowIsRefused_KeepsTheRowsAndTheFiles()
    {
        var world = await SeedWorldAsync();
        await RefuseTheDeletionOfTheUserRowAsync(world.DepartingId);

        var response = await SendAsync(world.DepartingToken, HttpMethod.Delete, "/api/v1/users/me");

        await ShouldHaveStayedAsync(response, world);
    }

    [Fact]
    public async Task AnAdminDeletion_WhenTheUserRowIsRefused_KeepsTheRowsAndTheFiles()
    {
        var world = await SeedWorldAsync();
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));
        await RefuseTheDeletionOfTheUserRowAsync(world.DepartingId);

        var response = await SendAsync(adminToken, HttpMethod.Delete, $"/api/v1/admin/users/{world.DepartingId}");

        await ShouldHaveStayedAsync(response, world);
    }

    [Fact]
    public async Task DeletingOnesOwnAccount_WhenTheStorageFailsOnAFile_StillDeletesTheAccount_AndTheOtherFiles()
    {
        var world = await SeedWorldAsync();
        _fixture.Storage.FailTheFirstOf(world.GoingKeys);

        var response = await SendAsync(world.DepartingToken, HttpMethod.Delete, "/api/v1/users/me");

        // The rows are gone, and every file was asked for: the first one the storage refused, and the ones after it.
        await ShouldHaveGoneAsync(response, world);
    }

    // ---- the book the client names must exist ----

    [Fact]
    public async Task UpdatingTheProgress_OfABookThatDoesNotExist_Answers404AndWritesNothing_AndOfARealBookWrites()
    {
        var (userId, token) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (campaign, book) = await SeedCampaignWithBookAsync(userId);
        var invented = Guid.NewGuid();

        var refused = await SendAsync(token, HttpMethod.Put, $"/api/v1/gamebook/campaigns/{campaign}/progress",
            new UpdateGamebookProgressRequest(invented, 12));

        refused.StatusCode.Should().Be(HttpStatusCode.NotFound, await refused.Content.ReadAsStringAsync(Ct));
        (await CountProgressAsync(campaign)).Should().Be(0, "nothing is written for a book that does not exist");

        var accepted = await SendAsync(token, HttpMethod.Put, $"/api/v1/gamebook/campaigns/{campaign}/progress",
            new UpdateGamebookProgressRequest(book, 12));

        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync(Ct));
        (await CountProgressAsync(campaign, book)).Should().Be(1);

        // A book deleted logically still satisfies the key, and was accepted before it: it still is.
        var deletedBook = await WithDbAsync(async db =>
        {
            var deleted = Book(Guid.NewGuid(), owner: null, createdBy: userId);
            deleted.SoftDelete(userId);
            db.GameBooks.Add(deleted);
            await db.SaveChangesAsync(Ct);
            return deleted.Id;
        });
        var onADeletedBook = await SendAsync(token, HttpMethod.Put, $"/api/v1/gamebook/campaigns/{campaign}/progress",
            new UpdateGamebookProgressRequest(deletedBook, 3));

        onADeletedBook.StatusCode.Should().Be(HttpStatusCode.OK, await onADeletedBook.Content.ReadAsStringAsync(Ct));
        (await CountProgressAsync(campaign, deletedBook)).Should().Be(1);
    }

    [Fact]
    public async Task UploadingAPhoto_OfABookThatDoesNotExist_Answers404BeforeTheUpload_AndOfARealBookUploads()
    {
        var (userId, token) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (campaign, book) = await SeedCampaignWithBookAsync(userId);
        var invented = Guid.NewGuid();

        var refused = await UploadAsync(token, campaign, invented);

        refused.StatusCode.Should().Be(HttpStatusCode.NotFound, await refused.Content.ReadAsStringAsync(Ct));
        _fixture.Storage.Uploads.Should().NotContain(u => u.CampaignId == campaign,
            "the file is not uploaded for a book that does not exist, so it cannot stay behind without a row");
        (await CountPhotosAsync(campaign)).Should().Be(0);

        var accepted = await UploadAsync(token, campaign, book);

        accepted.StatusCode.Should().Be(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync(Ct));
        _fixture.Storage.Uploads.Should().ContainSingle(u => u.CampaignId == campaign);
        (await CountPhotosAsync(campaign, book)).Should().Be(1);
    }

    [Fact]
    public async Task TranslatingASegment_ForABookThatDoesNotExist_Answers404BeforeTheModel_AndForARealBookAdvancesIt()
    {
        var (userId, token) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (campaign, book) = await SeedCampaignWithBookAsync(userId);
        var sourceText = $"The Hive awakens {Guid.NewGuid():N}.";
        var photo = await WithDbAsync(async db =>
        {
            var artifact = GamebookPhotoArtifact.Create(campaign, book, $"gamebook-photos/{campaign:N}|{Guid.NewGuid():N}");
            artifact.RecordSegments([GamebookSegment.Create(1, sourceText, null)], sourceText);
            db.GamebookPhotoArtifacts.Add(artifact);
            await db.SaveChangesAsync(Ct);
            return artifact.Id;
        });
        var invented = Guid.NewGuid();

        var refused = await SendAsync(token, HttpMethod.Get, TranslateUrl(campaign, photo, invented));

        refused.StatusCode.Should().Be(HttpStatusCode.NotFound, await refused.Content.ReadAsStringAsync(Ct));
        _fixture.Prompts.Should().NotContain(sourceText, "the model is not asked to translate for a book that does not exist");
        (await CountProgressAsync(campaign)).Should().Be(0);
        (await CountTranslatedParagraphsAsync(campaign)).Should().Be(0);

        var accepted = await SendAsync(token, HttpMethod.Get, TranslateUrl(campaign, photo, book));

        var body = await accepted.Content.ReadAsStringAsync(Ct);
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().Contain("\"isComplete\":true").And.NotContain("INTERNAL_ERROR");
        _fixture.Prompts.Should().Contain(sourceText);
        (await CountProgressAsync(campaign, book)).Should().Be(1, "the translation advances the progress of the book");
    }

    // ---- the world ----

    /// <summary>
    /// The departing user owns two campaigns, one of them deleted (logically, through the API), and a personal book.
    /// Another user has a campaign with photos and progress on a community book (they stay) and on the departing
    /// user's personal book (they go with it).
    /// </summary>
    private sealed record World(
        Guid DepartingId,
        string DepartingToken,
        Guid OtherCampaign,
        Guid CommunityBook,
        Guid PersonalBook,
        List<string> GoingKeys,
        string StayingKey,
        List<Guid> GoingProgress,
        Guid StayingProgress)
    {
        public IEnumerable<string> Keys => GoingKeys.Append(StayingKey);
    }

    private async Task<World> SeedWorldAsync()
    {
        var (departingId, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (otherId, _) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var game = Guid.NewGuid();

        var community = Book(game, owner: null, createdBy: otherId);
        var personal = Book(game, owner: departingId, createdBy: departingId);
        var owned = GamebookCampaignSession.Create(GameRef.Shared(game), departingId, "Sua");
        var deleted = GamebookCampaignSession.Create(GameRef.Shared(game), departingId, "Cancellata");
        var others = GamebookCampaignSession.Create(GameRef.Shared(game), otherId, "Dell'altro");

        var goingKeys = new List<string>();
        var goingProgress = new List<Guid>();
        Guid stayingProgress = default;
        string stayingKey = string.Empty;
        await WithDbAsync(async db =>
        {
            db.GameBooks.AddRange(community, personal);
            db.GamebookCampaignSessions.AddRange(owned, deleted, others);
            await db.SaveChangesAsync(Ct);

            foreach (var (campaign, book) in new[] { (owned, community), (owned, personal), (others, personal) })
            {
                var progress = SessionBookProgress.Create(campaign.Id, book.Id, "§1");
                db.SessionBookProgresses.Add(progress);
                goingProgress.Add(progress.Id);
            }

            var kept = SessionBookProgress.Create(others.Id, community.Id, "§1");
            db.SessionBookProgresses.Add(kept);
            stayingProgress = kept.Id;

            foreach (var (campaign, book) in new[]
                     {
                         (owned, community), (owned, personal), (deleted, community), (others, personal),
                     })
            {
                goingKeys.Add(AddPhoto(db, campaign.Id, book.Id));
            }

            stayingKey = AddPhoto(db, others.Id, community.Id);
            await db.SaveChangesAsync(Ct);
            return 0;
        });

        // A campaign deleted by its owner is deleted logically: its photos stay, and the account deletion takes them.
        var softDelete = await SendAsync(departingToken, HttpMethod.Delete, $"/api/v1/gamebook/campaigns/{deleted.Id}");
        softDelete.StatusCode.Should().Be(HttpStatusCode.NoContent, await softDelete.Content.ReadAsStringAsync(Ct));

        return new World(departingId, departingToken, others.Id, community.Id, personal.Id,
            goingKeys, stayingKey, goingProgress, stayingProgress);
    }

    private static GameBook Book(Guid game, Guid? owner, Guid createdBy) =>
        owner is { } user
            ? GameBook.CreatePersonal(GameRef.Shared(game), user, "Personale", GameBookRole.Tutorial,
                ParagraphScheme.ParagraphNumber, "en", sequentialRead: false, kbSourceDocId: null, physicalOnly: false)
            : GameBook.CreateCommunity(GameRef.Shared(game), "Comunitario", GameBookRole.Tutorial,
                ParagraphScheme.ParagraphNumber, "en", sequentialRead: false, kbSourceDocId: null, physicalOnly: false,
                createdBy: createdBy);

    private static string AddPhoto(MeepleAiDbContext db, Guid campaign, Guid book)
    {
        var photo = GamebookPhotoArtifact.Create(campaign, book, $"gamebook-photos/{campaign:N}|{Guid.NewGuid():N}");
        db.GamebookPhotoArtifacts.Add(photo);
        return photo.S3Key;
    }

    private async Task<(Guid Campaign, Guid Book)> SeedCampaignWithBookAsync(Guid ownerId) =>
        await WithDbAsync(async db =>
        {
            var game = Guid.NewGuid();
            var campaign = GamebookCampaignSession.Create(GameRef.Shared(game), ownerId, "Campagna");
            var book = Book(game, owner: null, createdBy: ownerId);
            db.GamebookCampaignSessions.Add(campaign);
            db.GameBooks.Add(book);
            await db.SaveChangesAsync(Ct);
            return (campaign.Id, book.Id);
        });

    // ---- outcomes ----

    private async Task ShouldHaveGoneAsync(HttpResponseMessage response, World world)
    {
        response.IsSuccessStatusCode.Should().BeTrue(
            $"the account must be deletable; the answer was {(int)response.StatusCode} "
            + await response.Content.ReadAsStringAsync(Ct));

        (await CountPhotosByKeyAsync(world.GoingKeys)).Should().Be(0,
            "the photos of its campaigns, the deleted one too, and of its personal book go with the account");
        (await CountPhotosByKeyAsync([world.StayingKey])).Should().Be(1, "another user's photo of a community book stays");
        (await CountProgressByIdAsync(world.GoingProgress)).Should().Be(0);
        (await CountProgressByIdAsync([world.StayingProgress])).Should().Be(1);
        (await CountBooksAsync(world.PersonalBook)).Should().Be(0);
        (await CountBooksAsync(world.CommunityBook)).Should().Be(1);

        // IAfterCommitWork runs inside the commit, so before the answer; the double read the rows from its own connection.
        var deletions = _fixture.Storage.Deletions.Where(d => world.Keys.Contains(d.Key)).ToList();
        deletions.Select(d => d.Key).Should().BeEquivalentTo(world.GoingKeys,
            "each file of a photo that went is deleted once, and the file of the photo that stays is not");
        deletions.Should().OnlyContain(d => d.RowsLeft == 0, "the files are deleted after the commit of the rows");
    }

    private async Task ShouldHaveStayedAsync(HttpResponseMessage response, World world)
    {
        response.IsSuccessStatusCode.Should().BeFalse(
            "the users row was refused: " + await response.Content.ReadAsStringAsync(Ct));

        (await CountAsync(Count.User, ("id", world.DepartingId)))
            .Should().Be(1, "the deletion rolled back");
        (await CountPhotosByKeyAsync(world.GoingKeys)).Should().Be(world.GoingKeys.Count);
        (await CountProgressByIdAsync(world.GoingProgress)).Should().Be(world.GoingProgress.Count);
        (await CountBooksAsync(world.PersonalBook)).Should().Be(1);
        _fixture.Storage.Deletions.Should().NotContain(d => world.Keys.Contains(d.Key),
            "the files wait for a commit that did not come: their rows are still there");
    }

    // ---- plumbing ----

    private static string TranslateUrl(Guid campaign, Guid photo, Guid book) =>
        $"/api/v1/gamebook/campaigns/{campaign}/photos/translate?photoId={photo}&paragraphNumber=1&gameBookId={book}";

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri)
    {
        var client = _fixture.Factory.CreateClient();
        return await client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(method, uri, token), Ct);
    }

    private async Task<HttpResponseMessage> SendAsync<T>(string token, HttpMethod method, string uri, T body)
    {
        var client = _fixture.Factory.CreateClient();
        return await client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(method, uri, token, body), Ct);
    }

    private async Task<HttpResponseMessage> UploadAsync(string token, Guid campaign, Guid book)
    {
        var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post, $"/api/v1/gamebook/campaigns/{campaign}/photos", token);
        var file = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0]);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        request.Content = new MultipartFormDataContent
        {
            { file, "file", "pagina.jpg" },
            { new StringContent(book.ToString()), "gameBookId" },
        };
        var client = _fixture.Factory.CreateClient();
        return await client.SendAsync(request, Ct);
    }

    private Task<long> CountPhotosByKeyAsync(IReadOnlyCollection<string> keys) =>
        CountAsync(Count.PhotosByKey, ("keys", keys.ToArray()));

    private Task<long> CountPhotosAsync(Guid campaign) => CountAsync(Count.PhotosOfCampaign, ("campaign", campaign));

    private Task<long> CountPhotosAsync(Guid campaign, Guid book) =>
        CountAsync(Count.PhotosOfCampaignAndBook, ("campaign", campaign), ("book", book));

    private Task<long> CountProgressByIdAsync(IReadOnlyCollection<Guid> ids) =>
        CountAsync(Count.ProgressById, ("ids", ids.ToArray()));

    private Task<long> CountProgressAsync(Guid campaign) => CountAsync(Count.ProgressOfCampaign, ("campaign", campaign));

    private Task<long> CountProgressAsync(Guid campaign, Guid book) =>
        CountAsync(Count.ProgressOfCampaignAndBook, ("campaign", campaign), ("book", book));

    private Task<long> CountTranslatedParagraphsAsync(Guid campaign) =>
        CountAsync(Count.TranslatedParagraphsOfCampaign, ("campaign", campaign));

    private Task<long> CountBooksAsync(Guid book) => CountAsync(Count.Book, ("book", book));

    private enum Count
    {
        User,
        PhotosByKey,
        PhotosOfCampaign,
        PhotosOfCampaignAndBook,
        ProgressById,
        ProgressOfCampaign,
        ProgressOfCampaignAndBook,
        TranslatedParagraphsOfCampaign,
        Book,
    }

    private async Task<long> CountAsync(Count count, params (string Name, object Value)[] parameters)
    {
        // Constant texts only (CA2100): the values go in as parameters.
        var sql = count switch
        {
            Count.User => "SELECT count(*) FROM users WHERE \"Id\" = @id",
            Count.PhotosByKey =>
                "SELECT count(*) FROM session_tracking.gamebook_photo_artifacts WHERE s3_key = ANY(@keys)",
            Count.PhotosOfCampaign =>
                "SELECT count(*) FROM session_tracking.gamebook_photo_artifacts WHERE campaign_id = @campaign",
            Count.PhotosOfCampaignAndBook =>
                "SELECT count(*) FROM session_tracking.gamebook_photo_artifacts "
                + "WHERE campaign_id = @campaign AND game_book_id = @book",
            Count.ProgressById =>
                "SELECT count(*) FROM session_tracking.gamebook_session_book_progress WHERE id = ANY(@ids)",
            Count.ProgressOfCampaign =>
                "SELECT count(*) FROM session_tracking.gamebook_session_book_progress WHERE campaign_session_id = @campaign",
            Count.ProgressOfCampaignAndBook =>
                "SELECT count(*) FROM session_tracking.gamebook_session_book_progress "
                + "WHERE campaign_session_id = @campaign AND game_book_id = @book",
            Count.TranslatedParagraphsOfCampaign =>
                "SELECT count(*) FROM session_tracking.translated_paragraphs WHERE campaign_id = @campaign",
            Count.Book => "SELECT count(*) FROM game_books WHERE id = @book",
            _ => throw new ArgumentOutOfRangeException(nameof(count), count, "not a count of this test"),
        };
        await using var connection = new NpgsqlConnection(_fixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private async Task RefuseTheDeletionOfTheUserRowAsync(Guid userId)
    {
        const string trigger = """
            CREATE TABLE refused_user_deletes_5515 (id uuid PRIMARY KEY);
            CREATE FUNCTION refuse_user_delete_5515() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM refused_user_deletes_5515 r WHERE r.id = OLD."Id") THEN
                    RAISE EXCEPTION 'the test refuses the delete of this user (#5515)';
                END IF;
                RETURN OLD;
            END $$;
            CREATE TRIGGER refuse_user_delete_5515 BEFORE DELETE ON users
                FOR EACH ROW EXECUTE FUNCTION refuse_user_delete_5515();
            """;
        await using var connection = new NpgsqlConnection(_fixture.CurrentConnectionString);
        await connection.OpenAsync(Ct);
        await using (var create = new NpgsqlCommand(trigger, connection))
        {
            await create.ExecuteNonQueryAsync(Ct);
        }

        await using var refuse = new NpgsqlCommand("INSERT INTO refused_user_deletes_5515 (id) VALUES (@id)", connection);
        refuse.Parameters.AddWithValue("id", userId);
        await refuse.ExecuteNonQueryAsync(Ct);
    }
}
