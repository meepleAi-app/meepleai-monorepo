using Api.BoundedContexts.Authentication.Application.DTOs;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Infrastructure.Persistence;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.Authentication.Application.Queries;

/// <summary>
/// Handles retrieval of user profile information.
/// Returns UserProfileDto with complete profile data.
/// </summary>
internal class GetUserProfileQueryHandler : IQueryHandler<GetUserProfileQuery, UserProfileDto?>
{
    private readonly IUserRepository _userRepository;
    private readonly IEmailChangeRequestRepository _emailChangeRequests;
    private readonly TimeProvider _timeProvider;

    public GetUserProfileQueryHandler(
        IUserRepository userRepository,
        IEmailChangeRequestRepository emailChangeRequests,
        TimeProvider timeProvider)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _emailChangeRequests = emailChangeRequests ?? throw new ArgumentNullException(nameof(emailChangeRequests));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<UserProfileDto?> Handle(GetUserProfileQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var user = await _userRepository.GetByIdAsync(query.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return null;
        }

        // #5449: the address of a change that can still be confirmed, so the profile can say what is waiting.
        var pendingEmail = await _emailChangeRequests
            .GetPendingNewEmailAsync(user.Id, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken)
            .ConfigureAwait(false);

        return MapToUserProfileDto(user, pendingEmail);
    }

    private static UserProfileDto MapToUserProfileDto(User user, string? pendingEmail)
    {
        return new UserProfileDto(
            Id: user.Id,
            Email: user.Email.Value,
            DisplayName: user.DisplayName,
            Role: user.Role.Value,
            CreatedAt: user.CreatedAt,
            IsTwoFactorEnabled: user.IsTwoFactorEnabled,
            TwoFactorEnabledAt: user.TwoFactorEnabledAt,
            Language: user.Language,
            Theme: user.Theme,
            EmailNotifications: user.EmailNotifications,
            DataRetentionDays: user.DataRetentionDays,
            ShowProfile: user.ShowProfile,
            ShowActivity: user.ShowActivity,
            ShowLibrary: user.ShowLibrary,
            HasPassword: user.PasswordHash is not null,
            PendingEmail: pendingEmail,
            FindableByName: user.FindableByName
        );
    }
}
