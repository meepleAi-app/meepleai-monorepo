using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.Models;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Administration.Application.Queries;

internal class GetPromptVersionHistoryQueryHandler : IQueryHandler<GetPromptVersionHistoryQuery, PromptVersionHistoryResponse>
{
    private readonly MeepleAiDbContext _db;

    public GetPromptVersionHistoryQueryHandler(MeepleAiDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<PromptVersionHistoryResponse> Handle(GetPromptVersionHistoryQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Guid.TryParse(request.TemplateId, out var templateGuid))
        {
            throw new ArgumentException($"Invalid template ID: {request.TemplateId}", nameof(request));
        }

        var template = await _db.PromptTemplates
            .AsNoTracking()
            .Include(t => t.CreatedBy)
            .FirstOrDefaultAsync(t => t.Id == templateGuid, cancellationToken).ConfigureAwait(false);

        if (template == null)
        {
            throw new NotFoundException("Template", request.TemplateId);
        }

        var versions = await _db.PromptVersions
            .AsNoTracking()
            .Include(v => v.CreatedBy)
            .Include(v => v.Template)
            .Where(v => v.TemplateId == templateGuid)
            .OrderByDescending(v => v.VersionNumber)
            .Select(v => new PromptVersionDto
            {
                Id = v.Id.ToString(),
                TemplateId = v.TemplateId.ToString(),
                TemplateName = v.Template.Name,
                VersionNumber = v.VersionNumber,
                Content = v.Content,
                ChangeNotes = v.ChangeNotes,
                IsActive = v.IsActive,
                CreatedAt = v.CreatedAt,
                CreatedByUserId = v.CreatedByUserId.HasValue ? v.CreatedByUserId.Value.ToString() : null,
                CreatedByEmail = v.CreatedBy != null ? v.CreatedBy.Email : null,
                ActivatedAt = v.ActivatedAt,
                ActivatedByUserId = v.ActivatedByUserId.HasValue ? v.ActivatedByUserId.Value.ToString() : null,
                ActivationReason = v.ActivationReason
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return new PromptVersionHistoryResponse
        {
            Template = new PromptTemplateDto
            {
                Id = template.Id.ToString(),
                Name = template.Name,
                Description = template.Description,
                Category = template.Category,
                CreatedByUserId = template.CreatedByUserId.HasValue ? template.CreatedByUserId.Value.ToString() : null,
                CreatedByEmail = template.CreatedBy != null ? template.CreatedBy.Email : null,
                CreatedAt = template.CreatedAt,
                VersionCount = versions.Count,
                ActiveVersionNumber = versions.FirstOrDefault(v => v.IsActive)?.VersionNumber
            },
            Versions = versions,
            TotalCount = versions.Count
        };
    }
}
