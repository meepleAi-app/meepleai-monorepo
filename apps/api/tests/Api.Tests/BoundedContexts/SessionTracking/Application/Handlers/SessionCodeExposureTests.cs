using Api.BoundedContexts.SessionTracking.Application.Queries;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Application.Handlers;

/// <summary>
/// #4883: the session code is the credential that lets a stranger join (POST /game-sessions/code/{code}/join).
/// What is answered without authentication — the invite preview — must therefore never carry it. #5373 removed the
/// anonymous share summary and the share link, the other two places that answered or wrote one.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
public class SessionCodeExposureTests
{
    [Theory]
    [InlineData(typeof(SessionInviteResponse))]
    public void AnonymousResponses_HaveNoSessionCodeMember(Type anonymousResponse)
    {
        // GET /game-sessions/invite/{token} is AllowAnonymous.
        anonymousResponse.GetProperties().Select(p => p.Name)
            .Should().NotContain(
                name => name.Contains("SessionCode", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("Code", StringComparison.OrdinalIgnoreCase));
    }
}
