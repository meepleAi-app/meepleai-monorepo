using Api.Models;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.Administration.Application.Queries;

/// <summary>
/// Query to search users by display name.
/// Used for @mention autocomplete in comments and player invite autocomplete.
/// #4727: the result carries a masked email, and the email matches nobody. #5374: not even whole: a term with an
/// «@» finds nobody, so that the search does not say whether an address has an account.
/// API-01: Authentication endpoints (versioned)
/// </summary>
internal sealed record SearchUsersQuery(
    string SearchQuery,
    int MaxResults = 10
) : IQuery<IReadOnlyList<UserSearchResultDto>>;
