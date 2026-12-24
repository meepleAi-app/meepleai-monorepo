using Api.BoundedContexts.GameManagement.Application.DTOs.GameNights;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.Infrastructure.Entities.GameManagement;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// #4706 — the guests invited by email count on the detail and on the three lists of game nights through
/// <see cref="GuestInvitationCounts.LoadAsync"/>, which groups <c>game_night_invitations</c> by night and status in
/// SQL. The unit tests run it on EF InMemory, where the grouping never becomes SQL; this one runs it on PostgreSQL.
/// </summary>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "4706")]
public sealed class GuestInvitationCountsIntegrationTests(SharedTestcontainersFixture fixture) : IAsyncLifetime
{
    private readonly Guid _organizerId = Guid.NewGuid();
    private string _databaseName = null!;
    private string _connectionString = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"gn_guest_counts_{Guid.NewGuid():N}";
        _connectionString = await fixture.CreateIsolatedDatabaseAsync(_databaseName);
        await using var db = fixture.CreateDbContext(_connectionString);
        await db.Database.MigrateAsync(Ct);
        // #5515: game_night_invitations.created_by ha la chiave verso users: l'organizzatore è un utente vero.
        await TestSessionHelper.CreateUserSessionAsync(db, _organizerId, Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await fixture.DropIsolatedDatabaseAsync(_databaseName);
    }

    [Fact]
    public async Task LoadAsync_CountsEachNightApart_AndLeavesTheCancelledOut()
    {
        await using var db = fixture.CreateDbContext(_connectionString);
        var first = AddNight(db);
        var second = AddNight(db);
        var notAsked = AddNight(db);
        var empty = AddNight(db);

        AddGuests(db, first, GameNightInvitationStatus.Accepted, 2);
        AddGuests(db, first, GameNightInvitationStatus.Pending, 1);
        AddGuests(db, first, GameNightInvitationStatus.Declined, 1);
        AddGuests(db, first, GameNightInvitationStatus.Expired, 1);
        AddGuests(db, first, GameNightInvitationStatus.Cancelled, 3);
        AddGuests(db, second, GameNightInvitationStatus.Pending, 2);
        AddGuests(db, notAsked, GameNightInvitationStatus.Accepted, 4);
        await db.SaveChangesAsync(Ct);

        await using var reader = fixture.CreateDbContext(_connectionString);
        var counts = await GuestInvitationCounts.LoadAsync(reader, [first, second, empty], Ct);

        counts.Should().BeEquivalentTo(new Dictionary<Guid, GuestInvitationCounts>
        {
            // Declined and expired are still invited, as a declined member RSVP is; cancelled ones are not guests.
            [first] = new(Accepted: 2, Pending: 1, Total: 5),
            [second] = new(Accepted: 0, Pending: 2, Total: 2),
        }, "each night is counted on its own rows, a night not asked for is left out, and one without guests has no entry");
    }

    private Guid AddNight(Api.Infrastructure.MeepleAiDbContext db)
    {
        var id = Guid.NewGuid();
        db.GameNightEvents.Add(new GameNightEventEntity
        {
            Id = id,
            OrganizerId = _organizerId,
            Title = "Serata",
            ScheduledAt = DateTimeOffset.UtcNow.AddDays(3),
            Status = "Published",
            CreatedAt = DateTimeOffset.UtcNow,
        });
        return id;
    }

    private void AddGuests(Api.Infrastructure.MeepleAiDbContext db, Guid nightId, GameNightInvitationStatus status, int count)
    {
        for (var i = 0; i < count; i++)
        {
            db.GameNightInvitations.Add(new GameNightInvitationEntity
            {
                Id = Guid.NewGuid(),
                Token = Guid.NewGuid().ToString("N"),
                GameNightId = nightId,
                Email = $"{Guid.NewGuid():N}@example.com",
                Status = status.ToString(),
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(7),
                CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = _organizerId,
            });
        }
    }
}
