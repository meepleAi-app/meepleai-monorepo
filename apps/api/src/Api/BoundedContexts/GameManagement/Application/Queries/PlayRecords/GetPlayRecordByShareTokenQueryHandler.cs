using Api.BoundedContexts.GameManagement.Application.DTOs.PlayRecords;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Validation;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.PlayRecords;

/// <summary>
/// Handles public (anonymous) retrieval of a play record by its share token.
/// No user identity check — possessing the token IS the authorization.
/// Delegates DTO mapping (photo presigning, outcome computation, scoring-config deserialization)
/// to <see cref="PlayRecordDtoMapper"/>, shared with <see cref="GetPlayRecordQueryHandler"/>.
/// Issue #2437-2. Player names go through <see cref="PlayerDisplayNames.ForPublic"/> here, not in the shared
/// mapper, which the authenticated route also uses (#5323).
/// </summary>
internal class GetPlayRecordByShareTokenQueryHandler : IQueryHandler<GetPlayRecordByShareTokenQuery, PlayRecordDto>
{
    private readonly MeepleAiDbContext _context;
    private readonly IBlobStorageService _blobStorage;

    public GetPlayRecordByShareTokenQueryHandler(MeepleAiDbContext context, IBlobStorageService blobStorage)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _blobStorage = blobStorage ?? throw new ArgumentNullException(nameof(blobStorage));
    }

    public async Task<PlayRecordDto> Handle(GetPlayRecordByShareTokenQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var entity = await _context.PlayRecords
            .AsNoTracking()
            .Include(r => r.Players)
                .ThenInclude(p => p.Scores)
            .Include(r => r.Photos)
            .FirstOrDefaultAsync(r => r.ShareToken == query.ShareToken && r.IsShared, cancellationToken)
            .ConfigureAwait(false);

        if (entity == null)
            throw new NotFoundException("PlayRecord", query.ShareToken);

        var dto = await PlayRecordDtoMapper.MapAsync(
            entity, _blobStorage, PlayRecordPhotoUrlResolver.DefaultExpirySeconds, cancellationToken)
            .ConfigureAwait(false);

        // #5323: the token is the only credential of this page. A player's name is a snapshot: a game closed from a
        // live session copies seats written through ForOthers, which keep the part of the address before the «@» that
        // an accepted invitation stores as the name; one added by hand is the name as typed, which can be the address.
        // Judge it with ForPublic against the linked user's address; a guest (or a deleted user, whose UserId is set
        // to null) by shape. Nobody leaves the record: scores and winners key on the player's id, not on the name.
        var linkedEmails = await ReadLinkedEmailsAsync(dto.Players, cancellationToken).ConfigureAwait(false);

        return dto with
        {
            Players = dto.Players
                .Select(p => p with { DisplayName = PublicName(p, linkedEmails) })
                .ToList(),
        };
    }

    /// <summary>
    /// The player's name as an anonymous visitor may see it. A linked id without a users row (a read racing the
    /// deletion of the user, since <c>record_players.UserId</c> is ON DELETE SET NULL) has nothing to compare with, so
    /// it stays neutral, as on the live session's public lobby.
    /// </summary>
    private static string PublicName(SessionPlayerDto player, IReadOnlyDictionary<Guid, string> linkedEmails)
    {
        if (player.UserId is not { } userId)
            return PlayerDisplayNames.ForPublic(player.DisplayName, email: null, PlayerDisplayNames.Player);

        return linkedEmails.TryGetValue(userId, out var email)
            ? PlayerDisplayNames.ForPublic(player.DisplayName, email, PlayerDisplayNames.Player)
            : PlayerDisplayNames.Player;
    }

    /// <summary>The addresses of the users the players are linked to, by user id, in one query.</summary>
    private async Task<Dictionary<Guid, string>> ReadLinkedEmailsAsync(
        IReadOnlyCollection<SessionPlayerDto> players, CancellationToken cancellationToken)
    {
        var userIds = players
            .Where(p => p.UserId.HasValue)
            .Select(p => p.UserId!.Value)
            .Distinct()
            .ToList();
        if (userIds.Count == 0)
            return new Dictionary<Guid, string>();

        return await _context.Users
            .AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Email, cancellationToken)
            .ConfigureAwait(false);
    }
}
