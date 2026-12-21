using Api.BoundedContexts.GameManagement.Application.DTOs.PlayRecords;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.Services.Pdf;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Validation;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.GameManagement.Application.Queries.PlayRecords;

/// <summary>
/// Handles public (anonymous) retrieval of a play record by its share token.
/// No user identity check — possessing the token IS the authorization.
/// Delegates DTO mapping (photo presigning, outcome computation, scoring-config deserialization)
/// to <see cref="PlayRecordDtoMapper"/>, shared with <see cref="GetPlayRecordQueryHandler"/>.
/// Issue #2437-2. Player names go through <see cref="PlayerDisplayNames.ForPublicSeat(string?, Guid?, IReadOnlyDictionary{Guid, PlayerDisplayNames.LinkedAccount}, string)"/>
/// here, not in the shared mapper, which the authenticated route also uses (#5323, #5338).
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

        // #5323, #5338: the token is the only credential of this page. A player linked to an account is named by the
        // account's profile, not by the name on the seat: whoever seated the player — the creator of the record, or the
        // host of the live game it was closed from — linked any account and wrote any name, and judged against the
        // account's address that name made this page an oracle on the part before the «@». A guest (or a deleted user,
        // whose UserId is set to null) keeps its own name, judged by shape. Nobody leaves the record: scores and winners
        // key on the player's id, not on the name.
        var accounts = await LinkedAccounts
            .ReadAsync(_context, dto.Players.Select(p => p.UserId), cancellationToken)
            .ConfigureAwait(false);

        return dto with
        {
            Players = dto.Players
                .Select(p => p with
                {
                    DisplayName = PlayerDisplayNames.ForPublicSeat(
                        p.DisplayName, p.UserId, accounts, PlayerDisplayNames.Player),
                })
                .ToList(),
        };
    }
}
