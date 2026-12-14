using Api.BoundedContexts.SharedGameCatalog.Application.Queries.GetShareRequestDetails;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Services.Pdf;
using Api.SharedKernel.Domain.Validation;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.Queries;

/// <summary>
/// #5333: the proposer reads their own share request (<c>OwnRequestsOnly</c>), and the admin who reviews it is a
/// stranger to them: the admin's name in the lock and in the history is never the admin's address, nor the part of
/// it before the «@». The admin view stays as it is.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5333")]
public sealed class GetShareRequestDetailsActorNamesTests : IDisposable
{
    private const string ProposerEmail = "giulia.bianchi@casa.it";

    private readonly MeepleAiDbContext _db = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly Guid _proposerId = Guid.NewGuid();
    private readonly Guid _adminId = Guid.NewGuid();

    public void Dispose() => _db.Dispose();

    [Theory]
    [MemberData(nameof(AnotherUsersName.Names), MemberType = typeof(AnotherUsersName))]
    public async Task TheProposer_SeesTheReviewingAdmin_OnlyByAChosenName(string adminName, bool shown)
    {
        var requestId = SeedRequestInReview(adminName, proposerName: "Giulia");

        var details = await Handler().Handle(
            new GetShareRequestDetailsQuery(requestId, _proposerId, OwnRequestsOnly: true), TestContext.Current.CancellationToken);

        var expected = shown ? adminName : PlayerDisplayNames.Player;
        details.LockStatus.LockedByAdminName.Should().Be(expected);
        details.History.Select(h => (h.ActorId, h.ActorName)).Should().Equal((_proposerId, "Giulia"), (_adminId, expected));
        AnotherUsersName.ShouldShowOnlyAChosenName(details, adminName, shown);
    }

    [Fact]
    public async Task TheProposer_SeesTheirOwnName_AsTheyStoredIt()
    {
        // Their own name is no stranger's: the part of their own address before the «@» stays.
        var requestId = SeedRequestInReview(adminName: "Admin", proposerName: "giulia.bianchi");

        var details = await Handler().Handle(
            new GetShareRequestDetailsQuery(requestId, _proposerId, OwnRequestsOnly: true), TestContext.Current.CancellationToken);

        details.History.Should().Contain(h => h.ActorId == _proposerId && h.ActorName == "giulia.bianchi");
    }

    [Fact]
    public async Task TheAdminView_ShowsTheNamesAsStored()
    {
        var requestId = SeedRequestInReview(AnotherUsersName.LocalPart, proposerName: "Giulia");

        // Read by another admin: the one who reviews is not the reader.
        var details = await Handler().Handle(
            new GetShareRequestDetailsQuery(requestId, Guid.NewGuid()), TestContext.Current.CancellationToken);

        details.LockStatus.LockedByAdminName.Should().Be(AnotherUsersName.LocalPart);
        details.History.Should().Contain(h => h.ActorId == _adminId && h.ActorName == AnotherUsersName.LocalPart);
    }

    private GetShareRequestDetailsQueryHandler Handler() =>
        new(_db, new Mock<IBlobStorageService>().Object, NullLogger<GetShareRequestDetailsQueryHandler>.Instance);

    private Guid SeedRequestInReview(string adminName, string proposerName)
    {
        _db.Users.Add(new UserEntity { Id = _proposerId, Email = ProposerEmail, DisplayName = proposerName });
        _db.Users.Add(new UserEntity { Id = _adminId, Email = AnotherUsersName.Email, DisplayName = adminName, Role = "admin" });
        _db.Set<SharedGameEntity>().Add(new SharedGameEntity { Id = _gameId, Title = "Tile Kingdoms" });

        var id = Guid.NewGuid();
        _db.Set<ShareRequestEntity>().Add(new ShareRequestEntity
        {
            Id = id,
            UserId = _proposerId,
            SourceGameId = _gameId,
            TargetSharedGameId = _gameId,
            Status = (int)ShareRequestStatus.InReview,
            ContributionType = (int)ContributionType.AdditionalContent,
            ReviewingAdminId = _adminId,
            ReviewLockExpiresAt = DateTime.UtcNow.AddMinutes(30),
            CreatedAt = DateTime.UtcNow.AddHours(-1),
            CreatedBy = _proposerId,
        });
        _db.Set<AuditLogEntity>().AddRange(
            AuditEntry(id, _proposerId, "Created", DateTime.UtcNow.AddHours(-1)),
            AuditEntry(id, _adminId, "ReviewStarted", DateTime.UtcNow.AddMinutes(-5)));
        _db.SaveChanges();
        return id;
    }

    private static AuditLogEntity AuditEntry(Guid requestId, Guid userId, string action, DateTime at) => new()
    {
        UserId = userId,
        Action = action,
        Resource = "ShareRequest",
        ResourceId = requestId.ToString(),
        Result = "Success",
        CreatedAt = at,
    };
}
