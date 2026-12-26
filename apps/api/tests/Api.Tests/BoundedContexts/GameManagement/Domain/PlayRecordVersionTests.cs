using System;
using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.GameManagement.Domain;

/// <summary>
/// #5515: a version of a play record stays in its history when the account of who made the change is gone, and the
/// column is NULL. <see cref="PlayRecordVersion.Restore"/> rebuilds it so; a new version, from
/// <see cref="PlayRecordVersion.Snapshot"/>, still needs who made the change.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5515")]
public class PlayRecordVersionTests
{
    private static readonly Guid RecordId = Guid.NewGuid();
    private static readonly DateTime SessionDate = new(2026, 12, 20, 21, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime CreatedAt = new(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Snapshot_KeepsWhoMadeTheChange()
    {
        var author = Guid.NewGuid();

        var version = PlayRecordVersion.Snapshot(Guid.NewGuid(), RecordId, 1, SessionDate, "note", "casa", CreatedAt, author);

        version.CreatedByUserId.Should().Be(author);
        version.PlayRecordId.Should().Be(RecordId);
    }

    [Fact]
    public void Snapshot_WithAnEmptyAuthor_Throws()
    {
        var act = () => PlayRecordVersion.Snapshot(Guid.NewGuid(), RecordId, 1, SessionDate, null, null, CreatedAt, Guid.Empty);

        act.Should().Throw<ArgumentException>().WithParameterName("createdByUserId");
    }

    [Fact]
    public void Restore_WithoutAnAuthor_KeepsTheVersion_WithoutAnAuthor()
    {
        var version = PlayRecordVersion.Restore(Guid.NewGuid(), RecordId, 3, SessionDate, "note", null, CreatedAt, null);

        version.CreatedByUserId.Should().BeNull();
        version.VersionNumber.Should().Be(3);
        version.Notes.Should().Be("note");
    }

    [Fact]
    public void Restore_StillRefusesAVersionWithoutItsRecord()
    {
        var act = () => PlayRecordVersion.Restore(Guid.NewGuid(), Guid.Empty, 1, SessionDate, null, null, CreatedAt, null);

        act.Should().Throw<ArgumentException>().WithParameterName("playRecordId");
    }
}
