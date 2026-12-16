using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Api.BoundedContexts.KnowledgeBase.Application.Commands.PlaygroundTestScenario;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Endpoints;

/// <summary>
/// La fixture di <see cref="PlaygroundScenarioContractEndpointTests"/>: host per classe, database per test.
/// </summary>
public sealed class PlaygroundScenarioHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "playground_scen");

/// <summary>
/// #5387 — the scenarios tab and the playground chat, through the real endpoints.
/// </summary>
/// <remarks>
/// The tab was broken in every direction and no test sent a body: the editor sent fields the API did not have, the list
/// came in an envelope the client read as an array, an update's 204 was taken for a failure, a taken name and a null
/// message were a 500. The bodies here are the files the frontend test compares the editor with
/// (<c>tests/fixtures/contracts/playground-scenario-*.json</c>), so the two sides cannot part again unseen.
/// <para>
/// The chat's validator never ran (a streaming request skips the request behaviors): an empty message is now a 422 with
/// the errors, before the stream starts, and a valid one still opens the stream.
/// </para>
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5387")]
public sealed class PlaygroundScenarioContractEndpointTests
    : IClassFixture<PlaygroundScenarioHostFixture>, IAsyncLifetime
{
    private const string ScenariosUrl = "/api/v1/admin/playground/scenarios";

    private readonly PlaygroundScenarioHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _adminToken = null!;

    public PlaygroundScenarioContractEndpointTests(PlaygroundScenarioHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory (#4050).
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_, _adminToken) = await TestSessionHelper.CreateAdminSessionAsync(db);

        _client = _factory.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TheEditorsCreateBody_Returns201_AndTheListReturnsItInsideTheEnvelope()
    {
        using var created = await SendAsync(HttpMethod.Post, ScenariosUrl, Contract("playground-scenario-create.json"));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));

        using var list = await SendAsync(HttpMethod.Get, ScenariosUrl);
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await list.Content.ReadAsStringAsync(Ct))!;

        var scenario = body["scenarios"]!.AsArray().Should().ContainSingle().Subject!;
        scenario["name"]!.GetValue<string>().Should().Be("Catan setup");
        scenario["category"]!.GetValue<string>().Should().Be("Custom");
        scenario["messages"]!.AsArray().Select(m => m!["role"]!.GetValue<string>()).Should().Equal("system", "user");
    }

    [Fact]
    public async Task TheEditorsUpdateBody_Returns204_AndTheScenarioReadsBackAsSent()
    {
        var id = await CreateAsync(Contract("playground-scenario-create.json"));

        using var updated = await SendAsync(HttpMethod.Put, $"{ScenariosUrl}/{id}", Contract("playground-scenario-update.json"));
        updated.StatusCode.Should().Be(HttpStatusCode.NoContent, await updated.Content.ReadAsStringAsync(Ct));

        using var read = await SendAsync(HttpMethod.Get, $"{ScenariosUrl}/{id}");
        var scenario = JsonNode.Parse(await read.Content.ReadAsStringAsync(Ct))!;
        scenario["name"]!.GetValue<string>().Should().Be("Catan setup, shorter");
        scenario["category"]!.GetValue<string>().Should().Be("RulesQuery");
        scenario["expectedOutcome"].Should().BeNull();
        scenario["messages"]!.AsArray().Select(m => m!["role"]!.GetValue<string>())
            .Should().Equal("system", "user", "assistant", "user");
        scenario["messages"]![2]!["delayMs"]!.GetValue<int>().Should().Be(500);
    }

    [Fact]
    public async Task ATakenName_Returns409WithItsCode_OnCreateAndOnUpdate()
    {
        await CreateAsync(Contract("playground-scenario-create.json"));
        var other = Contract("playground-scenario-create.json");
        other["name"] = "Another scenario";
        var otherId = await CreateAsync(other);

        using var duplicate = await SendAsync(HttpMethod.Post, ScenariosUrl, Contract("playground-scenario-create.json"));
        var renamed = Contract("playground-scenario-update.json");
        renamed["name"] = " Catan setup ";
        using var renaming = await SendAsync(HttpMethod.Put, $"{ScenariosUrl}/{otherId}", renamed);

        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await duplicate.Content.ReadAsStringAsync(Ct)).Should().Contain(CreatePlaygroundTestScenarioCommandHandler.NameTakenCode);
        renaming.StatusCode.Should().Be(HttpStatusCode.Conflict, "the trimmed name is the one stored");
        (await renaming.Content.ReadAsStringAsync(Ct)).Should().Contain(CreatePlaygroundTestScenarioCommandHandler.NameTakenCode);
    }

    [Fact]
    public async Task AnUpdateKeepingItsOwnName_IsNotAConflict()
    {
        var id = await CreateAsync(Contract("playground-scenario-create.json"));
        var sameName = Contract("playground-scenario-update.json");
        sameName["name"] = "Catan setup";

        using var updated = await SendAsync(HttpMethod.Put, $"{ScenariosUrl}/{id}", sameName);

        updated.StatusCode.Should().Be(HttpStatusCode.NoContent, await updated.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task WhatTheValidatorsRefuse_Is422_Not500_OnCreateAndOnUpdate()
    {
        var id = await CreateAsync(Contract("playground-scenario-create.json"));

        foreach (var (method, url, file) in new[]
        {
            (HttpMethod.Post, ScenariosUrl, "playground-scenario-create.json"),
            (HttpMethod.Put, $"{ScenariosUrl}/{id}", "playground-scenario-update.json"),
        })
        {
            foreach (var (what, body) in RefusedBodies(file))
            {
                using var response = await SendAsync(method, url, body);
                response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, $"{method} with {what}");
            }
        }
    }

    [Fact]
    public async Task AFieldTheApiDoesNotKnow_Returns400_InsteadOfBeingDropped_OnCreateAndOnUpdate()
    {
        // The editor's old body: userMessage was silently dropped, and the scenario saved without it.
        var id = await CreateAsync(Contract("playground-scenario-create.json"));
        var oldCreate = Contract("playground-scenario-create.json");
        oldCreate["userMessage"] = "How do I set up the board in Catan?";
        var oldUpdate = Contract("playground-scenario-update.json");
        oldUpdate["systemMessage"] = "Answer in one sentence.";
        var unknownInAMessage = Contract("playground-scenario-update.json");
        unknownInAMessage["messages"]![0]!["text"] = "Answer in one sentence.";

        using var created = await SendAsync(HttpMethod.Post, ScenariosUrl, oldCreate);
        using var updated = await SendAsync(HttpMethod.Put, $"{ScenariosUrl}/{id}", oldUpdate);
        using var updatedMessage = await SendAsync(HttpMethod.Put, $"{ScenariosUrl}/{id}", unknownInAMessage);

        created.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        updated.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        updatedMessage.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    /// <summary>Bodies the validators refuse; each one, mapped before MediatR or saved, was a 400, a 500 or a silent default.</summary>
    private static IEnumerable<(string What, JsonObject Body)> RefusedBodies(string file)
    {
        var missingList = Contract(file);
        missingList.Remove("messages");
        yield return ("a missing list", missingList);

        var nullMessage = Contract(file);
        nullMessage["messages"]!.AsArray().Add(null);
        yield return ("a null message", nullMessage);

        var missingCategory = Contract(file);
        missingCategory.Remove("category");
        yield return ("a missing category, which bound to Greeting", missingCategory);

        var nullTag = Contract(file);
        nullTag["tags"] = new JsonArray("rules", null);
        yield return ("a null tag", nullTag);

        var noUserMessage = Contract(file);
        noUserMessage["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = "Answer briefly." });
        yield return ("no user message", noUserMessage);
    }

    [Fact]
    public async Task TheChat_RefusesAnEmptyMessage_With422Json_BeforeTheStreamStarts()
    {
        using var response = await SendAsync(
            HttpMethod.Post, $"/api/v1/admin/agent-definitions/{Guid.NewGuid()}/playground/chat", new JsonObject { ["message"] = "" });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        response.Content.Headers.ContentType?.MediaType.Should().NotBe("text/event-stream");
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("Message");
    }

    [Fact]
    public async Task TheChat_WithAValidMessage_StillOpensTheStream()
    {
        using var response = await SendAsync(
            HttpMethod.Post, $"/api/v1/admin/agent-definitions/{Guid.NewGuid()}/playground/chat", new JsonObject { ["message"] = "Hi" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/event-stream");
        var firstData = (await response.Content.ReadAsStringAsync(Ct))
            .Split('\n')
            .First(line => line.StartsWith("data: ", StringComparison.Ordinal));
        JsonNode.Parse(firstData["data: ".Length..])!["type"]!.GetValue<int>()
            .Should().Be(0, "the first event is the StateUpdate the handler yields before looking up the agent");
    }

    private async Task<Guid> CreateAsync(JsonObject body)
    {
        using var response = await SendAsync(HttpMethod.Post, ScenariosUrl, body);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["id"]!.GetValue<Guid>();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, JsonNode? body = null)
    {
        using var request = TestSessionHelper.CreateAuthenticatedRequest(method, url, _adminToken);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        return await _client.SendAsync(request, Ct);
    }

    /// <summary>The body the frontend's editor sends, as its test pins it.</summary>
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
