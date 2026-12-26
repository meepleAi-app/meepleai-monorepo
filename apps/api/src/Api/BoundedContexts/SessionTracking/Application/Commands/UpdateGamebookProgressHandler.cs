using System.Globalization;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.Middleware.Exceptions;
using MediatR;

namespace Api.BoundedContexts.SessionTracking.Application.Commands;

public class UpdateGamebookProgressHandler : IRequestHandler<UpdateGamebookProgressCommand, GamebookCampaignDto>
{
    private readonly IGamebookCampaignSessionRepository _campaigns;
    private readonly ISessionBookProgressRepository _progress;
    private readonly IGameBookRepository _books;

    public UpdateGamebookProgressHandler(
        IGamebookCampaignSessionRepository campaigns,
        ISessionBookProgressRepository progress,
        IGameBookRepository books)
    {
        ArgumentNullException.ThrowIfNull(campaigns);
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(books);
        _campaigns = campaigns;
        _progress = progress;
        _books = books;
    }

    public async Task<GamebookCampaignDto> Handle(UpdateGamebookProgressCommand cmd, CancellationToken cancellationToken)
    {
        var session = await _campaigns.GetByIdAsync(cmd.CampaignId, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException($"Campaign {cmd.CampaignId} not found");

        if (session.OwnerUserId != cmd.CallerUserId)
            throw new ForbiddenException("Only owner can update progress");

        // #5515, gruppo I: il libro arriva dal client, e il progresso ha una chiave verso game_books. Un id che non è un
        // libro farebbe fallire il salvataggio con 23503, cioè un 500.
        if (!await _books.ExistsAsync(cmd.GameBookId, cancellationToken).ConfigureAwait(false))
            throw new NotFoundException("GameBook", cmd.GameBookId.ToString());

        // SessionBookProgress.LastLocation semantic: paragraphs are stored as "§N".
        var location = string.Create(
            CultureInfo.InvariantCulture,
            $"§{cmd.CurrentParagraph}");

        var existing = await _progress
            .GetByCampaignAndBookAsync(cmd.CampaignId, cmd.GameBookId, cancellationToken)
            .ConfigureAwait(false);

        SessionBookProgress progressRow;
        if (existing is null)
        {
            progressRow = SessionBookProgress.Create(cmd.CampaignId, cmd.GameBookId, location);
            await _progress.AddAsync(progressRow, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            existing.UpdateLocation(location);
            await _progress.UpdateAsync(existing, cancellationToken).ConfigureAwait(false);
            progressRow = existing;
        }

        // Touch the parent session so UpdatedAt reflects user activity. The shared
        // DbContext is flushed via the campaign repo's SaveChangesAsync (which also
        // persists the staged SessionBookProgress changes — unit-of-work pattern).
        session.Touch(cmd.CallerUserId);
        await _campaigns.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return CreateGamebookCampaignHandler.MapToDto(session, progressRow);
    }
}
