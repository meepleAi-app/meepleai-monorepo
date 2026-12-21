using Api.BoundedContexts.Administration.Domain.Entities;
using Api.BoundedContexts.Administration.Domain.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.Entities.Administration;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Administration.Infrastructure.Persistence;

/// <summary>
/// Repository of the contact form messages (#5266). <see cref="AddAsync"/> collects the
/// <c>ContactMessageReceivedEvent</c>: without it the admins' notification handler is never reached.
/// </summary>
internal sealed class ContactMessageRepository : RepositoryBase, IContactMessageRepository
{
    public ContactMessageRepository(MeepleAiDbContext dbContext, IDomainEventCollector eventCollector)
        : base(dbContext, eventCollector)
    {
    }

    public async Task AddAsync(ContactMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        CollectDomainEvents(message);
        await DbContext.ContactMessages.AddAsync(
            new ContactMessageEntity
            {
                Id = message.Id,
                Name = message.Name,
                Email = message.Email,
                Subject = message.Subject,
                Message = message.Message,
                ReceivedAt = message.ReceivedAt,
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ContactMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await DbContext.ContactMessages
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == id, cancellationToken)
            .ConfigureAwait(false);

        return row is null
            ? null
            : ContactMessage.Hydrate(row.Id, row.Name, row.Email, row.Subject, row.Message, row.ReceivedAt);
    }
}
