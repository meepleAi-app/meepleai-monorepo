using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Infrastructure.Entities.UserLibrary;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="PrivateGameSessionPersistenceTests"/>: host e database per classe. Ogni test
/// semina il proprio utente e il proprio gioco, con id nuovi, e non conta righe globali.
/// </summary>
public sealed class PrivateGameSessionPersistenceHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "private_game_sessions");

/// <summary>
/// #5315 — le colonne per le partite sui giochi privati, contro Postgres vero.
/// </summary>
/// <remarks>
/// <para>
/// <c>live_game_sessions.private_game_id</c> e <c>"GameSessions"."PrivateGameId"</c> puntano a
/// <c>private_games</c>; <c>game_id</c>/<c>"GameId"</c> restano la chiave verso <c>shared_games</c>, e
/// <c>"GameSessions"."GameId"</c> diventa nullable senza perderla. Una check per tabella vieta le due
/// colonne insieme.
/// </para>
/// <para>
/// Integrazione e non unit: le chiavi esterne e le check le applica solo Postgres, il provider in memoria
/// le ignora.
/// </para>
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5315")]
public sealed class PrivateGameSessionPersistenceTests : IClassFixture<PrivateGameSessionPersistenceHostFixture>
{
    private const string LiveSessionCheck = "ck_live_game_sessions_single_game_source";
    private const string GameSessionCheck = "CK_GameSessions_SingleGameSource";

    private readonly WebApplicationFactory<Program> _factory;

    public PrivateGameSessionPersistenceTests(PrivateGameSessionPersistenceHostFixture host)
    {
        _factory = host.Factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LiveSession_WithPrivateGameId_IsSavedAndReadBack()
    {
        var (userId, privateGameId) = await SeedOwnerWithPrivateGameAsync();

        var liveId = await SaveLiveSessionAsync(userId, privateGameId);

        using var scope = _factory.Services.CreateScope();
        var reread = await scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>().GetByIdAsync(liveId, Ct);
        reread.Should().NotBeNull();
        reread!.PrivateGameId.Should().Be(privateGameId);
        reread.GameId.Should().BeNull();
    }

    [Fact]
    public async Task GameSession_WithPrivateGameId_IsSavedReadBack_AndCountsInTheQuota()
    {
        var (userId, privateGameId) = await SeedOwnerWithPrivateGameAsync();

        var gameSessionId = await SaveGameSessionAsync(userId, gameId: null, privateGameId: privateGameId);

        using var scope = _factory.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        var reread = await repo.GetByIdAsync(gameSessionId, Ct);
        reread.Should().NotBeNull();
        reread!.PrivateGameId.Should().Be(privateGameId);
        reread.GameId.Should().BeNull();

        // La quota conta per creatore e stato, non per gioco: è il motivo per cui la riga esiste.
        (await repo.CountActiveByUserIdAsync(userId, Ct)).Should().Be(1);
    }

    [Fact]
    public async Task LiveSession_WithUnknownPrivateGameId_IsRejectedByTheForeignKey()
    {
        var (userId, _) = await SeedOwnerWithPrivateGameAsync();

        var act = () => SaveLiveSessionAsync(userId, privateGameId: Guid.NewGuid());

        await ShouldViolateAsync(act, PostgresErrorCodes.ForeignKeyViolation);
    }

    [Fact]
    public async Task GameSession_WithUnknownPrivateGameId_IsRejectedByTheForeignKey()
    {
        var (userId, _) = await SeedOwnerWithPrivateGameAsync();

        var act = () => SaveGameSessionAsync(userId, gameId: null, privateGameId: Guid.NewGuid());

        await ShouldViolateAsync(act, PostgresErrorCodes.ForeignKeyViolation);
    }

    [Fact]
    public async Task GameSession_WithUnknownGameId_IsStillRejectedBySharedGamesForeignKey()
    {
        // "GameId" diventa nullable: la chiave verso shared_games deve restare.
        var (userId, _) = await SeedOwnerWithPrivateGameAsync();

        var act = () => SaveGameSessionAsync(userId, gameId: Guid.NewGuid(), privateGameId: null);

        await ShouldViolateAsync(act, PostgresErrorCodes.ForeignKeyViolation);
    }

    [Fact]
    public async Task LiveSessionRow_WithBothGames_IsRejectedByTheCheck()
    {
        var (userId, privateGameId) = await SeedOwnerWithPrivateGameAsync();
        var sharedGameId = await SeedSharedGameAsync();
        var liveId = await SaveLiveSessionAsync(userId, privateGameId);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var act = () => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE live_game_sessions SET game_id = {sharedGameId} WHERE id = {liveId}", Ct);

        var thrown = await act.Should().ThrowAsync<PostgresException>();
        thrown.Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        thrown.Which.ConstraintName.Should().Be(LiveSessionCheck);
    }

    [Fact]
    public async Task GameSessionRow_WithBothGames_IsRejectedByTheCheck()
    {
        var (userId, privateGameId) = await SeedOwnerWithPrivateGameAsync();
        var sharedGameId = await SeedSharedGameAsync();
        var gameSessionId = await SaveGameSessionAsync(userId, gameId: null, privateGameId: privateGameId);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var act = () => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"GameSessions\" SET \"GameId\" = {sharedGameId} WHERE \"Id\" = {gameSessionId}", Ct);

        var thrown = await act.Should().ThrowAsync<PostgresException>();
        thrown.Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        thrown.Which.ConstraintName.Should().Be(GameSessionCheck);
    }

    [Fact]
    public async Task DeletingThePrivateGame_ClearsTheLink_AndKeepsBothRows()
    {
        // ON DELETE SET NULL: una cancellazione vera di private_games (PrivateGameRepository.DeleteAsync, o la
        // cascata dalla cancellazione dell'utente) non deve fallire sulle partite né cancellarle. Per questo la
        // check dice «al più una» delle due colonne: con «esattamente una», il SET NULL violerebbe la check e la
        // cancellazione del gioco fallirebbe.
        var (userId, privateGameId) = await SeedOwnerWithPrivateGameAsync();
        var liveId = await SaveLiveSessionAsync(userId, privateGameId);
        var gameSessionId = await SaveGameSessionAsync(userId, gameId: null, privateGameId: privateGameId);

        using (var before = _factory.Services.CreateScope())
        {
            var live = await before.ServiceProvider.GetRequiredService<ILiveSessionRepository>().GetByIdAsync(liveId, Ct);
            live!.PrivateGameId.Should().Be(privateGameId, "precondizione: il legame è stato scritto");
            var history = await before.ServiceProvider.GetRequiredService<IGameSessionRepository>().GetByIdAsync(gameSessionId, Ct);
            history!.PrivateGameId.Should().Be(privateGameId, "precondizione: il legame è stato scritto");

            var db = before.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM private_games WHERE id = {privateGameId}", Ct);
        }

        using var after = _factory.Services.CreateScope();
        var liveAfter = await after.ServiceProvider.GetRequiredService<ILiveSessionRepository>().GetByIdAsync(liveId, Ct);
        liveAfter.Should().NotBeNull("la partita resta");
        liveAfter!.PrivateGameId.Should().BeNull();
        var historyAfter = await after.ServiceProvider.GetRequiredService<IGameSessionRepository>().GetByIdAsync(gameSessionId, Ct);
        historyAfter.Should().NotBeNull("la riga di storico resta");
        historyAfter!.PrivateGameId.Should().BeNull();
    }

    // ── Helpers ────────────────────────────────────────────────────────────

    private static async Task ShouldViolateAsync(Func<Task> act, string sqlState)
    {
        var thrown = await act.Should().ThrowAsync<DbUpdateException>();
        thrown.Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.SqlState.Should().Be(sqlState);
    }

    private async Task<Guid> SaveLiveSessionAsync(Guid userId, Guid? privateGameId)
    {
        using var scope = _factory.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<ILiveSessionRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var session = LiveGameSession.Create(
            id: Guid.NewGuid(),
            createdByUserId: userId,
            gameName: "Il gioco di casa",
            privateGameId: privateGameId);

        await repo.AddAsync(session, Ct);
        await uow.SaveChangesAsync(Ct);
        return session.Id;
    }

    private async Task<Guid> SaveGameSessionAsync(Guid userId, Guid? gameId, Guid? privateGameId)
    {
        using var scope = _factory.Services.CreateScope();
        var repo = scope.ServiceProvider.GetRequiredService<IGameSessionRepository>();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var session = new GameSession(
            Guid.NewGuid(), gameId, [new SessionPlayer("Aaron", 1)], userId, privateGameId);

        await repo.AddAsync(session, Ct);
        await uow.SaveChangesAsync(Ct);
        return session.Id;
    }

    private async Task<(Guid UserId, Guid PrivateGameId)> SeedOwnerWithPrivateGameAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = $"private-game-sessions-{userId:N}@test.local",
            DisplayName = "Private Game Sessions Test User",
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
        });

        var privateGameId = Guid.NewGuid();
        db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = privateGameId,
            OwnerId = userId,
            Title = "Il gioco di casa",
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
        });

        await db.SaveChangesAsync(Ct);
        return (userId, privateGameId);
    }

    private async Task<Guid> SeedSharedGameAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var gameId = Guid.NewGuid();
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = gameId,
            Title = $"Private Game Sessions Catalog Game {gameId:N}",
            YearPublished = 2024,
            MinPlayers = 1,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
            MinAge = 10,
            ImageUrl = string.Empty,
            ThumbnailUrl = string.Empty,
            Description = string.Empty,
            CreatedBy = Guid.NewGuid(),
            CreatedAt = DateTime.UtcNow,
        });

        await db.SaveChangesAsync(Ct);
        return gameId;
    }
}
