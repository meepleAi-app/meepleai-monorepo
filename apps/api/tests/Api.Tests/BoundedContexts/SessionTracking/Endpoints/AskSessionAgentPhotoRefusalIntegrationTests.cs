using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Api.Infrastructure;
using Api.Infrastructure.Entities.SessionTracking;
using Api.Services;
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

namespace Api.Tests.BoundedContexts.SessionTracking.Endpoints;

/// <summary>
/// Host e database per classe. Il gateway è un doppio che risponde sempre: così una domanda che arriva al modello
/// lascia due messaggi nella chat, e una che non ci arriva non ne lascia nessuno. Il doppio vive quanto la classe, quindi
/// ogni test cerca nelle sue chiamate solo la propria domanda.
/// </summary>
public sealed class AskSessionAgentPhotoRefusalHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "st_ask_agent_photo")
{
    internal Mock<ILlmService> Llm { get; } = AnsweringGateway();

    private static Mock<ILlmService> AnsweringGateway()
    {
        var llm = new Mock<ILlmService>();
        llm.Setup(s => s.GenerateCompletionAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<RequestSource>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(LlmCompletionResult.CreateSuccess("Si pescano due carte."));
        return llm;
    }

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILlmService>();
            services.AddSingleton(Llm.Object);
        }));
}

/// <summary>
/// #5467: la visione LLM in sessione è ritirata. Una richiesta ask-agent con una foto si rifiuta con 422, sia dal form
/// (com'era il client) sia dal corpo JSON (che lega <c>images</c> al comando): non riceve una risposta che ignora la foto.
/// <para>
/// Ogni rifiuto viola una sola regola, la foto: chi chiama è il proprietario e scrive come il suo posto al tavolo, e la
/// domanda è quella che il caso positivo accetta. Ogni forma della richiesta ha il suo caso positivo, la stessa domanda
/// senza foto, che prova anche che il gestore si compone dal contenitore vero dopo il ritiro dell'estrattore.
/// </para>
/// <para>
/// Sul filo il rifiuto è quello del validatore, che nella pipeline gira prima del gestore: 422 <c>validation_error</c>
/// con un solo errore, su <c>Images</c>. Il rifiuto del gestore (<c>agent_photos_not_supported</c>) vale per chi lo
/// chiama fuori dalla pipeline, e lo prova il suo test unitario.
/// </para>
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5467")]
public sealed class AskSessionAgentPhotoRefusalIntegrationTests
    : IClassFixture<AskSessionAgentPhotoRefusalHostFixture>, IDisposable
{
    private readonly AskSessionAgentPhotoRefusalHostFixture _host;
    private readonly HttpClient _client;

    public AskSessionAgentPhotoRefusalIntegrationTests(AskSessionAgentPhotoRefusalHostFixture host)
    {
        _host = host;
        _client = host.Factory.CreateClient();
    }

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task AQuestionWithAPhoto_FromTheForm_Is422_AndNothingIsSavedOrAsked()
    {
        var table = await SeedTableAsync();
        var question = AQuestion();

        var response = await _client.SendAsync(FormRequest(table, question, withPhoto: true));

        await ShouldBeRefusedOnThePhotosAsync(response);
        (await CountMessagesAsync(table.SessionId)).Should().Be(0, "la domanda rifiutata non entra nella chat del tavolo");
        AskedTheModel(question).Should().BeFalse();
    }

    [Fact]
    public async Task AQuestionWithAPhoto_InTheJsonBody_Is422_AndNothingIsSavedOrAsked()
    {
        var table = await SeedTableAsync();
        var question = AQuestion();

        var response = await _client.SendAsync(JsonRequest(table, question, withPhoto: true));

        await ShouldBeRefusedOnThePhotosAsync(response);
        (await CountMessagesAsync(table.SessionId)).Should().Be(0, "la domanda rifiutata non entra nella chat del tavolo");
        AskedTheModel(question).Should().BeFalse();
    }

    [Fact]
    public async Task TheSameQuestionWithoutAPhoto_InTheJsonBody_IsAnswered()
    {
        var table = await SeedTableAsync();
        var question = AQuestion();

        var response = await _client.SendAsync(JsonRequest(table, question, withPhoto: false));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await CountMessagesAsync(table.SessionId)).Should().Be(2, "la domanda e la risposta");
        AskedTheModel(question).Should().BeTrue("è il doppio su cui il caso con la foto conta le chiamate");
    }

    [Fact]
    public async Task TheSameQuestionWithoutAPhoto_FromTheForm_IsAnswered()
    {
        var table = await SeedTableAsync();
        var question = AQuestion();

        var response = await _client.SendAsync(FormRequest(table, question, withPhoto: false));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await CountMessagesAsync(table.SessionId)).Should().Be(2, "la domanda e la risposta");
        AskedTheModel(question).Should().BeTrue("è il doppio su cui il caso con la foto conta le chiamate");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────

    private sealed record Table(Guid SessionId, Guid OwnerSeat, string OwnerToken);

    private static string AQuestion() => $"Quante carte si pescano? {Guid.NewGuid():N}";

    private static string Route(Table table) => $"/api/v1/game-sessions/{table.SessionId}/chat/ask-agent";

    /// <summary>Il rifiuto del validatore, e solo per la foto: un 422 per un altro campo non prova niente.</summary>
    private static async Task ShouldBeRefusedOnThePhotosAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, body);
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("error").GetString().Should().Be("validation_error", body);
        json.RootElement.GetProperty("errors").EnumerateObject().Select(p => p.Name)
            .Should().ContainSingle(body).Which.Should().Be("Images", body);
    }

    private bool AskedTheModel(string question) =>
        _host.Llm.Invocations.Any(i => i.Arguments.OfType<string>().Any(a => a.Contains(question, StringComparison.Ordinal)));

    private static HttpRequestMessage JsonRequest(Table table, string question, bool withPhoto)
    {
        var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, Route(table), table.OwnerToken);
        request.Content = JsonContent.Create(new
        {
            sessionId = table.SessionId,
            senderId = table.OwnerSeat,
            question,
            turnNumber = 1,
            images = withPhoto
                ? new[] { new { data = Convert.ToBase64String([1, 2, 3]), mediaType = "image/jpeg", fileName = "plancia.jpg" } }
                : null,
        });
        return request;
    }

    private static HttpRequestMessage FormRequest(Table table, string question, bool withPhoto)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(table.OwnerSeat.ToString()), "senderId" },
            { new StringContent(question), "question" },
            { new StringContent("1"), "turnNumber" },
        };
        if (withPhoto)
        {
            var photo = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3]);
            photo.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(photo, "images", "plancia.jpg");
        }

        var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, Route(table), table.OwnerToken);
        request.Content = form;
        return request;
    }

    private async Task<Table> SeedTableAsync()
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var (ownerId, ownerToken) = await TestSessionHelper.CreateUserSessionAsync(db);
        var gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Ask Agent Photo Game");

        var sessionId = Guid.NewGuid();
        var ownerSeat = Guid.NewGuid();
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
                new() { Id = ownerSeat, SessionId = sessionId, UserId = ownerId, DisplayName = "Proprietario", IsOwner = true, JoinOrder = 1, CreatedAt = DateTime.UtcNow },
            },
        });
        await db.SaveChangesAsync();

        return new Table(sessionId, ownerSeat, ownerToken);
    }

    private async Task<int> CountMessagesAsync(Guid sessionId)
    {
        await using var scope = _host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.SessionChatMessages.CountAsync(m => m.SessionId == sessionId);
    }
}
