using Api.BoundedContexts.Authentication.Domain.Entities;

namespace Api.BoundedContexts.Authentication.Domain.Repositories;

/// <summary>
/// #5449: the requests to change the address of an account, waiting for the confirmation link.
/// </summary>
internal interface IEmailChangeRequestRepository
{
    Task AddAsync(EmailChangeRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the outcome of the request. Optimistic on <c>xmin</c> (ADR-060): if the row changed since the request was
    /// read, the save throws <c>DbUpdateConcurrencyException</c>.
    /// </summary>
    Task UpdateAsync(EmailChangeRequest request, CancellationToken cancellationToken = default);

    /// <summary>The request whose confirmation link carries this token hash, in any state.</summary>
    Task<EmailChangeRequest?> GetByConfirmTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>The request whose cancellation link carries this token hash, in any state.</summary>
    Task<EmailChangeRequest?> GetByCancelTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default);

    /// <summary>The user's requests that are neither confirmed, cancelled nor superseded, expired ones included.</summary>
    Task<IReadOnlyList<EmailChangeRequest>> GetOpenByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>The user's request confirmed last, reverted or not; null if none was ever confirmed.</summary>
    Task<EmailChangeRequest?> GetLatestConfirmedByUserIdAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>The address of the user's request that can still be confirmed at <paramref name="now"/>, if any.</summary>
    Task<string?> GetPendingNewEmailAsync(Guid userId, DateTime now, CancellationToken cancellationToken = default);
}
