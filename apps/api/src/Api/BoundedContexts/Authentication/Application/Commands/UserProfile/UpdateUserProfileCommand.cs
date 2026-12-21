using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.Authentication.Application.Commands;

/// <summary>
/// Command to update user profile information.
/// Allows users to update their display name and email.
/// </summary>
/// <remarks>
/// #5449: a new <see cref="Email"/> does not change the account. It asks for <see cref="CurrentPassword"/> (unless the
/// account has no password) and starts a change that the owner of the new address confirms from a link.
/// </remarks>
internal record UpdateUserProfileCommand : ICommand<UpdateUserProfileResult>
{
    public Guid UserId { get; init; }
    public string? DisplayName { get; init; }
    public string? Email { get; init; }
    public string? AvatarUrl { get; init; }
    public string? Bio { get; init; }

    /// <summary>#5449: the account's password, required when <see cref="Email"/> is a new address.</summary>
    public string? CurrentPassword { get; init; }
}

/// <summary>
/// #5449: <see cref="EmailChangePending"/> is true when the request asked for a new address. It is the same for a free
/// address and for one that belongs to another account: whoever asks must not be able to tell them apart.
/// </summary>
internal sealed record UpdateUserProfileResult(bool EmailChangePending);
