using Api.BoundedContexts.SessionTracking.Application.Queries;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Enums;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Domain.ValueObjects;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Application.Handlers;

/// <summary>
/// #5333: the Open Graph description of a session's share link is made for social media, and a seat's name is
/// whatever whoever seated the player wrote. It named the winner with it, unfiltered; now it names nobody.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5333")]
public class SessionShareLinkOpenGraphTests
{
    [Fact]
    public async Task TheDescription_NamesNoPlayer()
    {
        var ownerId = Guid.NewGuid();
        var session = Session.Create(
            ownerId, Guid.NewGuid(), SessionType.GameSpecific, ownerDisplayName: AnotherUsersName.LocalPart);
        session.AddParticipant(ParticipantInfo.Create(AnotherUsersName.Email, isOwner: false, joinOrder: 2));
        var repo = new Mock<ISessionRepository>();
        repo.Setup(r => r.GetByIdAsync(session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(session);
        var handler = new GenerateSessionShareLinkQueryHandler(
            repo.Object,
            PublicBaseUrlTestSupport.LocalProvider(),
            NullLogger<GenerateSessionShareLinkQueryHandler>.Instance);

        var response = await handler.Handle(
            new GenerateSessionShareLinkQuery(session.Id, ownerId), CancellationToken.None);

        response.OgMetadata.Description.Should().Be($"Game session with 2 players on {session.SessionDate:MMMM d, yyyy}");
        AnotherUsersName.BodyOf(response).Should().NotContainEquivalentOf(AnotherUsersName.LocalPart);
    }
}
