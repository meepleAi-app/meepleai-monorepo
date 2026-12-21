using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Api.BoundedContexts.KnowledgeBase.Domain;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Services;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.Integration.KnowledgeBase;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Endpoints;

/// <summary>
/// La fixture di <see cref="PlaygroundChatSystemMessageEndpointTests"/>: host per classe, database per test, e un LLM
/// che registra il prompt che riceve.
/// </summary>
public sealed class PlaygroundChatSystemMessageHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "playground_sysmsg")
{
    internal RecordingLlmService Llm { get; } = new();

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILlmService>();
            services.AddSingleton<ILlmService>(Llm);
        }));
}

/// <summary>
/// #5423 — the playground chat's system message, through the real endpoint.
/// </summary>
/// <remarks>
/// The playground sent <c>systemMessage</c> and the request had no field for it: the API dropped it without an error,
/// and the agent's own prompt reached the model. The body here is the file the frontend's test compares its body with
/// (<c>tests/fixtures/contracts/playground-chat.json</c>). An unknown field is now refused, so a field the two sides
/// disagree on cannot be dropped again unseen.
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5423")]
[Trait("Issue", "5460")]
public sealed class PlaygroundChatSystemMessageEndpointTests
    : IClassFixture<PlaygroundChatSystemMessageHostFixture>, IAsyncLifetime
{
    private const string AgentPrompt = "You are a chess expert. Only discuss chess.";

    private readonly PlaygroundChatSystemMessageHostFixture _hostFixture;
    private HttpClient _client = null!;
    private string _adminToken = null!;
    private Guid _agentId;

    public PlaygroundChatSystemMessageEndpointTests(PlaygroundChatSystemMessageHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ChatUrl => $"/api/v1/admin/agent-definitions/{_agentId}/playground/chat";

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di Factory (#4050).
        await _hostFixture.BeginTestAsync();
        _hostFixture.Llm.Reset(); // the double lives as long as the class: one test's prompt is not the next one's

        using var scope = _hostFixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_, _adminToken) = await TestSessionHelper.CreateAdminSessionAsync(db);

        var agent = AgentDefinition.Create(
            name: $"Referee {Guid.NewGuid():N}",
            description: "Playground system message test agent",
            config: AgentDefinitionConfig.Create("gpt-4", 1000, 0.7f),
            prompts: [AgentPromptTemplate.Create("system", AgentPrompt)]);
        agent.Activate();
        db.AgentDefinitions.Add(agent);
        await db.SaveChangesAsync(Ct);
        _agentId = agent.Id;

        _client = _hostFixture.Factory.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheFrontendsBody_ReachesTheModel_WithItsSystemMessageInPlaceOfTheAgentsPrompt()
    {
        var body = Contract("playground-chat.json");

        using var response = await SendAsync(body);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        await response.Content.ReadAsStringAsync(Ct); // the stream ends after the model's answer

        _hostFixture.Llm.LastSystemPrompt.Should().Be(body["systemMessage"]!.GetValue<string>());
        _hostFixture.Llm.LastUserPrompt.Should().Be(body["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task WithoutASystemMessage_TheAgentsPromptReachesTheModel()
    {
        var body = Contract("playground-chat.json");
        body.Remove("systemMessage");

        using var response = await SendAsync(body);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await response.Content.ReadAsStringAsync(Ct);

        _hostFixture.Llm.LastSystemPrompt.Should().Be(AgentPrompt);
    }

    [Fact]
    public async Task AnUnknownField_Returns400_AndNothingReachesTheModel()
    {
        var body = Contract("playground-chat.json");
        body["query"] = "the field an old client sent in place of message";

        using var response = await SendAsync(body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _hostFixture.Llm.LastSystemPrompt.Should().BeNull();
    }

    // #5460: the request had a provider field the handler never read. It is gone, and the panel no longer sends it; a
    // client that still does is refused like any unknown field, instead of being answered by the agent's usual provider.
    [Fact]
    public async Task AProviderOverride_Returns400_AndNothingReachesTheModel()
    {
        var body = Contract("playground-chat.json");
        body["providerOverride"] = "Ollama";

        using var response = await SendAsync(body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _hostFixture.Llm.LastSystemPrompt.Should().BeNull();
    }

    [Fact]
    public async Task ASystemMessageOverTheLimit_Returns422_BeforeTheStreamStarts()
    {
        var body = Contract("playground-chat.json");
        body["systemMessage"] = new string('x', PlaygroundLimits.AgentPromptMaxLength + 1);

        using var response = await SendAsync(body);

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/event-stream");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("SystemMessage");
        _hostFixture.Llm.LastSystemPrompt.Should().BeNull();
    }

    private async Task<HttpResponseMessage> SendAsync(JsonNode body)
    {
        using var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Post, ChatUrl, _adminToken);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return await _client.SendAsync(request, Ct);
    }

    /// <summary>The body the frontend's chat sends, as its test pins it.</summary>
    private static JsonObject Contract(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        var relative = Path.Combine("tests", "fixtures", "contracts", name);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, relative)))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the contract files live at the root of the monorepo, next to the test binary's ancestors");
        return JsonNode.Parse(File.ReadAllText(Path.Combine(dir!.FullName, relative)))!.AsObject();
    }
}
