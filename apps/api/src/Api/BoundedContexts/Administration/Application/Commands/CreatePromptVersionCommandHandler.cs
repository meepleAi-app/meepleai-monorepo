using Api.BoundedContexts.Administration.Application.Commands;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Middleware.Exceptions;
using Api.Models;
using Api.SharedKernel.Application.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.Administration.Application.Commands;

/// <summary>
/// Handles creation of a new version for an existing prompt template.
/// </summary>
internal class CreatePromptVersionCommandHandler : ICommandHandler<CreatePromptVersionCommand, PromptVersionDto>
{
    private readonly MeepleAiDbContext _dbContext;
    private readonly TimeProvider _timeProvider;

    public CreatePromptVersionCommandHandler(
        MeepleAiDbContext dbContext,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<PromptVersionDto> Handle(
        CreatePromptVersionCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        // Load template with versions
        var template = await _dbContext.Set<PromptTemplateEntity>()
            .Include(t => t.Versions)
            .Include(t => t.CreatedBy)
            // #3866: tracked on purpose — the mutation below only reaches the DB on a tracked entity (production defaults to NoTracking, PERF-06).
            .AsTracking()
            .FirstOrDefaultAsync(t => t.Id == command.TemplateId, cancellationToken).ConfigureAwait(false);

        if (template == null)
        {
            throw new NotFoundException("Template", command.TemplateId.ToString());
        }

        // Load user for navigation property
        var user = await _dbContext.Set<UserEntity>().FindAsync([command.CreatedByUserId], cancellationToken).ConfigureAwait(false);
        if (user == null)
        {
            throw new NotFoundException("User", command.CreatedByUserId.ToString());
        }

        // Calculate next version number
        var nextVersionNumber = template.Versions.Count > 0
            ? template.Versions.Max(v => v.VersionNumber) + 1
            : 1;

        // Create version
        var version = new PromptVersionEntity
        {
            Id = Guid.NewGuid(),
            TemplateId = command.TemplateId,
            VersionNumber = nextVersionNumber,
            Content = command.Content,
            IsActive = false, // New versions are inactive by default
            CreatedByUserId = command.CreatedByUserId,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
            Metadata = command.Metadata,
            Template = template,
            CreatedBy = user
        };

        _dbContext.Set<PromptVersionEntity>().Add(version);
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new PromptVersionDto
        {
            Id = version.Id.ToString(),
            TemplateId = version.TemplateId.ToString(),
            VersionNumber = version.VersionNumber,
            Content = version.Content,
            IsActive = version.IsActive,
            CreatedByUserId = version.CreatedByUserId.HasValue ? version.CreatedByUserId.Value.ToString() : null,
            CreatedByEmail = user.Email,
            CreatedAt = version.CreatedAt,
            Metadata = version.Metadata
        };
    }
}
