using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameManagement.Domain.Services;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using SystemConfigurationEntity = Api.Infrastructure.Entities.SystemConfigurationEntity;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="CorrelatedGameSessionOnStartTests"/>.
/// </summary>
/// <remarks>
/// <para>
/// I test verificano la quota di sessioni per il piano Free, seminando il limite nella configurazione a database.
/// </para>
/// <para>
/// #4050. Host condiviso per la classe, database fresco per test. Prima questa classe
/// costruiva l'host dentro il proprio <c>InitializeAsync</c>, che xUnit chiama una volta per
/// METODO: ~24s a test, contro ~0,1s per il clone del database.
/// </para>
/// </remarks>
public sealed class CorrelatedGameSessionOnStartTestsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "correlated_quota");

/// <summary>
/// Integration tests for Issue #2587 Slice 1 — correlated GameSession at start + quota + lifecycle sync.
///
/// Proves the four acceptance criteria:
/// T1  — GameId-backed start → GameSession created + CorrelatedGameSessionId persisted + active count +1.
/// T2  — Quota enforced: starting beyond the Free limit (3) throws QuotaExceededException.
/// T3  — Complete → correlated GameSession is Completed + active count drops back to 0.
/// T4  — Free-form (GameId == null) start → no GameSession created; start succeeds.
///
/// #5315 — le partite sui giochi privati contano nella quota e nello storico come le altre:
/// T5  — avvio su un gioco privato → GameSession attivo con PrivateGameId, contato da SessionQuotaService.
/// T6  — la quota vale anche per i privati: oltre il limite Free l'avvio risponde QuotaExceededException.
/// T7  — il completamento chiude il GameSession correlato, che tiene il suo PrivateGameId, e libera la quota.
/// La partita a nome libero (né gioco del catalogo né privato) resta senza GameSession: è T4, invariato.
///
/// Tier limits (SessionQuotaService defaults):
///   Free  = 3 active sessions max (controllable via config key "SessionLimits:free:MaxSessions")
///   Normal = 10 max
///   Premium = unlimited
///
/// These tests use IntegrationWebApplicationFactory (which mocks Redis/embeddings) and
/// SharedTestcontainersFixture (shared Postgres container, isolated DB per test class).
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
public sealed class CorrelatedGameSessionOnStartTests
    : IClassFixture<CorrelatedGameSessionOnStartTestsHostFixture>, IAsyncLifetime
{
    private readonly CorrelatedGameSessionOnStartTestsHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;

    public CorrelatedGameSessionOnStartTests(CorrelatedGameSessionOnStartTestsHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    // Stable GUID for the seeder system user required by the FK on system_configurations.created_by_user_id.
    // Using a fixed value so it is deterministic and cannot collide with real test users (all random Guids).
    private static readonly Guid SystemSeederUserId = new("c0c0ffee-5eed-4e2e-aaaa-000000000099");

    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        // Seed Free-tier session limit = 1 via the DB-backed SystemConfiguration so that
        // IConfigurationService.GetValueAsync<int?>("SessionLimits:free:MaxSessions") returns 1.
        // NOTE: extraConfig on IntegrationWebApplicationFactory merges into the raw IConfiguration,
        // which is NOT read by ConfigurationService — it uses the DB-backed SystemConfiguration
        // bounded context (GetConfigByKeyQuery → ConfigurationRepository). Seeding the DB is the
        // only way to make the limit reach SessionQuotaService.GetLimitForTierAsync.
        await SeedSystemConfigAsync(db, "SessionLimits:free:MaxSessions", "1", "int");
    }

    // Host, client e database appartengono alla fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // ──────────────────────────────────────────────────────────────────────────
    // T1 — Start GameId-backed session: GameSession row created + correlated +
    //      active-sessions count becomes 1 (history-visibility + quota slot).
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "T1: Start GameId-backed live session creates correlated GameSession and increments active count")]
    public async Task T1_Start_GameIdBacked_CreatesCorrelatedGameSession_And_CountsActive()
    {
        // Arrange
        await using var scope = _factory.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var gameSessionRepo = scope.ServiceProvider.GetRequiredService<IGameSessionRepository>();

        var userId = await SeedUserAsync(db);
        var gameId = await SeedSharedGameAsync(db);

        // Active count is 0 before start
        var countBefore = await gameSessionRepo.CountActiveByUserIdAsync(userId);
        countBefore.Should().Be(0, "no sessions exist yet");

        var liveSessionId = await mediator.Send(new CreateLiveSessionCommand(UserId: userId, GameName: "Mage Knight", GameId: gameId));
        await mediator.Send(new AddPlayerToLiveSessionCommand(SessionId: liveSessionId, DisplayName: "Aaron", Color: PlayerColor.Red, UserId: userId));

        // Act
        await mediator.Send(new StartLiveSessionCommand(liveSessionId, userId, UserTier.Free, Role.User));

        // Assert — LiveGameSession.CorrelatedGameSessionId is non-null
        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var live = await verifyDb.LiveGameSessions.AsNoTracking().SingleAsync(s => s.Id == liveSessionId);
        live.CorrelatedGameSessionId.Should().NotBeNull(
            "StartLiveSessionCommandHandler must set CorrelatedGameSessionId for GameId-backed sessions");

        // Assert — the correlated GameSession row exists with correct fields
        var gsRow = await verifyDb.GameSessions
            .AsNoTracking()
            .SingleOrDefaultAsync(gs => gs.Id == live.CorrelatedGameSessionId!.Value);

        gsRow.Should().NotBeNull("a GameSession row must have been created and committed atomically with the LiveGameSession update");
        gsRow!.CreatedByUserId.Should().Be(userId, "the session creator must be propagated to the GameSession");
        gsRow.GameId.Should().Be(gameId, "GameSession must be linked to the same catalog game");
        // #3662 ha cambiato questo deliberatamente: StartLiveSessionCommandHandler chiama ora
        // `gameSession.Start()`, perche' un correlato lasciato in `Setup` per sempre faceva
        // rispondere 409 a ogni operazione del suo ciclo di vita (`Pause()` pretende InProgress,
        // `Complete()` InProgress o Paused). L'asserzione era rimasta a "Setup" e questo test era
        // rosso da allora — verificato con un run di CONTROLLO sulla versione non convertita, che
        // falliva identicamente, quindi la conversione di #4050 non c'entra.
        //
        // 🔴 Cio' che il test protegge NON e' il valore "Setup" ma il fatto che il correlato conti
        // nella quota, e lo asserisce la riga sotto: CountActiveByUserIdAsync conta
        // Setup | InProgress | Paused, quindi "InProgress" lo soddisfa. Non riportare questo a
        // "Setup" per far combaciare il nome con l'intenzione originale: romperebbe il prodotto.
        gsRow.Status.Should().Be("InProgress", "#3662: il correlato rispecchia la live session che si sta avviando");

        // Assert — active count is now 1 (quota-counting + history-visibility)
        var verifyRepo = verifyScope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        var countAfter = await verifyRepo.CountActiveByUserIdAsync(userId);
        countAfter.Should().Be(1, "the newly created correlated GameSession (in Setup status) must count as active");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // T2 — Quota enforced: with Free limit seeded to 1 in SystemConfiguration,
    //      starting a second GameId-backed session throws QuotaExceededException.
    //
    // Quota tier config approach: ConfigurationService.GetValueAsync reads from
    // the DB-backed SystemConfiguration bounded context (not raw IConfiguration).
    // InitializeAsync seeds a SystemConfigurationEntity row for key
    // "SessionLimits:free:MaxSessions" = "1" (ValueType "int") so
    // SessionQuotaService.GetLimitForTierAsync returns 1 instead of the
    // DefaultLimits.FreeMaxSessions fallback (3).
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "T2: Starting beyond Free tier limit throws QuotaExceededException")]
    public async Task T2_Start_BeyondQuota_ThrowsQuotaExceeded()
    {
        // Arrange — seed user + 2 shared games; start the first session (uses 1 of 1 slot)
        await using var scope = _factory.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = await SeedUserAsync(db);
        var gameId1 = await SeedSharedGameAsync(db);
        var gameId2 = await SeedSharedGameAsync(db);

        var session1Id = await mediator.Send(new CreateLiveSessionCommand(UserId: userId, GameName: "Game 1", GameId: gameId1));
        await mediator.Send(new AddPlayerToLiveSessionCommand(SessionId: session1Id, DisplayName: "Aaron", Color: PlayerColor.Red, UserId: userId));
        await mediator.Send(new StartLiveSessionCommand(session1Id, userId, UserTier.Free, Role.User));

        // Confirm slot is full (active count == 1 == limit)
        await using var checkScope = _factory.Services.CreateAsyncScope();
        var checkRepo = checkScope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        var countAfterFirst = await checkRepo.CountActiveByUserIdAsync(userId);
        countAfterFirst.Should().Be(1, "first session consumed the single Free-tier slot");

        // Prepare the second session up to the point of start (create + addPlayer)
        await using var scope2 = _factory.Services.CreateAsyncScope();
        var mediator2 = scope2.ServiceProvider.GetRequiredService<IMediator>();
        var session2Id = await mediator2.Send(new CreateLiveSessionCommand(UserId: userId, GameName: "Game 2", GameId: gameId2));
        await mediator2.Send(new AddPlayerToLiveSessionCommand(SessionId: session2Id, DisplayName: "Aaron", Color: PlayerColor.Blue, UserId: userId));

        // Act — attempt to start beyond the quota limit
        await using var scope3 = _factory.Services.CreateAsyncScope();
        var mediator3 = scope3.ServiceProvider.GetRequiredService<IMediator>();
        Func<Task> act = () => mediator3.Send(new StartLiveSessionCommand(session2Id, userId, UserTier.Free, Role.User));

        // Assert — throws QuotaExceededException (mapped to 409 at the HTTP layer)
        await act.Should().ThrowAsync<QuotaExceededException>(
            "starting a second GameId-backed session when the Free tier limit (1) is already reached " +
            "must be rejected by the quota check in StartLiveSessionCommandHandler");

        // Assert — the second session does NOT have a correlated GameSession (creation was rolled back / never committed)
        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var live2 = await verifyDb.LiveGameSessions.AsNoTracking().SingleAsync(s => s.Id == session2Id);
        live2.CorrelatedGameSessionId.Should().BeNull(
            "the quota check must fire BEFORE the GameSession is created; rolling back leaves CorrelatedGameSessionId null");

        // Active count must still be 1 (not 2)
        var verifyRepo = verifyScope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        var finalCount = await verifyRepo.CountActiveByUserIdAsync(userId);
        finalCount.Should().Be(1, "the failed start must not have created a new active GameSession");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // T3 — Complete frees the quota: after completing the live session the
    //      correlated GameSession is Completed and CountActiveByUserId drops to 0.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "T3: Completing live session marks correlated GameSession Completed and frees the quota slot")]
    public async Task T3_Complete_FreesQuota_And_MarksCorrelatedCompleted()
    {
        // Arrange — create + addPlayer + start
        await using var scope = _factory.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = await SeedUserAsync(db);
        var gameId = await SeedSharedGameAsync(db);

        var liveSessionId = await mediator.Send(new CreateLiveSessionCommand(UserId: userId, GameName: "Wingspan", GameId: gameId));
        await mediator.Send(new AddPlayerToLiveSessionCommand(SessionId: liveSessionId, DisplayName: "Aaron", Color: PlayerColor.Green, UserId: userId));
        await mediator.Send(new StartLiveSessionCommand(liveSessionId, userId, UserTier.Free, Role.User));

        // Confirm slot is consumed
        await using var preScope = _factory.Services.CreateAsyncScope();
        var preRepo = preScope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        var countBefore = await preRepo.CountActiveByUserIdAsync(userId);
        countBefore.Should().Be(1, "started session must be counting as active");

        // Act — complete the live session
        await using var completeScope = _factory.Services.CreateAsyncScope();
        var completeMediatorInstance = completeScope.ServiceProvider.GetRequiredService<IMediator>();
        await completeMediatorInstance.Send(new CompleteLiveSessionCommand(liveSessionId));

        // Assert — the correlated GameSession is now Completed (no longer Active)
        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var live = await verifyDb.LiveGameSessions.AsNoTracking().SingleAsync(s => s.Id == liveSessionId);
        live.CorrelatedGameSessionId.Should().NotBeNull("pre-condition: correlation was set at start");

        var gsRow = await verifyDb.GameSessions
            .AsNoTracking()
            .SingleAsync(gs => gs.Id == live.CorrelatedGameSessionId!.Value);

        gsRow.Status.Should().Be("Completed",
            "CompleteLiveSessionCommandHandler must call GameSession.MarkCorrelatedComplete " +
            "so the shadow record transitions to Completed and stops counting as active");
        gsRow.CompletedAt.Should().NotBeNull("CompletedAt must be stamped by MarkCorrelatedComplete");

        // Assert — active count is back to 0 (slot freed)
        var verifyRepo = verifyScope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        var countAfter = await verifyRepo.CountActiveByUserIdAsync(userId);
        countAfter.Should().Be(0,
            "a Completed GameSession must not be counted by CountActiveByUserIdAsync " +
            "(which filters on Setup / InProgress / Paused statuses only)");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // T4 — Free-form (GameId == null): start succeeds but NO GameSession is created
    //      and CorrelatedGameSessionId stays null.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "T4: Free-form (GameId=null) start succeeds without creating a correlated GameSession")]
    public async Task T4_Start_FreeForm_NoGameId_DoesNotCreateGameSession()
    {
        // Arrange
        await using var scope = _factory.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = await SeedUserAsync(db);

        // Create a free-form session: GameId explicitly null (no catalog game)
        var liveSessionId = await mediator.Send(new CreateLiveSessionCommand(UserId: userId, GameName: "Quick Game", GameId: null));
        await mediator.Send(new AddPlayerToLiveSessionCommand(SessionId: liveSessionId, DisplayName: "Aaron", Color: PlayerColor.Yellow, UserId: userId));

        // Act — start succeeds without quota check (no GameId → no GameSession created)
        Func<Task> act = () => mediator.Send(new StartLiveSessionCommand(liveSessionId, userId, UserTier.Free, Role.User));
        await act.Should().NotThrowAsync("free-form sessions bypass quota and GameSession creation");

        // Assert — CorrelatedGameSessionId is still null
        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var live = await verifyDb.LiveGameSessions.AsNoTracking().SingleAsync(s => s.Id == liveSessionId);
        live.CorrelatedGameSessionId.Should().BeNull(
            "free-form sessions (GameId == null) must not create or link a correlated GameSession");

        // Assert — NO GameSession row created for this user
        var gsCount = await verifyDb.GameSessions
            .AsNoTracking()
            .CountAsync(gs => gs.CreatedByUserId == userId);

        gsCount.Should().Be(0,
            "no GameSession must be created for a free-form live session; " +
            "only GameId-backed sessions participate in the quota/history saga");

        // Assert — active count stays 0 (free-form doesn't consume a quota slot)
        var verifyRepo = verifyScope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        var count = await verifyRepo.CountActiveByUserIdAsync(userId);
        count.Should().Be(0,
            "free-form live sessions do not create a GameSession and therefore never appear in the active count");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // T5 — #5315: avvio di una partita su un gioco privato → GameSession correlato
    //      con PrivateGameId (mai in GameId), attivo e contato dalla quota.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "T5: Avvio su un gioco privato: GameSession correlato con PrivateGameId, contato dalla quota (#5315)")]
    [Trait("Issue", "5315")]
    public async Task T5_Start_PrivateGame_CreatesCorrelatedGameSession_CountedByTheQuota()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = await SeedUserAsync(db);
        var privateGameId = await SeedPrivateGameAsync(db, userId);

        var liveSessionId = await StartPrivateGameSessionAsync(mediator, userId, privateGameId);

        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var live = await verifyDb.LiveGameSessions.AsNoTracking().SingleAsync(s => s.Id == liveSessionId);
        live.CorrelatedGameSessionId.Should().NotBeNull(
            "una partita su un gioco privato conta nello storico come le altre: l'avvio crea il GameSession correlato");

        var gsRow = await verifyDb.GameSessions
            .AsNoTracking()
            .SingleAsync(gs => gs.Id == live.CorrelatedGameSessionId!.Value);
        gsRow.PrivateGameId.Should().Be(privateGameId, "il GameSession porta il gioco privato della partita");
        gsRow.GameId.Should().BeNull("un id di gioco privato non va mai in GameId, che punta a shared_games");
        gsRow.CreatedByUserId.Should().Be(userId, "la quota è del creatore della partita");
        gsRow.Status.Should().Be("InProgress", "#3662: il correlato rispecchia la partita che si sta avviando");

        // La quota di questo utente Free è 1 (InitializeAsync): la partita privata la occupa tutta.
        var quotaService = verifyScope.ServiceProvider.GetRequiredService<ISessionQuotaService>();
        var quota = await quotaService.CheckQuotaAsync(userId, UserTier.Free, Role.User);
        quota.CurrentCount.Should().Be(1, "SessionQuotaService conta il GameSession della partita privata");
        quota.IsAllowed.Should().BeFalse("con il limite Free a 1, la partita privata ha preso l'unico posto");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // T6 — #5315: la quota vale anche per i giochi privati. Con il limite Free a 1
    //      già occupato da una partita privata, l'avvio di una seconda è rifiutato.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "T6: Oltre la quota Free anche una partita su un gioco privato è rifiutata (#5315)")]
    [Trait("Issue", "5315")]
    public async Task T6_Start_PrivateGame_BeyondQuota_ThrowsQuotaExceeded()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = await SeedUserAsync(db);
        var privateGameId1 = await SeedPrivateGameAsync(db, userId);
        var privateGameId2 = await SeedPrivateGameAsync(db, userId);

        await StartPrivateGameSessionAsync(mediator, userId, privateGameId1);

        await using var scope2 = _factory.Services.CreateAsyncScope();
        var mediator2 = scope2.ServiceProvider.GetRequiredService<IMediator>();
        var session2Id = await mediator2.Send(new CreateLiveSessionCommand(
            UserId: userId, GameName: "Il secondo gioco di casa", PrivateGameId: privateGameId2));
        await mediator2.Send(new AddPlayerToLiveSessionCommand(SessionId: session2Id, DisplayName: "Aaron", Color: PlayerColor.Blue, UserId: userId));

        await using var scope3 = _factory.Services.CreateAsyncScope();
        var mediator3 = scope3.ServiceProvider.GetRequiredService<IMediator>();
        Func<Task> act = () => mediator3.Send(new StartLiveSessionCommand(session2Id, userId, UserTier.Free, Role.User));

        await act.Should().ThrowAsync<QuotaExceededException>(
            "una partita su un gioco privato occupa un posto della quota, e oltre il limite l'avvio è rifiutato");

        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var live2 = await verifyDb.LiveGameSessions.AsNoTracking().SingleAsync(s => s.Id == session2Id);
        live2.Status.Should().Be((int)LiveSessionStatus.Created, "l'avvio rifiutato non ha avviato la partita");
        live2.CorrelatedGameSessionId.Should().BeNull("la quota si controlla PRIMA di creare il GameSession");

        var verifyRepo = verifyScope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        (await verifyRepo.CountActiveByUserIdAsync(userId)).Should().Be(1,
            "l'avvio rifiutato non ha aggiunto un GameSession attivo");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // T7 — #5315: il completamento di una partita privata chiude il GameSession
    //      correlato (che resta legato al gioco privato) e libera la quota.
    // ──────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "T7: Il completamento di una partita privata chiude il GameSession correlato e libera la quota (#5315)")]
    [Trait("Issue", "5315")]
    public async Task T7_Complete_PrivateGame_MarksCorrelatedCompleted_And_FreesTheQuota()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = await SeedUserAsync(db);
        var privateGameId = await SeedPrivateGameAsync(db, userId);

        var liveSessionId = await StartPrivateGameSessionAsync(mediator, userId, privateGameId);

        await using var completeScope = _factory.Services.CreateAsyncScope();
        await completeScope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(new CompleteLiveSessionCommand(liveSessionId));

        await using var verifyScope = _factory.Services.CreateAsyncScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var live = await verifyDb.LiveGameSessions.AsNoTracking().SingleAsync(s => s.Id == liveSessionId);
        live.CorrelatedGameSessionId.Should().NotBeNull("pre-condizione: l'avvio ha creato il GameSession correlato");

        var gsRow = await verifyDb.GameSessions
            .AsNoTracking()
            .SingleAsync(gs => gs.Id == live.CorrelatedGameSessionId!.Value);
        gsRow.Status.Should().Be("Completed", "il completamento chiude il GameSession correlato anche per i privati");
        gsRow.CompletedAt.Should().NotBeNull("MarkCorrelatedComplete timbra CompletedAt");
        // UpdateAsync riscrive la riga intera dal dominio: una colonna che il mapper dimenticasse tornerebbe null,
        // e la partita sparirebbe dallo storico del gioco privato.
        gsRow.PrivateGameId.Should().Be(privateGameId, "lo storico resta legato al gioco privato dopo la chiusura");

        var verifyRepo = verifyScope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        (await verifyRepo.CountActiveByUserIdAsync(userId)).Should().Be(0, "un GameSession Completed non è attivo");

        var quotaService = verifyScope.ServiceProvider.GetRequiredService<ISessionQuotaService>();
        var quota = await quotaService.CheckQuotaAsync(userId, UserTier.Free, Role.User);
        quota.IsAllowed.Should().BeTrue("chiusa la partita privata, il posto della quota è di nuovo libero");
    }

    // ──────────────────────────────────────────────────────────────────────────
    // Helpers
    // ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Seeds a SystemConfiguration row so that IConfigurationService.GetValueAsync reads the
    /// test-overridden value from the DB (not from the raw IConfiguration which is not consulted
    /// by ConfigurationService). Requires a real user row due to the Restrict FK on created_by_user_id.
    /// </summary>
    private static async Task SeedSystemConfigAsync(MeepleAiDbContext db, string key, string value, string valueType)
    {
        // Ensure the seeder system user exists (FK constraint on created_by_user_id — Restrict delete).
        var systemUserExists = await db.Users.AnyAsync(u => u.Id == SystemSeederUserId);
        if (!systemUserExists)
        {
            db.Users.Add(new UserEntity
            {
                Id = SystemSeederUserId,
                Email = "integration-system-seeder@test.invalid",
                DisplayName = "Integration System Seeder",
                PasswordHash = "placeholder.NeverLogsIn",
                Role = "user",
                Tier = "free",
                Status = "Active",
                EmailVerified = false,
                CreatedAt = DateTime.UtcNow,
            });
        }

        db.SystemConfigurations.Add(new SystemConfigurationEntity
        {
            Id = Guid.NewGuid(),
            Key = key,
            Value = value,
            ValueType = valueType,
            Description = $"Integration test seed: {key} = {value}",
            Category = "SessionLimits",
            IsActive = true,
            RequiresRestart = false,
            Environment = "All",
            Version = 1,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            CreatedByUserId = SystemSeederUserId,
        });

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<Guid> SeedUserAsync(MeepleAiDbContext db)
    {
        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"corr-quota-{userId:N}@test.local",
            DisplayName = "Correlated Quota Test User",
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return userId;
    }

    /// <summary>
    /// #5315: crea, fa sedere il creatore e avvia una partita sul gioco privato, come il foglio «Chi gioca?»
    /// (il titolo lo legge il server). Restituisce l'id della partita live.
    /// </summary>
    private static async Task<Guid> StartPrivateGameSessionAsync(IMediator mediator, Guid userId, Guid privateGameId)
    {
        var liveSessionId = await mediator.Send(new CreateLiveSessionCommand(
            UserId: userId, GameName: "Il gioco di casa", PrivateGameId: privateGameId));
        await mediator.Send(new AddPlayerToLiveSessionCommand(SessionId: liveSessionId, DisplayName: "Aaron", Color: PlayerColor.Red, UserId: userId));
        await mediator.Send(new StartLiveSessionCommand(liveSessionId, userId, UserTier.Free, Role.User));
        return liveSessionId;
    }

    private static async Task<Guid> SeedPrivateGameAsync(MeepleAiDbContext db, Guid ownerId)
    {
        var privateGameId = Guid.NewGuid();
        db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = privateGameId,
            OwnerId = ownerId,
            Title = $"Gioco di casa {privateGameId:N}",
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return privateGameId;
    }

    private static async Task<Guid> SeedSharedGameAsync(MeepleAiDbContext db)
    {
        var gameId = Guid.NewGuid();
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId,
            Title = $"Correlation Test Game {gameId:N}",
            YearPublished = 2024,
            MinPlayers = 1,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
            MinAge = 10,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            Description = string.Empty,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return gameId;
    }
}
