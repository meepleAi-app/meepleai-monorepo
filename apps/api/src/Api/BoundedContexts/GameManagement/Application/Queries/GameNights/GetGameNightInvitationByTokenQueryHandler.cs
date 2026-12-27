using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.SharedKernel.Application;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.Validation;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.Extensions.Caching.Hybrid;

namespace Api.BoundedContexts.GameManagement.Application.Queries.GameNights;

/// <summary>
/// Handles the public, token-addressable invitation lookup. Cached at the
/// L1 process / L2 distributed level via <see cref="HybridCache"/> with the
/// per-token tag so the responded-event handler can invalidate after a
/// guest RSVPs (perf gates: cold p95 &lt; 100ms / warm &lt; 30ms — spec §6).
/// Issue #607 (Wave A.5a): GameNight token-based RSVP backend extension.
/// </summary>
internal sealed class GetGameNightInvitationByTokenQueryHandler
    : IQueryHandler<GetGameNightInvitationByTokenQuery, PublicGameNightInvitationDto?>
{
    /// <summary>
    /// Cache tag template: callers (event handlers) build the same string
    /// to invalidate a single invitation without touching the rest of the
    /// namespace. <c>game-night-invitation:{token}</c>.
    /// </summary>
    public const string CacheTagPrefix = "game-night-invitation:";

    /// <summary>The host's name when there is none fit to show: the literal of the invitation e-mails.</summary>
    private const string HostFallback = "A friend";

    private static readonly HybridCacheEntryOptions CacheOptions = new()
    {
        LocalCacheExpiration = TimeSpan.FromSeconds(60),
        Expiration = TimeSpan.FromSeconds(60),
    };

    private readonly IGameNightInvitationRepository _invitationRepository;
    private readonly IGameNightEventRepository _gameNightRepository;
    private readonly IUserRepository _userRepository;
    private readonly IGameCoreDataProvider _gameCoreData;
    private readonly HybridCache _cache;
    private readonly TimeProvider _timeProvider;

    public GetGameNightInvitationByTokenQueryHandler(
        IGameNightInvitationRepository invitationRepository,
        IGameNightEventRepository gameNightRepository,
        IUserRepository userRepository,
        IGameCoreDataProvider gameCoreData,
        HybridCache cache,
        TimeProvider timeProvider)
    {
        _invitationRepository = invitationRepository ?? throw new ArgumentNullException(nameof(invitationRepository));
        _gameNightRepository = gameNightRepository ?? throw new ArgumentNullException(nameof(gameNightRepository));
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _gameCoreData = gameCoreData ?? throw new ArgumentNullException(nameof(gameCoreData));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<PublicGameNightInvitationDto?> Handle(
        GetGameNightInvitationByTokenQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var cacheKey = CacheTagPrefix + query.Token;

        return await _cache.GetOrCreateAsync<PublicGameNightInvitationDto?>(
            cacheKey,
            async ct => await BuildDtoAsync(query.Token, ct).ConfigureAwait(false),
            CacheOptions,
            tags: new[] { cacheKey },
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<PublicGameNightInvitationDto?> BuildDtoAsync(
        string token,
        CancellationToken cancellationToken)
    {
        var invitation = await _invitationRepository
            .GetByTokenAsync(token, cancellationToken)
            .ConfigureAwait(false);

        if (invitation is null)
        {
            return null;
        }

        var gameNight = await _gameNightRepository
            .GetByIdAsync(invitation.GameNightId, cancellationToken)
            .ConfigureAwait(false);

        if (gameNight is null)
        {
            return null;
        }

        // #5515: a night without an organizer (a deleted account): the page names the host with the fallback.
        var organizer = gameNight.OrganizerId is { } organizerId
            ? await _userRepository.GetByIdAsync(organizerId, cancellationToken).ConfigureAwait(false)
            : null;

        // #5323: the token is the only credential of this page, so anyone holding it reads the host's name. It is
        // neither the organizer's address nor the part of it before the «@», which an accepted invitation stores as
        // the name. Email.Value, not the implicit conversion: it throws on null.
        var hostDisplayName = PlayerDisplayNames.ForPublic(organizer?.DisplayName, organizer?.Email.Value, HostFallback);

        // #4745, #4856: a link that is no longer alive says so and nothing else. The cutoff is read with the same
        // rule the respond endpoint applies (`IsExpired`), so the page is never more generous than the answer.
        var nightCancelled = gameNight.Status == GameNightStatus.Cancelled;
        var utcNow = _timeProvider.GetUtcNow();
        var effectiveStatus = invitation.IsExpired(utcNow) ? GameNightInvitationStatus.Expired : invitation.Status;
        var isDead = nightCancelled
            || effectiveStatus is GameNightInvitationStatus.Cancelled or GameNightInvitationStatus.Expired;

        if (isDead)
        {
            return BuildDeadLinkDto(invitation, effectiveStatus, hostDisplayName, nightCancelled);
        }

        Guid? primaryGameId = gameNight.GameIds.Count > 0 ? gameNight.GameIds[0] : null;
        string? primaryGameName = null;
        string? primaryGameImageUrl = null;

        if (primaryGameId.HasValue)
        {
            var primaryGame = await _gameCoreData
                .GetCoreDataAsync(GameRef.Shared(primaryGameId.Value), cancellationToken)
                .ConfigureAwait(false);

            if (primaryGame is not null)
            {
                primaryGameName = primaryGame.Title;
                primaryGameImageUrl = primaryGame.ImageUrl;
            }
        }

        var acceptedInvitations = await _invitationRepository
            .CountAcceptedByGameNightIdAsync(invitation.GameNightId, cancellationToken)
            .ConfigureAwait(false);

        // AcceptedSoFar = organizer (always counted as attending) + registered members who accepted
        // + guests who accepted by email. #4706: the members used to be left out, so this page and
        // the organizer's view counted different sets.
        var acceptedSoFar = 1 + gameNight.AcceptedCount + acceptedInvitations;

        return new PublicGameNightInvitationDto(
            Token: invitation.Token,
            Status: invitation.Status.ToString(),
            ExpiresAt: invitation.ExpiresAt,
            RespondedAt: invitation.RespondedAt,
            // #5515: no host when the organizer deleted their account — the empty id the dead link already sends for
            // «no host to show»; the page only tints the host card with it.
            HostUserId: gameNight.OrganizerId ?? Guid.Empty,
            HostDisplayName: hostDisplayName,
            HostAvatarUrl: organizer?.AvatarUrl,
            HostWelcomeMessage: null,
            GameNightId: gameNight.Id,
            Title: gameNight.Title,
            ScheduledAt: gameNight.ScheduledAt,
            Location: gameNight.Location,
            DurationMinutes: null,
            ExpectedPlayers: gameNight.MaxPlayers ?? 0,
            AcceptedSoFar: acceptedSoFar,
            PrimaryGameId: primaryGameId,
            PrimaryGameName: primaryGameName,
            PrimaryGameImageUrl: primaryGameImageUrl,
            AlreadyRespondedAs: MapAlreadyRespondedAs(invitation.Status),
            RespondedByName: invitation.RespondedByName);
    }

    /// <summary>
    /// What a link that is no longer alive is allowed to show (see the remarks of the DTO): the state, the
    /// invitation's own expiry and the host's name. Everything that describes the night is empty.
    /// </summary>
    private static PublicGameNightInvitationDto BuildDeadLinkDto(
        GameNightInvitation invitation,
        GameNightInvitationStatus effectiveStatus,
        string hostDisplayName,
        bool nightCancelled) =>
        new(
            Token: invitation.Token,
            Status: effectiveStatus.ToString(),
            ExpiresAt: invitation.ExpiresAt,
            RespondedAt: null,
            HostUserId: Guid.Empty,
            HostDisplayName: hostDisplayName,
            HostAvatarUrl: null,
            HostWelcomeMessage: null,
            GameNightId: Guid.Empty,
            Title: string.Empty,
            ScheduledAt: default,
            Location: null,
            DurationMinutes: null,
            ExpectedPlayers: 0,
            AcceptedSoFar: 0,
            PrimaryGameId: null,
            PrimaryGameName: null,
            PrimaryGameImageUrl: null,
            AlreadyRespondedAs: null,
            RespondedByName: null,
            NightCancelled: nightCancelled);

    private static string? MapAlreadyRespondedAs(GameNightInvitationStatus status) => status switch
    {
        GameNightInvitationStatus.Accepted => "Accepted",
        GameNightInvitationStatus.Declined => "Declined",
        _ => null,
    };
}
