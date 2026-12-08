using Api.Infrastructure;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Administration.Application.Queries.Contact;

/// <summary>A message of the contact form, as the admin list shows it (#5266).</summary>
/// <param name="Id">The message id.</param>
/// <param name="Name">The sender's name.</param>
/// <param name="Email">The sender's address.</param>
/// <param name="Subject">The key of the form's drop-down; the frontend translates it.</param>
/// <param name="Message">The text, as the sender wrote it.</param>
/// <param name="ReceivedAt">When the form received it, UTC.</param>
public record ContactMessageDto(
    Guid Id,
    string Name,
    string Email,
    string Subject,
    string Message,
    DateTime ReceivedAt);

public record GetContactMessagesResponse(
    IReadOnlyList<ContactMessageDto> Items,
    int TotalCount,
    int Page,
    int PageSize);

/// <summary>The contact form messages, most recent first, one page at a time (#5266).</summary>
internal record GetContactMessagesQuery(int Page = 1, int PageSize = 20) : IQuery<GetContactMessagesResponse>;

internal sealed class GetContactMessagesQueryHandler : IQueryHandler<GetContactMessagesQuery, GetContactMessagesResponse>
{
    private const int MaxPageSize = 100;

    private readonly MeepleAiDbContext _db;

    public GetContactMessagesQueryHandler(MeepleAiDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<GetContactMessagesResponse> Handle(GetContactMessagesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Clamped so (page - 1) * pageSize cannot overflow into a negative Skip.
        var page = Math.Clamp(request.Page, 1, int.MaxValue / MaxPageSize);
        var pageSize = Math.Clamp(request.PageSize, 1, MaxPageSize);

        var total = await _db.ContactMessages.CountAsync(cancellationToken).ConfigureAwait(false);
        var items = await _db.ContactMessages
            .AsNoTracking()
            .OrderByDescending(m => m.ReceivedAt)
            .ThenBy(m => m.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(m => new ContactMessageDto(m.Id, m.Name, m.Email, m.Subject, m.Message, m.ReceivedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new GetContactMessagesResponse(items, total, page, pageSize);
    }
}
