using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities.GameManagement;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.GameManagement.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of <see cref="IGameNightInvitationRepository"/>.
/// Maps between the domain <see cref="GameNightInvitation"/> aggregate and the
/// <see cref="GameNightInvitationEntity"/> persistence model.
/// Issue #607 (Wave A.5a): GameNight token-based RSVP backend extension.
/// </summary>
internal class GameNightInvitationRepository : RepositoryBase, IGameNightInvitationRepository
{
    private readonly ILogger<GameNightInvitationRepository> _logger;

    public GameNightInvitationRepository(
        MeepleAiDbContext dbContext,
        IDomainEventCollector eventCollector,
        ILogger<GameNightInvitationRepository> logger)
        : base(dbContext, eventCollector)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Defensive enum parser: returns the parsed value when valid, otherwise logs an error
    /// and returns the corruption fallback. Matches the pattern in
    /// <see cref="GameNightEventRepository"/> to prevent 500 errors from legacy/typo'd
    /// status values in the persistence layer.
    /// </summary>
    private TEnum ParseEnumSafe<TEnum>(
        string rawValue,
        TEnum corruptedFallback,
        string entityId,
        string fieldName) where TEnum : struct, Enum
    {
        if (Enum.TryParse<TEnum>(rawValue, ignoreCase: false, out var parsed)
            && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        _logger.LogError(
            "Corrupted {EnumType} value '{RawValue}' for entity {EntityId}.{FieldName}. Mapped to {Fallback}.",
            typeof(TEnum).Name, rawValue, entityId, fieldName, corruptedFallback);

        return corruptedFallback;
    }

    public async Task<GameNightInvitation?> GetByIdAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.GameNightInvitations
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);

        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<GameNightInvitation?> GetByUnsubscribeKeyAsync(
        string unsubscribeKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(unsubscribeKey);

        var entity = await DbContext.GameNightInvitations
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.UnsubscribeKey == unsubscribeKey, cancellationToken).ConfigureAwait(false);

        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<GameNightInvitation?> GetByTokenAsync(
        string token, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        var entity = await DbContext.GameNightInvitations
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Token == token, cancellationToken).ConfigureAwait(false);

        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<GameNightInvitation?> GetAnsweredByUserAsync(
        Guid gameNightId, Guid userId, CancellationToken cancellationToken = default)
    {
        var email = await GameNightInvitationQueries.NormalizedEmailOfAsync(DbContext, userId, cancellationToken)
            .ConfigureAwait(false);
        if (email is null)
            return null;

        // Two answered invitations for one address and night can exist (a re-invite is only refused while the
        // first is Pending). The row read and the row written must be the same one, so the choice mirrors
        // GetEmailGuestRsvpStatusesAsync: an acceptance outranks a decline, then the most recent answer.
        var accepted = nameof(GameNightInvitationStatus.Accepted);
        var entity = await DbContext.GameNightInvitations
            .AsNoTracking()
            .Where(GameNightInvitationQueries.AnsweredBy(userId, email))
            .Where(i => i.GameNightId == gameNightId)
            .OrderByDescending(i => i.Status == accepted)
            .ThenByDescending(i => i.RespondedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<IReadOnlyList<GameNightInvitation>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var entities = await DbContext.GameNightInvitations
            .AsNoTracking()
            .OrderByDescending(i => i.CreatedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<IReadOnlyList<GameNightInvitation>> GetByGameNightIdAsync(
        Guid gameNightId, CancellationToken cancellationToken = default)
    {
        var entities = await DbContext.GameNightInvitations
            .AsNoTracking()
            .Where(i => i.GameNightId == gameNightId)
            .OrderByDescending(i => i.CreatedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return entities.Select(MapToDomain).ToList();
    }

    public async Task<int> CountAcceptedByGameNightIdAsync(
        Guid gameNightId, CancellationToken cancellationToken = default)
    {
        var acceptedLiteral = nameof(GameNightInvitationStatus.Accepted);

        return await DbContext.GameNightInvitations
            .AsNoTracking()
            .Where(i => i.GameNightId == gameNightId && i.Status == acceptedLiteral)
            .CountAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> ExistsPendingByEmailAsync(
        Guid gameNightId, string email, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        var pendingLiteral = nameof(GameNightInvitationStatus.Pending);
        var normalizedEmail = GameNightGuestEmailOptOut.Normalize(email);

        return await DbContext.GameNightInvitations
            .AsNoTracking()
            .AnyAsync(
                i => i.GameNightId == gameNightId
                    && i.Email == normalizedEmail
                    && i.Status == pendingLiteral,
                cancellationToken).ConfigureAwait(false);
    }

    public async Task AddAsync(
        GameNightInvitation invitation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        CollectDomainEvents(invitation);

        var entity = MapToPersistence(invitation);
        await DbContext.GameNightInvitations
            .AddAsync(entity, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task UpdateAsync(
        GameNightInvitation invitation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        CollectDomainEvents(invitation);

        var entity = MapToPersistence(invitation);
        DbContext.GameNightInvitations.Update(entity);

        // MapToPersistence does not carry TestRunId (a test-support stamp, not part of the aggregate), and Update()
        // would write NULL over it: a row seeded by an E2E run would escape CleanupTestEntitiesCommandHandler (#4744).
        DbContext.Entry(entity).Property(e => e.TestRunId).IsModified = false;
        return Task.CompletedTask;
    }

    public async Task MarkRsvpConfirmationSentAsync(
        Guid invitationId, DateTimeOffset sentAt, CancellationToken cancellationToken = default) =>
        await DbContext.GameNightInvitations
            .Where(i => i.Id == invitationId && i.RsvpConfirmationSentAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.RsvpConfirmationSentAt, sentAt), cancellationToken)
            .ConfigureAwait(false);

    public async Task MarkCancellationNoticeSentAsync(
        Guid invitationId, DateTimeOffset sentAt, CancellationToken cancellationToken = default) =>
        await DbContext.GameNightInvitations
            .Where(i => i.Id == invitationId && i.CancellationNoticeSentAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.CancellationNoticeSentAt, sentAt), cancellationToken)
            .ConfigureAwait(false);

    public async Task MarkReminder24hSentAsync(
        Guid invitationId, DateTimeOffset sentAt, CancellationToken cancellationToken = default) =>
        await DbContext.GameNightInvitations
            .Where(i => i.Id == invitationId && i.Reminder24hSentAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.Reminder24hSentAt, sentAt), cancellationToken)
            .ConfigureAwait(false);

    public async Task<bool> TryClaimResendAsync(
        Guid invitationId,
        DateTimeOffset sentAt,
        DateTimeOffset lastSentNoLaterThan,
        DateTimeOffset expiresAtLeastAt,
        CancellationToken cancellationToken = default)
    {
        var pending = nameof(GameNightInvitationStatus.Pending);
        var claimed = await DbContext.GameNightInvitations
            .Where(i => i.Id == invitationId
                && i.Status == pending
                && (i.LastResentAt ?? i.CreatedAt) <= lastSentNoLaterThan)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.LastResentAt, sentAt)
                .SetProperty(i => i.ExpiresAt, i => i.ExpiresAt > expiresAtLeastAt ? i.ExpiresAt : expiresAtLeastAt),
                cancellationToken)
            .ConfigureAwait(false);
        return claimed == 1;
    }

    public async Task ReleaseResendClaimAsync(
        Guid invitationId,
        DateTimeOffset sentAt,
        DateTimeOffset? previousLastResentAt,
        DateTimeOffset previousExpiresAt,
        CancellationToken cancellationToken = default) =>
        await DbContext.GameNightInvitations
            .Where(i => i.Id == invitationId && i.LastResentAt == sentAt)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.LastResentAt, previousLastResentAt)
                .SetProperty(i => i.ExpiresAt, previousExpiresAt),
                cancellationToken)
            .ConfigureAwait(false);

    public Task DeleteAsync(
        GameNightInvitation invitation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        var entity = MapToPersistence(invitation);
        DbContext.GameNightInvitations.Remove(entity);
        return Task.CompletedTask;
    }

    public async Task<bool> ExistsAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        return await DbContext.GameNightInvitations
            .AsNoTracking()
            .AnyAsync(i => i.Id == id, cancellationToken).ConfigureAwait(false);
    }

    private static GameNightInvitationEntity MapToPersistence(GameNightInvitation domain)
    {
        ArgumentNullException.ThrowIfNull(domain);

        return new GameNightInvitationEntity
        {
            Id = domain.Id,
            Token = domain.Token,
            GameNightId = domain.GameNightId,
            Email = domain.Email,
            Status = domain.Status.ToString(),
            ExpiresAt = domain.ExpiresAt,
            RespondedAt = domain.RespondedAt,
            RespondedByUserId = domain.RespondedByUserId,
            RespondedByName = domain.RespondedByName,
            CreatedAt = domain.CreatedAt,
            CreatedBy = domain.CreatedBy,
            RsvpConfirmationSentAt = domain.RsvpConfirmationSentAt,
            CancellationNoticeSentAt = domain.CancellationNoticeSentAt,
            UnsubscribeKey = domain.UnsubscribeKey,
            Reminder24hSentAt = domain.Reminder24hSentAt,
            LastResentAt = domain.LastResentAt,
            Xmin = domain.Xmin
        };
    }

    private GameNightInvitation MapToDomain(GameNightInvitationEntity entity)
    {
        var status = ParseEnumSafe(
            entity.Status,
            GameNightInvitationStatus.Cancelled, // safest terminal fallback for corrupted rows
            entity.Id.ToString(),
            nameof(entity.Status));

        var invitation = GameNightInvitation.Reconstitute(
            id: entity.Id,
            token: entity.Token,
            gameNightId: entity.GameNightId,
            email: entity.Email,
            status: status,
            expiresAt: entity.ExpiresAt,
            respondedAt: entity.RespondedAt,
            respondedByUserId: entity.RespondedByUserId,
            createdAt: entity.CreatedAt,
            createdBy: entity.CreatedBy,
            respondedByName: entity.RespondedByName,
            rsvpConfirmationSentAt: entity.RsvpConfirmationSentAt,
            cancellationNoticeSentAt: entity.CancellationNoticeSentAt,
            unsubscribeKey: entity.UnsubscribeKey,
            reminder24hSentAt: entity.Reminder24hSentAt,
            xmin: entity.Xmin,
            lastResentAt: entity.LastResentAt);

        // Reconstitute is a pure factory and does not raise events — defensive clear in case
        // base AggregateRoot ctor introduces any (matches GameNightEventRepository pattern).
        invitation.ClearDomainEvents();

        return invitation;
    }
}
