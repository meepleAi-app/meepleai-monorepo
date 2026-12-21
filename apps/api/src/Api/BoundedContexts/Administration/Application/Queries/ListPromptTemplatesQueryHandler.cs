using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Models;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Administration.Application.Queries;

internal class ListPromptTemplatesQueryHandler : IQueryHandler<ListPromptTemplatesQuery, PromptTemplateListResponse>
{
    private readonly MeepleAiDbContext _db;

    public ListPromptTemplatesQueryHandler(MeepleAiDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<PromptTemplateListResponse> Handle(ListPromptTemplatesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var query = _db.PromptTemplates
            .AsNoTracking()
            .Include(t => t.CreatedBy)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(request.Category))
        {
            query = query.Where(t => t.Category == request.Category);
        }

        var templates = await query
            .OrderBy(t => t.Name)
            .Select(t => new PromptTemplateDto
            {
                Id = t.Id.ToString(),
                Name = t.Name,
                Description = t.Description,
                Category = t.Category,
                CreatedAt = t.CreatedAt,
                CreatedByUserId = t.CreatedByUserId.HasValue ? t.CreatedByUserId.Value.ToString() : null,
                CreatedByEmail = t.CreatedBy != null ? t.CreatedBy.Email : null
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return new PromptTemplateListResponse { Templates = templates };
    }
}
