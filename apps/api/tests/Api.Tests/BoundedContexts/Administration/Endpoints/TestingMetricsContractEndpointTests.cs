using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.Administration.Endpoints;

/// <summary>
/// La fixture di <see cref="TestingMetricsContractEndpointTests"/>: host per classe, database per test.
/// </summary>
/// <remarks>
/// Le due cartelle dei report puntano a un percorso che non esiste: i parser restituiscono <c>null</c> e la risposta è
/// quella senza report, la stessa su ogni macchina. Senza, il percorso predefinito è relativo alla cartella di lavoro e
/// un report lasciato da un run locale cambierebbe i numeri.
/// </remarks>
public sealed class TestingMetricsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "testing_metrics")
{
    private static readonly string MissingReportDirectory =
        Path.Combine(Path.GetTempPath(), $"meepleai-no-reports-{Guid.NewGuid():N}");

    protected override Dictionary<string, string?> ExtraConfiguration => new()
    {
        ["Lighthouse:ReportDirectory"] = MissingReportDirectory,
        ["Playwright:ReportDirectory"] = MissingReportDirectory,
    };
}

/// <summary>
/// #3954 — the admin testing dashboard, through the real endpoints and the files its client schemas parse.
/// </summary>
/// <remarks>
/// The three routes were registered under <c>/testing</c> while <c>adminMonitorClient</c> called
/// <c>/admin/testing</c>, so the dashboard got a 404 from all three and nothing checked what a 200 would have carried.
/// Each response here must equal <c>tests/fixtures/contracts/admin-testing-*.json</c>, apart from <c>lastRun</c>, which
/// is the time of the request. The frontend test parses the same files with the Zod schemas the client uses, so a field
/// renamed on either side turns one of the two red.
/// </remarks>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Administration")]
[Trait("Issue", "3954")]
public sealed class TestingMetricsContractEndpointTests
    : IClassFixture<TestingMetricsHostFixture>, IAsyncLifetime
{
    private readonly TestingMetricsHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _adminToken = null!;
    private string _userToken = null!;

    public TestingMetricsContractEndpointTests(TestingMetricsHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Metrics => new() { "accessibility", "performance", "e2e" };

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory (#4050).
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_, _adminToken) = await TestSessionHelper.CreateAdminSessionAsync(db);
        (_, _userToken) = await TestSessionHelper.CreateUserSessionAsync(db);

        _client = _factory.CreateClient();
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    [Theory]
    [MemberData(nameof(Metrics))]
    public async Task AsAdmin_TheResponseIsTheContractFile_ApartFromTheTimeOfTheRun(string metric)
    {
        using var response = await GetAsync($"/api/v1/admin/testing/{metric}", _adminToken);

        var text = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var body = JsonNode.Parse(text)!.AsObject();

        // lastRun is an ISO 8601 UTC instant (DateTime.ToString("O")): the client shows it as a date.
        var lastRun = body["lastRun"]!.GetValue<string>();
        DateTime.TryParseExact(lastRun, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            .Should().BeTrue($"lastRun was '{lastRun}'");
        parsed.Kind.Should().Be(DateTimeKind.Utc);

        var contract = Contract($"admin-testing-{metric}.json");
        body["lastRun"] = contract["lastRun"]!.GetValue<string>();

        JsonNode.DeepEquals(body, contract).Should().BeTrue(
            $"the response must be tests/fixtures/contracts/admin-testing-{metric}.json.\nresponse: {body.ToJsonString()}\ncontract: {contract.ToJsonString()}");
    }

    [Theory]
    [MemberData(nameof(Metrics))]
    public async Task AsAUser_TheRouteIsForbidden_AndAnonymouslyUnauthorized(string metric)
    {
        using var asUser = await GetAsync($"/api/v1/admin/testing/{metric}", _userToken);
        using var anonymous = await _client.GetAsync($"/api/v1/admin/testing/{metric}", Ct);

        asUser.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(Metrics))]
    public async Task TheOldPathUnderTesting_IsNoLongerMounted(string metric)
    {
        using var response = await GetAsync($"/api/v1/testing/{metric}", _adminToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<HttpResponseMessage> GetAsync(string url, string token)
    {
        using var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, url, token);
        return await _client.SendAsync(request, Ct);
    }

    /// <summary>The response the admin client's schemas parse, as the frontend test pins it.</summary>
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
