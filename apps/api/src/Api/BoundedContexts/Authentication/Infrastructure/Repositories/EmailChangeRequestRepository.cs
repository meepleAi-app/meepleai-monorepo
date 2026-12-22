using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Authentication.Infrastructure.Repositories;

/// <summary>
/// #5449: repository of <see cref="EmailChangeRequest"/>, on <c>email_change_requests</c>.
/// </summary>
internal sealed class EmailChangeRequestRepository : RepositoryBase, IEmailChangeRequestRepository
{
    public EmailChangeRequestRepository(MeepleAiDbContext dbContext, IDomainEventCollector eventCollector)
        : base(dbContext, eventCollector) { }

    public async Task AddAsync(EmailChangeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        CollectDomainEvents(request);
        await DbContext.EmailChangeRequests.AddAsync(MapToInfrastructure(request), cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAsync(EmailChangeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        CollectDomainEvents(request);

        // Tracked on purpose (the DbContext default is NoTracking, #1633): EF writes the columns changed below and keeps
        // the original value set on the token.
        var existing = await DbContext.EmailChangeRequests
            .AsTracking()
            .FirstOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"EmailChangeRequest {request.Id} not found");

        // ADR-060: the UPDATE carries WHERE xmin = <the xmin the request was read with>, not the one just loaded, so a
        // write by another request in between fails with DbUpdateConcurrencyException (409) instead of being undone.
        DbContext.Entry(existing).Property(e => e.Xmin).OriginalValue = request.Xmin;

        // Only the outcome changes after creation: the addresses and the tokens are fixed.
        existing.ConfirmedAt = request.ConfirmedAt;
        existing.CancelledAt = request.CancelledAt;
        existing.SupersededAt = request.SupersededAt;
        existing.PreviousEmailVerified = request.PreviousEmailVerified;
        existing.PreviousEmailVerifiedAt = request.PreviousEmailVerifiedAt;
        existing.PreviousVerificationGracePeriodEndsAt = request.PreviousVerificationGracePeriodEndsAt;
        existing.RevertedAt = request.RevertedAt;
    }

    public async Task<EmailChangeRequest?> GetByConfirmTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.EmailChangeRequests
            .FirstOrDefaultAsync(r => r.ConfirmTokenHash == tokenHash, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<EmailChangeRequest?> GetByCancelTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.EmailChangeRequests
            .FirstOrDefaultAsync(r => r.CancelTokenHash == tokenHash, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<IReadOnlyList<EmailChangeRequest>> GetOpenByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var entities = await DbContext.EmailChangeRequests
            .Where(r => r.UserId == userId
                && r.ConfirmedAt == null && r.CancelledAt == null && r.SupersededAt == null)
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return entities.Select(MapToDomain).ToList();
    }

    public async Task<EmailChangeRequest?> GetLatestConfirmedByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var entity = await DbContext.EmailChangeRequests
            .Where(r => r.UserId == userId && r.ConfirmedAt != null)
            .OrderByDescending(r => r.ConfirmedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : MapToDomain(entity);
    }

    public async Task<string?> GetPendingNewEmailAsync(Guid userId, DateTime now, CancellationToken cancellationToken = default)
    {
        return await DbContext.EmailChangeRequests
            .Where(r => r.UserId == userId
                && r.ConfirmedAt == null && r.CancelledAt == null && r.SupersededAt == null
                && r.ExpiresAt > now)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => r.NewEmail)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static EmailChangeRequest MapToDomain(EmailChangeRequestEntity entity)
    {
        var request = EmailChangeRequest.CreateForHydration(entity.Id);
        request.RestoreState(
            entity.UserId,
            entity.CurrentEmail,
            entity.NewEmail,
            entity.ConfirmTokenHash,
            entity.CancelTokenHash,
            entity.CreatedAt,
            entity.ExpiresAt,
            entity.ConfirmedAt,
            entity.CancelledAt,
            entity.SupersededAt,
            entity.PreviousEmailVerified,
            entity.PreviousEmailVerifiedAt,
            entity.PreviousVerificationGracePeriodEndsAt,
            entity.RevertedAt,
            entity.Xmin);
        return request;
    }

    private static EmailChangeRequestEntity MapToInfrastructure(EmailChangeRequest request) => new()
    {
        Id = request.Id,
        UserId = request.UserId,
        CurrentEmail = request.CurrentEmail,
        NewEmail = request.NewEmail,
        ConfirmTokenHash = request.ConfirmTokenHash,
        CancelTokenHash = request.CancelTokenHash,
        CreatedAt = request.CreatedAt,
        ExpiresAt = request.ExpiresAt,
        ConfirmedAt = request.ConfirmedAt,
        CancelledAt = request.CancelledAt,
        SupersededAt = request.SupersededAt,
        PreviousEmailVerified = request.PreviousEmailVerified,
        PreviousEmailVerifiedAt = request.PreviousEmailVerifiedAt,
        PreviousVerificationGracePeriodEndsAt = request.PreviousVerificationGracePeriodEndsAt,
        RevertedAt = request.RevertedAt,
    };
}
