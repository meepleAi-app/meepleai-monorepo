using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent;
using Api.SharedKernel.Application;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Domain.ValueObjects;

namespace Api.BoundedContexts.GameManagement.Application.Services;

/// <summary>
/// Writes the invitation email of one invitation sent by email: the accept and decline links of its token, the
/// opt-out link, the organizer's language and the night's time zone. Used when the invitation is created (#607) and
/// when the organizer sends it again (#4706), so both write the same message.
/// </summary>
/// <remarks>
/// A plain class built by its callers from the services they already receive, not a DI registration: the
/// handlers keep their constructors, and the tests that build them keep compiling.
/// </remarks>
internal sealed class GameNightInvitationEmailSender
{
    private readonly IUserRepository _users;
    private readonly IGameCoreDataProvider _games;
    private readonly IGameNightEmailService _email;
    private readonly IGameNightGuestEmailOptOutRepository _optOuts;

    public GameNightInvitationEmailSender(
        IUserRepository users,
        IGameCoreDataProvider games,
        IGameNightEmailService email,
        IGameNightGuestEmailOptOutRepository optOuts)
    {
        _users = users ?? throw new ArgumentNullException(nameof(users));
        _games = games ?? throw new ArgumentNullException(nameof(games));
        _email = email ?? throw new ArgumentNullException(nameof(email));
        _optOuts = optOuts ?? throw new ArgumentNullException(nameof(optOuts));
    }

    public async Task SendAsync(
        GameNightEvent gameNight,
        GameNightInvitation invitation,
        string baseUrl,
        CancellationToken cancellationToken)
    {
        // #4846: an address that asked to stop is not written to. The invitation is still recorded and the
        // organizer's answer is the same as for anyone, so the answer does not tell who opted out.
        if (await _optOuts.ExistsAsync(invitation.Email, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        // #5515: a night without an organizer (a deleted account) has nobody to name.
        var organizer = gameNight.OrganizerId is { } organizerId
            ? await _users.GetByIdAsync(organizerId, cancellationToken).ConfigureAwait(false)
            : null;

        var organizerName = organizer?.DisplayName ?? "A friend";

        var gameNames = new List<string>(capacity: gameNight.GameIds.Count);
        foreach (var gameId in gameNight.GameIds)
        {
            var game = await _games.GetCoreDataAsync(GameRef.Shared(gameId), cancellationToken).ConfigureAwait(false);
            if (game is not null)
            {
                gameNames.Add(game.Title);
            }
        }

        var rsvpAcceptUrl = $"{baseUrl}/invites/{invitation.Token}?action=accept";
        var rsvpDeclineUrl = $"{baseUrl}/invites/{invitation.Token}?action=decline";
        // A row written by an instance that predates the column has none; it fails here, as a state defect,
        // rather than as an «invalid argument» from the link builder.
        var unsubscribeKey = invitation.UnsubscribeKey
            ?? throw new InvalidOperationException(
                $"Invitation {invitation.Id} has no unsubscribe key: an email to its guest cannot carry the opt-out link.");
        var unsubscribeUrl = GameNightGuestLinks.Unsubscribe(baseUrl, unsubscribeKey);

        // #4754: the email speaks the organizer's language (the guest is an address, not an account: their own
        // language is not known) and writes the time on the night's zone.
        var locale = new GameNightEmailLocale(organizer?.Language, gameNight.TimeZoneId);

        await _email.SendGameNightInvitationEmailAsync(
            toEmail: invitation.Email,
            organizerName: organizerName,
            title: gameNight.Title,
            scheduledAt: gameNight.ScheduledAt,
            location: gameNight.Location,
            gameNames: gameNames,
            rsvpAcceptUrl: rsvpAcceptUrl,
            rsvpDeclineUrl: rsvpDeclineUrl,
            unsubscribeUrl: unsubscribeUrl,
            locale: locale,
            ct: cancellationToken).ConfigureAwait(false);
    }
}
