using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Application.Services;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.SharedKernel.Services;
using Microsoft.Extensions.Configuration;

namespace Api.BoundedContexts.GameManagement.Application.Commands.GameNights;

/// <summary>
/// Handles organizer-issued creation of a token-based game-night invitation.
/// Persists the aggregate and synchronously dispatches the invitation email
/// (D1 a — see spec §5).
/// Issue #607 (Wave A.5a): GameNight token-based RSVP backend extension.
/// </summary>
internal sealed class CreateGameNightInvitationByEmailCommandHandler
    : ICommandHandler<CreateGameNightInvitationByEmailCommand, GameNightInvitationDto>
{
    private const string ExpiryDaysConfigKey = "GameNight:InvitationExpiryDays";
    private const int DefaultExpiryDays = 14;

    private readonly IGameNightInvitationRepository _invitationRepository;
    private readonly IGameNightEventRepository _gameNightRepository;
    private readonly GameNightInvitationEmailSender _sender;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IConfiguration _configuration;
    private readonly IPublicBaseUrlProvider _publicBaseUrl;
    private readonly TimeProvider _timeProvider;

    public CreateGameNightInvitationByEmailCommandHandler(
        IGameNightInvitationRepository invitationRepository,
        IGameNightEventRepository gameNightRepository,
        IUserRepository userRepository,
        IGameCoreDataProvider gameCoreData,
        IGameNightEmailService emailService,
        IGameNightGuestEmailOptOutRepository optOutRepository,
        IUnitOfWork unitOfWork,
        IConfiguration configuration,
        IPublicBaseUrlProvider publicBaseUrl,
        TimeProvider timeProvider)
    {
        _invitationRepository = invitationRepository ?? throw new ArgumentNullException(nameof(invitationRepository));
        _gameNightRepository = gameNightRepository ?? throw new ArgumentNullException(nameof(gameNightRepository));
        _sender = new GameNightInvitationEmailSender(userRepository, gameCoreData, emailService, optOutRepository);
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _publicBaseUrl = publicBaseUrl ?? throw new ArgumentNullException(nameof(publicBaseUrl));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<GameNightInvitationDto> Handle(
        CreateGameNightInvitationByEmailCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var gameNight = await _gameNightRepository
            .GetByIdAsync(command.GameNightId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("GameNightEvent", command.GameNightId.ToString());

        if (gameNight.OrganizerId != command.OrganizerUserId)
        {
            throw new AccessDeniedException(
                "Only the organizer can issue invitations for this game night");
        }

        // The same form the opt-out list keeps (#4846): «Marco <marco@x.com>» is the address marco@x.com.
        var normalizedEmail = GameNightGuestEmailOptOut.Normalize(command.Email);

        var alreadyInvited = await _invitationRepository
            .ExistsPendingByEmailAsync(command.GameNightId, normalizedEmail, cancellationToken)
            .ConfigureAwait(false);

        if (alreadyInvited && !command.ResendIfPending)
        {
            throw new ConflictException(
                $"A pending invitation already exists for {normalizedEmail} on this game night.");
        }

        // #4774: both paths below end by writing a link, so the address is resolved before either touches the
        // repository: with none configured (a deployed host) the call fails here, not after an invitation has
        // been saved that no e-mail will ever announce. The refusals above do not need it and keep their answer.
        var baseUrl = _publicBaseUrl.GetBaseUrl();

        if (alreadyInvited)
        {
            // #4692: the same creation sent again. The invitation was saved by the earlier attempt, whose
            // email may not have gone out; the guest gets the same invitation (same token) once more,
            // never none.
            var existing = (await _invitationRepository
                    .GetByGameNightIdAsync(command.GameNightId, cancellationToken)
                    .ConfigureAwait(false))
                .FirstOrDefault(i => i.Status == GameNightInvitationStatus.Pending
                    && string.Equals(i.Email, normalizedEmail, StringComparison.Ordinal))
                // Answered or cancelled between the two reads: it is no longer pending, so it is what the
                // plain path reports for a pending one. ("Pending" is the stored status only: nothing
                // moves an invitation to expired on its own, so a past ExpiresAt does not end up here.)
                ?? throw new ConflictException(
                    $"A pending invitation already exists for {normalizedEmail} on this game night.");

            await _sender.SendAsync(gameNight, existing, baseUrl, cancellationToken).ConfigureAwait(false);
            return ToDto(existing);
        }

        var utcNow = _timeProvider.GetUtcNow();
        var expiryDays = _configuration.GetValue<int?>(ExpiryDaysConfigKey) ?? DefaultExpiryDays;
        var expiresAt = utcNow.AddDays(expiryDays);

        var invitation = GameNightInvitation.Create(
            gameNightId: command.GameNightId,
            email: normalizedEmail,
            expiresAt: expiresAt,
            createdBy: command.OrganizerUserId,
            utcNow: utcNow);

        await _invitationRepository.AddAsync(invitation, cancellationToken).ConfigureAwait(false);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // D1 a: emit invitation email synchronously after persistence so guests
        // receive the token-bearing accept/decline links.
        await _sender.SendAsync(gameNight, invitation, baseUrl, cancellationToken).ConfigureAwait(false);

        return ToDto(invitation);
    }

    private static GameNightInvitationDto ToDto(GameNightInvitation invitation) => new(
        Id: invitation.Id,
        GameNightId: invitation.GameNightId,
        Email: invitation.Email,
        Status: invitation.Status.ToString(),
        ExpiresAt: invitation.ExpiresAt,
        RespondedAt: invitation.RespondedAt,
        RespondedByUserId: invitation.RespondedByUserId,
        CreatedAt: invitation.CreatedAt,
        CreatedBy: invitation.CreatedBy);
}
