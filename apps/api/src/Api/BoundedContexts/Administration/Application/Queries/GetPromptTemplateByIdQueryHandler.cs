using Api.BoundedContexts.Administration.Application.Queries;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Middleware.Exceptions;
using Api.Models;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Administration.Application.Queries;

/// <summary>
/// Handles retrieval of a single prompt template by ID.
/// </summary>
internal class GetPromptTemplateByIdQueryHandler : IQueryHandler<GetPromptTemplateByIdQuery, PromptTemplateDto?>
{
    private readonly MeepleAiDbContext _dbContext;

    public GetPromptTemplateByIdQueryHandler(MeepleAiDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<PromptTemplateDto?> Handle(
        GetPromptTemplateByIdQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var template = await _dbContext.Set<PromptTemplateEntity>()
            .AsNoTracking()
            .Include(t => t.Versions)
            .Include(t => t.CreatedBy)
            .FirstOrDefaultAsync(t => t.Id == query.TemplateId, cancellationToken).ConfigureAwait(false);

        if (template == null)
        {
            return null;
        }

        if (template.CreatedBy == null)
        {
            throw new NotFoundException("TemplateCreator", query.TemplateId.ToString());
        }

        return new PromptTemplateDto
        {
            Id = template.Id.ToString(),
            Name = template.Name,
            Description = template.Description,
            Category = template.Category,
            CreatedByUserId = template.CreatedByUserId.HasValue ? template.CreatedByUserId.Value.ToString() : null,
            CreatedByEmail = template.CreatedBy != null ? template.CreatedBy.Email : null,
            CreatedAt = template.CreatedAt,
            VersionCount = template.Versions.Count,
            ActiveVersionNumber = template.Versions
                .FirstOrDefault(v => v.IsActive)?.VersionNumber
        };
    }
}
