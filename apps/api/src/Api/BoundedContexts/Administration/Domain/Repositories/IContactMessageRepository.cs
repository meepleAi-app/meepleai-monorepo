using Api.BoundedContexts.Administration.Domain.Entities;

namespace Api.BoundedContexts.Administration.Domain.Repositories;

/// <summary>
/// The messages of the contact form (#5266). The admin list and the retention job read the table
/// directly; this repository is the write side and the read of one message.
/// </summary>
internal interface IContactMessageRepository
{
    Task AddAsync(ContactMessage message, CancellationToken cancellationToken = default);

    Task<ContactMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
}
