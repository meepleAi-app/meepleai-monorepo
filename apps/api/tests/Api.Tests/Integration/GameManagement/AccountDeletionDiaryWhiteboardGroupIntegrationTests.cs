using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="AccountDeletionDiaryWhiteboardGroupIntegrationTests"/>: host per classe, database per test.
/// </summary>
public sealed class AccountDeletionDiaryWhiteboardGroupHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "acct_del_diary_wb");

/// <summary>
/// #5515, gruppo C2: le voci del diario della partita live, la lavagna e la memoria del gruppo restano agli altri quando
/// chi le ha scritte cancella l'account, da tutte e due le strade (<c>DELETE /users/me</c> e
/// <c>DELETE /admin/users/{id}</c>). L'autore diventa <c>NULL</c>; chi resta le rilegge dalle rotte che le mostrano, e
/// continua a scriverci.
/// </summary>
/// <remarks>
/// Il mondo: una partita live creata da chi resta (V), con chi se ne va (U) seduto al tavolo come giocatore collegato.
/// U scrive una voce del diario, apre la lavagna della partita e ci disegna; poi crea un gruppo con V fra i membri. Il
/// diario e la lavagna non hanno azioni riservate all'autore; il gruppo si apre al creatore o ai membri, e senza creatore
/// resta ai membri soli: un estraneo continua a non vederlo.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public sealed class AccountDeletionDiaryWhiteboardGroupIntegrationTests
    : IClassFixture<AccountDeletionDiaryWhiteboardGroupHostFixture>, IAsyncLifetime
{
    private const string AgentMemoryFlag = "Features:AgentMemory.Enabled";

    private readonly AccountDeletionDiaryWhiteboardGroupHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public AccountDeletionDiaryWhiteboardGroupIntegrationTests(AccountDeletionDiaryWhiteboardGroupHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory (#4050).
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;

        // I gruppi della memoria vogliono il loro flag, e il database è nuovo a ogni test.
        await WithDbAsync(async db =>
        {
            db.SystemConfigurations.Add(new SystemConfigurationEntity
            {
                Id = Guid.NewGuid(),
                Key = AgentMemoryFlag,
                Value = "true",
                ValueType = "Boolean",
                Description = "Seed di prova (#5515): i gruppi AgentMemory",
                Category = "FeatureFlags",
                IsActive = true,
                RequiresRestart = false,
                Environment = "All",
                Version = 1,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
            return 0;
        });
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public enum DeletionPath
    {
        Self,
        FromTheAdminPanel,
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task DeletingTheAuthor_LeavesTheDiaryTheWhiteboardAndTheGroupToTheOthers_WithoutAnAuthor(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        await DeleteTheDepartingAccountAsync(w, path);

        (await WithDbAsync(db => db.Set<LiveSessionDiaryEntryEntity>().Where(d => d.Id == w.DiaryEntryId)
            .Select(d => d.AuthorId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the entry stays in the diary of the game");
        (await WithDbAsync(db => db.WhiteboardStates.Where(b => b.SessionId == w.LiveSessionId)
            .Select(b => b.LastModifiedBy).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the whiteboard stays with the game");
        (await WithDbAsync(db => db.GroupMemories.Where(g => g.Id == w.GroupId)
            .Select(g => g.CreatorId).ToListAsync(Ct)))
            .Should().Equal(new Guid?[] { null }, "the group stays with its members");
    }

    [Theory]
    [InlineData(DeletionPath.Self)]
    [InlineData(DeletionPath.FromTheAdminPanel)]
    public async Task WhatTheDeletedAuthorLeft_IsReadAgainByTheOthers_FromTheRoutesThatShowIt(DeletionPath path)
    {
        var w = await SeedWorldAsync();

        await DeleteTheDepartingAccountAsync(w, path);

        var diary = await ReadJsonAsync(w.StayingToken, $"/api/v1/live-sessions/{w.LiveSessionId}/diary");
        var entry = diary.EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == w.DiaryEntryId);
        entry.GetProperty("authorId").ValueKind.Should().Be(JsonValueKind.Null);
        entry.GetProperty("text").GetString().Should().Be("Ugo ha aperto con la strada lunga");

        var whiteboard = await ReadJsonAsync(w.StayingToken, $"/api/v1/live-sessions/{w.LiveSessionId}/whiteboard");
        whiteboard.GetProperty("lastModifiedBy").ValueKind.Should().Be(JsonValueKind.Null);
        whiteboard.GetProperty("strokes").EnumerateArray().Select(s => s.GetProperty("id").GetString())
            .Should().Equal("tratto-di-ugo");

        var group = await ReadJsonAsync(w.StayingToken, $"/api/v1/agent-memory/groups/{w.GroupId}");
        group.GetProperty("name").GetString().Should().Be("Giovedì da Vera");
    }

    [Fact]
    public async Task WhatTheDeletedAuthorLeft_IsWrittenAgainByTheOthers()
    {
        var w = await SeedWorldAsync();
        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);

        // Il diario: la sessione si salva di nuovo con la voce senza autore; un autore riscritto come Guid.Empty
        // fallirebbe sulla chiave con 23503.
        var added = await SendAsync(w.StayingToken, HttpMethod.Post, $"/api/v1/live-sessions/{w.LiveSessionId}/diary",
            new { text = "Vera chiude il secondo giro" });
        added.StatusCode.Should().Be(HttpStatusCode.Created, await added.Content.ReadAsStringAsync(Ct));
        var authors = await WithDbAsync(db => db.Set<LiveSessionDiaryEntryEntity>()
            .Where(d => d.LiveGameSessionId == w.LiveSessionId)
            .OrderBy(d => d.CreatedAt)
            .Select(d => d.AuthorId)
            .ToListAsync(Ct));
        authors.Should().Equal(null, w.StayingId);

        // La lavagna: il tratto di chi resta la firma di nuovo.
        var stroke = await SendAsync(w.StayingToken, HttpMethod.Post,
            $"/api/v1/live-sessions/{w.LiveSessionId}/whiteboard/strokes",
            new { strokeId = "tratto-di-vera", dataJson = "{\"points\":[[3,4]]}" });
        stroke.StatusCode.Should().Be(HttpStatusCode.OK, await stroke.Content.ReadAsStringAsync(Ct));
        (await WithDbAsync(db => db.WhiteboardStates.Where(b => b.SessionId == w.LiveSessionId)
            .Select(b => b.LastModifiedBy).SingleAsync(Ct)))
            .Should().Be(w.StayingId);

        // Il gruppo: un membro ne cambia le preferenze, e il gruppo resta senza creatore.
        var preferences = await SendAsync(w.StayingToken, HttpMethod.Put,
            $"/api/v1/agent-memory/groups/{w.GroupId}/preferences",
            new { maxDuration = (string?)null, preferredComplexity = (string?)null, customNotes = "Niente giochi da sei ore" });
        preferences.StatusCode.Should().Be(HttpStatusCode.NoContent, await preferences.Content.ReadAsStringAsync(Ct));
        var stored = await WithDbAsync(db => db.GroupMemories.Where(g => g.Id == w.GroupId)
            .Select(g => new { g.CreatorId, g.PreferencesJson }).SingleAsync(Ct));
        stored.CreatorId.Should().BeNull();
        stored.PreferencesJson.Should().Contain("Niente giochi da sei ore");
    }

    [Fact]
    public async Task AGroupWithoutItsCreator_StaysClosedToAStranger()
    {
        var w = await SeedWorldAsync();
        await DeleteTheDepartingAccountAsync(w, DeletionPath.Self);
        var (_, strangerToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));

        var read = await SendAsync(strangerToken, HttpMethod.Get, $"/api/v1/agent-memory/groups/{w.GroupId}");
        read.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "a group without a creator belongs to its members: a missing creator does not open it to anyone");

        var change = await SendAsync(strangerToken, HttpMethod.Put, $"/api/v1/agent-memory/groups/{w.GroupId}/preferences",
            new { maxDuration = (string?)null, preferredComplexity = (string?)null, customNotes = "Intruso" });
        change.StatusCode.Should().Be(HttpStatusCode.Forbidden, await change.Content.ReadAsStringAsync(Ct));
    }

    // ---- seeding ----

    private sealed record World(
        Guid DepartingId,
        string DepartingToken,
        Guid StayingId,
        string StayingToken,
        string AdminToken,
        Guid LiveSessionId,
        Guid DiaryEntryId,
        Guid GroupId);

    /// <summary>L'utente che se ne andrà (U), quello che resta (V) e un admin.</summary>
    private async Task<World> SeedWorldAsync()
    {
        var (departingId, departingToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (stayingId, stayingToken) = await WithDbAsync(db => TestSessionHelper.CreateUserSessionAsync(db));
        var (_, adminToken) = await WithDbAsync(db => TestSessionHelper.CreateAdminSessionAsync(db));

        // La partita live di V, con U al tavolo come giocatore collegato.
        Guid liveSessionId = Guid.Empty;
        await WithScopeAsync(async services =>
        {
            var mediator = services.GetRequiredService<IMediator>();
            liveSessionId = await mediator.Send(new CreateLiveSessionCommand(UserId: stayingId, GameName: "Ticket to Ride"), Ct);
            await mediator.Send(new AddPlayerToLiveSessionCommand(liveSessionId, "Vera", PlayerColor.Red, UserId: stayingId), Ct);
            await mediator.Send(new AddPlayerToLiveSessionCommand(liveSessionId, "Ugo", PlayerColor.Blue, UserId: departingId), Ct);
        });

        // U scrive nel diario, apre la lavagna e ci disegna.
        var entry = await SendAsync(departingToken, HttpMethod.Post, $"/api/v1/live-sessions/{liveSessionId}/diary",
            new { text = "Ugo ha aperto con la strada lunga" });
        entry.StatusCode.Should().Be(HttpStatusCode.Created, await entry.Content.ReadAsStringAsync(Ct));
        var diaryEntryId = await entry.Content.ReadFromJsonAsync<Guid>(Ct);

        var opened = await SendAsync(departingToken, HttpMethod.Post,
            $"/api/v1/live-sessions/{liveSessionId}/whiteboard/initialize");
        opened.StatusCode.Should().Be(HttpStatusCode.Created, await opened.Content.ReadAsStringAsync(Ct));
        var drawn = await SendAsync(departingToken, HttpMethod.Post,
            $"/api/v1/live-sessions/{liveSessionId}/whiteboard/strokes",
            new { strokeId = "tratto-di-ugo", dataJson = "{\"points\":[[1,2]]}" });
        drawn.StatusCode.Should().Be(HttpStatusCode.OK, await drawn.Content.ReadAsStringAsync(Ct));

        // U crea un gruppo, con V fra i membri.
        var created = await SendAsync(departingToken, HttpMethod.Post, "/api/v1/agent-memory/groups",
            new { name = "Giovedì da Vera", initialMemberUserIds = new[] { stayingId } });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        var groupId = await created.Content.ReadFromJsonAsync<Guid>(Ct);

        // Prima della cancellazione l'autore c'è, in ogni riga: dopo, il NULL l'ha scritto la chiave.
        (await WithDbAsync(db => db.Set<LiveSessionDiaryEntryEntity>().Where(d => d.Id == diaryEntryId)
            .Select(d => d.AuthorId).SingleAsync(Ct))).Should().Be(departingId);
        (await WithDbAsync(db => db.WhiteboardStates.Where(b => b.SessionId == liveSessionId)
            .Select(b => b.LastModifiedBy).SingleAsync(Ct))).Should().Be(departingId);
        (await WithDbAsync(db => db.GroupMemories.Where(g => g.Id == groupId)
            .Select(g => g.CreatorId).SingleAsync(Ct))).Should().Be(departingId);

        return new World(departingId, departingToken, stayingId, stayingToken, adminToken,
            liveSessionId, diaryEntryId, groupId);
    }

    private async Task DeleteTheDepartingAccountAsync(World w, DeletionPath path)
    {
        var response = path == DeletionPath.Self
            ? await SendAsync(w.DepartingToken, HttpMethod.Delete, "/api/v1/users/me")
            : await SendAsync(w.AdminToken, HttpMethod.Delete, $"/api/v1/admin/users/{w.DepartingId}");

        response.IsSuccessStatusCode.Should().BeTrue(
            $"the account must be deletable: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        (await WithDbAsync(db => db.Users.AnyAsync(u => u.Id == w.DepartingId, Ct))).Should().BeFalse("the account is gone");
    }

    // ---- plumbing ----

    private async Task<JsonElement> ReadJsonAsync(string token, string uri)
    {
        var response = await SendAsync(token, HttpMethod.Get, uri);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{uri} must stay readable for the others: {body}");
        using var json = JsonDocument.Parse(body);
        return json.RootElement.Clone();
    }

    private async Task<T> WithDbAsync<T>(Func<MeepleAiDbContext, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>());
    }

    private async Task WithScopeAsync(Func<IServiceProvider, Task> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await work(scope.ServiceProvider);
    }

    private async Task<HttpResponseMessage> SendAsync(string token, HttpMethod method, string uri, object? body = null)
    {
        var client = _factory.CreateClient();
        var request = body is null
            ? TestSessionHelper.CreateAuthenticatedRequest(method, uri, token)
            : TestSessionHelper.CreateAuthenticatedRequest(method, uri, token, body);
        return await client.SendAsync(request, Ct);
    }
}
