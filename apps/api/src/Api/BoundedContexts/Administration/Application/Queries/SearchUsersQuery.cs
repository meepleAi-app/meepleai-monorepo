using Api.Models;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.Administration.Application.Queries;

/// <summary>
/// Query to search users by display name.
/// Used for @mention autocomplete in comments and player invite autocomplete.
/// #4727: the result carries a masked email, and the email matches nobody. #5374: not even whole: a term with an
/// «@» finds nobody, so that the search does not say whether an address has an account. #5447: only the accounts
/// <paramref name="SearcherId"/> can reach by name — who already played with them, or chose to be found
/// (<c>PlayerFindability</c>).
/// API-01: Authentication endpoints (versioned)
/// </summary>
/// <param name="SearcherId">The signed-in user searching: the rule is relative to them, and they never find themselves.</param>
/// <param name="SearchQuery">The name, or part of it; two characters at least, and no «@».</param>
/// <param name="MaxResults">The most users returned.</param>
internal sealed record SearchUsersQuery(
    Guid SearcherId,
    string SearchQuery,
    int MaxResults = 10
) : IQuery<IReadOnlyList<UserSearchResultDto>>;
