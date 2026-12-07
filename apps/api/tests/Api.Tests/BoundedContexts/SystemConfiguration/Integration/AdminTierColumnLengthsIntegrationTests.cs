using System.Net;
using System.Text.Json;
using Api.BoundedContexts.SystemConfiguration.Application.DTOs;
using Api.BoundedContexts.SystemConfiguration.Domain.Entities;
using Api.BoundedContexts.SystemConfiguration.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.SystemConfiguration.Integration;

/// <summary>#4050: host per classe, database per test.</summary>
public sealed class AdminTierColumnLengthsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "tier_col_lengths");

/// <summary>
/// Issue #5252 — <c>POST/PUT /api/v1/admin/tiers</c> con un <c>Name</c> o un <c>LlmModelTier</c> più
/// lungo della sua colonna (<c>varchar(50)</c>, <c>varchar(20)</c>). Prima i validatori ammettevano
/// 100: il valore passava, Postgres lo rifiutava (<c>22001</c>) dentro <c>SaveChangesAsync</c>, e
/// <c>ApiExceptionHandlerMiddleware</c>, che non ha un caso per un <c>DbUpdateException</c>
/// generico, rispondeva 500 «An unexpected error occurred», senza nominare il campo.
///
/// <para>Il rifiuto atteso è 422 <c>validation_error</c> con il campo in <c>errors</c>: è come questa
/// API risponde a ogni errore di FluentValidation (la issue scriveva 400 per abitudine).</para>
///
/// <para>Ogni rifiuto ha il suo caso al limite, che arriva davvero in database: è la prova che il
/// limite del validatore è quello della colonna, non uno più stretto.</para>
/// </summary>
[Collection("Integration-GroupD")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SystemConfiguration")]
[Trait("Issue", "5252")]
public sealed class AdminTierColumnLengthsIntegrationTests
    : IClassFixture<AdminTierColumnLengthsHostFixture>, IAsyncLifetime
{
    private readonly AdminTierColumnLengthsHostFixture _hostFixture;
    private HttpClient _admin = null!;
    private string _adminToken = null!;

    public AdminTierColumnLengthsIntegrationTests(AdminTierColumnLengthsHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        // #4050: DEVE precedere ogni uso della factory.
        await _hostFixture.BeginTestAsync();

        using (var scope = _hostFixture.CreateScopeOnCurrentDatabase())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            (_, _adminToken) = await TestSessionHelper.CreateAdminSessionAsync(db, cancellationToken: TestContext.Current.CancellationToken);

            db.TierDefinitions.RemoveRange(await db.TierDefinitions.AsTracking().ToListAsync(TestContext.Current.CancellationToken));
            db.TierDefinitions.Add(TierDefinition.Create("premium", "Premium", TierLimits.PremiumTier, "premium"));
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        _admin = _hostFixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    public ValueTask DisposeAsync()
    {
        _admin.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact(DisplayName = "#5252: la creazione con un nome di 51 caratteri risponde 422 e nomina il campo; con 50 crea il piano")]
    public async Task Create_WithANameLongerThanTheColumn_Is422_AndAtTheColumnLengthIsCreated()
    {
        var (tooLong, tooLongBody) = await SendAsync(HttpMethod.Post, "/api/v1/admin/tiers", CreateBody(new string('n', 51), "free"));

        tooLong.Should().Be(HttpStatusCode.UnprocessableEntity, because: "un nome oltre la colonna è un errore del chiamante, non un 500. " + tooLongBody);
        FieldErrors(tooLongBody, "Name").Should().ContainSingle().Which.Should().Contain("50");
        (await StoredNamesAsync()).Should().Equal(["premium"], because: "nessun piano è stato salvato");

        var atLimit = new string('n', 50);
        var (created, createdBody) = await SendAsync(HttpMethod.Post, "/api/v1/admin/tiers", CreateBody(atLimit, "free"));

        created.Should().Be(HttpStatusCode.Created, because: "50 caratteri stanno nella colonna. " + createdBody);
        (await StoredNamesAsync()).Should().Contain(atLimit);
    }

    [Fact(DisplayName = "#5252: un LlmModelTier di 21 caratteri risponde 422, in creazione e in modifica; con 20 si salva")]
    public async Task LlmModelTier_LongerThanTheColumn_Is422_AndAtTheColumnLengthIsSaved()
    {
        var (createStatus, createBody) = await SendAsync(HttpMethod.Post, "/api/v1/admin/tiers", CreateBody("silver", new string('m', 21)));
        createStatus.Should().Be(HttpStatusCode.UnprocessableEntity, createBody);
        FieldErrors(createBody, "LlmModelTier").Should().ContainSingle().Which.Should().Contain("20");

        var (updateStatus, updateBody) = await SendAsync(HttpMethod.Put, "/api/v1/admin/tiers/premium", new { llmModelTier = new string('m', 21) });
        updateStatus.Should().Be(HttpStatusCode.UnprocessableEntity, because: "anche in modifica, non 500. " + updateBody);
        FieldErrors(updateBody, "LlmModelTier").Should().ContainSingle().Which.Should().Contain("20");
        (await StoredLlmModelTierAsync("premium")).Should().Be("premium", because: "il piano non è cambiato");

        var atLimit = new string('m', 20);
        var (savedStatus, savedBody) = await SendAsync(HttpMethod.Put, "/api/v1/admin/tiers/premium", new { llmModelTier = atLimit });
        savedStatus.Should().Be(HttpStatusCode.OK, because: "20 caratteri stanno nella colonna. " + savedBody);
        (await StoredLlmModelTierAsync("premium")).Should().Be(atLimit);
    }

    // ── helper ────────────────────────────────────────────────────────────────

    /// <summary>I messaggi di <c>errors.&lt;campo&gt;</c> di una risposta <c>validation_error</c>.</summary>
    private static IReadOnlyList<string> FieldErrors(string body, string field)
    {
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("error").GetString().Should().Be("validation_error", body);
        return doc.RootElement.GetProperty("errors").GetProperty(field)
            .EnumerateArray().Select(e => e.GetString()!).ToList();
    }

    private static object CreateBody(string name, string llmModelTier) => new
    {
        name,
        displayName = "Silver",
        limits = TierLimitsDto.FromValueObject(TierLimits.FreeTier),
        llmModelTier,
        isDefault = false
    };

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string path, object body)
    {
        var ct = TestContext.Current.CancellationToken;
        using var request = TestSessionHelper.CreateAuthenticatedRequest(method, path, _adminToken, body);
        using var response = await _admin.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private async Task<IReadOnlyList<string>> StoredNamesAsync()
    {
        using var scope = _hostFixture.CreateScopeOnCurrentDatabase();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.TierDefinitions.AsNoTracking().Select(t => t.Name).ToListAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string> StoredLlmModelTierAsync(string name)
    {
        using var scope = _hostFixture.CreateScopeOnCurrentDatabase();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.TierDefinitions.AsNoTracking()
            .Where(t => t.Name == name)
            .Select(t => t.LlmModelTier)
            .SingleAsync(TestContext.Current.CancellationToken);
    }
}
