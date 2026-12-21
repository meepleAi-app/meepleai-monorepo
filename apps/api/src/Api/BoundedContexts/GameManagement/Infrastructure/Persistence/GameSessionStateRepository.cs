using System.Text.Json;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of GameSessionState repository.
/// Maps between domain GameSessionState entity and GameSessionStateEntity persistence model.
/// Issue #2403: GameSessionState Entity
/// </summary>
internal class GameSessionStateRepository : RepositoryBase, IGameSessionStateRepository
{
    public GameSessionStateRepository(MeepleAiDbContext dbContext, IDomainEventCollector eventCollector)
        : base(dbContext, eventCollector)
    {
    }

    public async Task<GameSessionState?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var stateEntity = await DbContext.GameSessionStates
            .Include(s => s.Snapshots)
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken)
            .ConfigureAwait(false);

        return stateEntity != null ? MapToDomain(stateEntity) : null;
    }

    public async Task<GameSessionState?> GetBySessionIdAsync(Guid gameSessionId, CancellationToken cancellationToken = default)
    {
        var stateEntity = await DbContext.GameSessionStates
            .Include(s => s.Snapshots)
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.GameSessionId == gameSessionId, cancellationToken)
            .ConfigureAwait(false);

        return stateEntity != null ? MapToDomain(stateEntity) : null;
    }

    public async Task AddAsync(GameSessionState state, CancellationToken cancellationToken = default)
    {
        // Collect domain events BEFORE mapping to persistence entity
        CollectDomainEvents(state);

        var stateEntity = MapToPersistence(state);
        await DbContext.GameSessionStates.AddAsync(stateEntity, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Salva l'aggregato letto <c>AsNoTracking</c> e modificato.
    /// </summary>
    /// <remarks>
    /// #5254: prima riattaccava il grafo con <c>DbSet.Update()</c>. Ogni snapshot ha già un id,
    /// quindi <c>Update</c> li marcava tutti <c>Modified</c>, e uno snapshot NUOVO diventava un
    /// <c>UPDATE</c> su una riga che non esiste: 0 righe, <c>DbUpdateConcurrencyException</c>, 409.
    /// Fallivano così creazione di snapshot, restore e apply-suggestion. Ora la radice si attacca
    /// <c>Modified</c> (il suo xmin letto fa da token, #3651/#3688) e gli snapshot si riconciliano
    /// con quelli in database: <c>Added</c> i nuovi, <c>Unchanged</c> gli altri. Il dominio non
    /// modifica né toglie uno snapshot dopo averlo creato, quindi non servono altri stati.
    /// </remarks>
    public async Task UpdateAsync(GameSessionState state, CancellationToken cancellationToken = default)
    {
        // Collect domain events BEFORE updating persistence entity
        CollectDomainEvents(state);

        var stateEntity = MapToPersistence(state);
        var snapshots = stateEntity.Snapshots.ToList();

        var existingSnapshotIds = await DbContext.Set<GameStateSnapshotEntity>()
            .AsNoTracking()
            .Where(s => s.SessionStateId == stateEntity.Id)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Detach whatever this context already tracks for the aggregate, so the fresh graph is the
        // only copy (a second instance with the same key would be an identity conflict).
        foreach (var entry in DbContext.ChangeTracker.Entries<GameStateSnapshotEntity>()
                     .Where(e => e.Entity.SessionStateId == stateEntity.Id).ToList())
        {
            entry.State = EntityState.Detached;
        }

        var trackedRoot = DbContext.ChangeTracker.Entries<GameSessionStateEntity>()
            .FirstOrDefault(e => e.Entity.Id == stateEntity.Id);
        if (trackedRoot != null)
            trackedRoot.State = EntityState.Detached;

        // Root first, on its own: Entry().State does not walk the graph, unlike Update().
        stateEntity.Snapshots = new List<GameStateSnapshotEntity>();
        DbContext.Entry(stateEntity).State = EntityState.Modified;

        foreach (var snapshot in snapshots)
        {
            DbContext.Entry(snapshot).State = existingSnapshotIds.Contains(snapshot.Id)
                ? EntityState.Unchanged
                : EntityState.Added;
        }
    }

    public async Task<bool> ExistsBySessionIdAsync(Guid gameSessionId, CancellationToken cancellationToken = default)
    {
        return await DbContext.GameSessionStates
            .AnyAsync(s => s.GameSessionId == gameSessionId, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Check if already tracked to avoid EF Core tracking conflicts
        var tracked = DbContext.ChangeTracker.Entries<GameSessionStateEntity>()
            .FirstOrDefault(e => e.Entity.Id == id);

        if (tracked != null)
        {
            DbContext.GameSessionStates.Remove(tracked.Entity);
        }
        else
        {
            var stateEntity = new GameSessionStateEntity { Id = id };
            DbContext.GameSessionStates.Remove(stateEntity);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Maps persistence entity to domain entity.
    /// </summary>
    private static GameSessionState MapToDomain(GameSessionStateEntity entity)
    {
        // Parse current state JSON
        var currentState = JsonDocument.Parse(entity.CurrentStateJson);

        // Map snapshots collection
        var snapshotsList = entity.Snapshots.Select(MapSnapshotToDomain).ToList();

        // Use internal constructor for reconstruction
        var domainState = new GameSessionState(
            id: entity.Id,
            gameSessionId: entity.GameSessionId,
            templateId: entity.TemplateId,
            currentState: currentState,
            version: entity.Version,
            lastUpdatedAt: entity.LastUpdatedAt,
            lastUpdatedBy: entity.LastUpdatedBy,
            snapshots: snapshotsList
        );

        // #3651/#3688: il token letto viaggia con l'aggregato. UpdateAsync stacca l'entità
        // tracciata e riattacca un grafo detached, dove EF usa i valori correnti come original
        // values: senza questa riga la WHERE avrebbe xmin = 0 e ogni scrittura fallirebbe.
        domainState.SetXmin(entity.Xmin);

        return domainState;
    }

    /// <summary>
    /// Maps domain entity to persistence entity.
    /// </summary>
    private static GameSessionStateEntity MapToPersistence(GameSessionState domainEntity)
    {
        var stateEntity = new GameSessionStateEntity
        {
            Id = domainEntity.Id,
            GameSessionId = domainEntity.GameSessionId,
            TemplateId = domainEntity.TemplateId,
            CurrentStateJson = domainEntity.GetStateAsString(),
            Version = domainEntity.Version,
            LastUpdatedAt = domainEntity.LastUpdatedAt,
            LastUpdatedBy = domainEntity.LastUpdatedBy,
            // #3651/#3688: round-trip del concurrency token verso il grafo detached.
            Xmin = domainEntity.Xmin,
        };

        // Map snapshots
        stateEntity.Snapshots = domainEntity.Snapshots
            .Select(MapSnapshotToPersistence)
            .ToList();

        return stateEntity;
    }

    /// <summary>
    /// Maps snapshot persistence entity to domain entity.
    /// </summary>
    private static GameStateSnapshot MapSnapshotToDomain(GameStateSnapshotEntity entity)
    {
        var stateJson = JsonDocument.Parse(entity.StateJson);

        // Use internal constructor for reconstruction
        return new GameStateSnapshot(
            id: entity.Id,
            sessionStateId: entity.SessionStateId,
            state: stateJson,
            turnNumber: entity.TurnNumber,
            description: entity.Description,
            createdAt: entity.CreatedAt,
            createdBy: entity.CreatedBy
        );
    }

    /// <summary>
    /// Maps snapshot domain entity to persistence entity.
    /// </summary>
    private static GameStateSnapshotEntity MapSnapshotToPersistence(GameStateSnapshot domainEntity)
    {
        return new GameStateSnapshotEntity
        {
            Id = domainEntity.Id,
            SessionStateId = domainEntity.SessionStateId,
            StateJson = domainEntity.GetStateAsString(),
            TurnNumber = domainEntity.TurnNumber,
            Description = domainEntity.Description,
            CreatedAt = domainEntity.CreatedAt,
            CreatedBy = domainEntity.CreatedBy
        };
    }
}
