using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Domain.Exceptions;
using Api.BoundedContexts.SharedGameCatalog.Domain.ValueObjects;
using FluentAssertions;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Domain.Entities;

/// <summary>
/// Unit tests for ShareRequest state machine enhancements.
/// Tests Issue #2721: ShareRequest State Machine Enhancement
/// </summary>
public class ShareRequestStateMachineTests
{
    #region StartReview Tests

    [Fact]
    public void StartReview_FromPending_TransitionsToInReview()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();

        // Act
        request.StartReview(adminId);

        // Assert
        request.Status.Should().Be(ShareRequestStatus.InReview);
        request.ReviewingAdminId.Should().Be(adminId);
        request.ReviewStartedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        request.StatusBeforeReview.Should().Be(ShareRequestStatus.Pending);
    }

    [Fact]
    public void StartReview_FromChangesRequested_TransitionsToInReview()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();
        request.StartReview(adminId);
        request.RequestChanges(adminId, "Please update the description");
        request.Resubmit();

        // Move back to ChangesRequested
        request.StartReview(adminId);
        request.RequestChanges(adminId, "Need more details");

        var newAdminId = Guid.NewGuid();

        // Act
        request.StartReview(newAdminId);

        // Assert
        request.Status.Should().Be(ShareRequestStatus.InReview);
        request.StatusBeforeReview.Should().Be(ShareRequestStatus.ChangesRequested);
    }

    [Fact]
    public void StartReview_SetsLockExpirationTime()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();

        // Act
        request.StartReview(adminId, lockDurationMinutes: 45);

        // Assert
        request.ReviewLockExpiresAt.Should().NotBeNull();
        request.ReviewLockExpiresAt.Should().BeCloseTo(
            DateTime.UtcNow.AddMinutes(45),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void StartReview_UsesDefaultLockDuration()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();

        // Act
        request.StartReview(adminId);

        // Assert
        request.ReviewLockExpiresAt.Should().BeCloseTo(
            DateTime.UtcNow.AddMinutes(ShareRequest.DefaultLockDurationMinutes),
            TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void StartReview_WithEmptyAdminId_ThrowsArgumentException()
    {
        // Arrange
        var request = CreateTestShareRequest();

        // Act
        var act = () => request.StartReview(Guid.Empty);

        // Assert
        act.Should().Throw<ArgumentException>()
            .WithParameterName("adminId")
            .WithMessage("*AdminId cannot be empty*");
    }

    [Fact]
    public void StartReview_WhenNotPendingOrChangesRequested_ThrowsInvalidShareRequestStateException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();
        request.StartReview(adminId);

        // Act
        var act = () => request.StartReview(Guid.NewGuid());

        // Assert
        act.Should().Throw<InvalidShareRequestStateException>()
            .Where(e => e.CurrentStatus == ShareRequestStatus.InReview);
    }

    [Fact]
    public void StartReview_WhenReviewerAlreadySet_ThrowsShareRequestAlreadyInReviewException()
    {
        // Arrange - Create a request with reviewer set but status is still Pending
        // This simulates a race condition scenario
        var userId = Guid.NewGuid();
        var sourceGameId = Guid.NewGuid();
        var existingReviewerId = Guid.NewGuid();
        var reviewStartedAt = DateTime.UtcNow.AddMinutes(-5);

        // Use internal constructor to create inconsistent state (for race condition testing)
        var request = new ShareRequest(
            Guid.NewGuid(),
            userId,
            sourceGameId,
            null,
            null, // sourcePrivateGameId
            ShareRequestStatus.Pending, // Status is reviewable
            null,
            ContributionType.NewGame,
            null,
            null,
            existingReviewerId, // But reviewer is already set (race condition)
            reviewStartedAt,
            DateTime.UtcNow.AddMinutes(25),
            null,
            DateTime.UtcNow.AddMinutes(-10),
            DateTime.UtcNow.AddMinutes(-5),
            userId,
            existingReviewerId);

        // Act
        var act = () => request.StartReview(Guid.NewGuid());

        // Assert
        act.Should().Throw<ShareRequestAlreadyInReviewException>()
            .Where(e => e.CurrentReviewerAdminId == existingReviewerId);
    }

    [Fact]
    public void StartReview_RaisesShareRequestReviewStartedEvent()
    {
        // Arrange
        var request = CreateTestShareRequest();
        request.ClearDomainEvents();
        var adminId = Guid.NewGuid();

        // Act
        request.StartReview(adminId);

        // Assert
        var evt = request.DomainEvents.OfType<ShareRequestReviewStartedEvent>().Single();
        evt.ShareRequestId.Should().Be(request.Id);
        evt.AdminId.Should().Be(adminId);
    }

    #endregion

    #region ReleaseReview Tests

    [Fact]
    public void ReleaseReview_FromPendingOrigin_ReturnsToPending()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();
        request.StartReview(adminId);

        // Act
        request.ReleaseReview(adminId);

        // Assert
        request.Status.Should().Be(ShareRequestStatus.Pending);
        request.StatusBeforeReview.Should().BeNull();
        request.ReviewingAdminId.Should().BeNull();
        request.ReviewStartedAt.Should().BeNull();
        request.ReviewLockExpiresAt.Should().BeNull();
    }

    [Fact]
    public void ReleaseReview_FromChangesRequestedOrigin_ReturnsToChangesRequested()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();

        // First review cycle - request changes
        request.StartReview(adminId);
        request.RequestChanges(adminId, "Need updates");

        // Start new review from ChangesRequested state
        request.StartReview(adminId);

        // Act
        request.ReleaseReview(adminId);

        // Assert
        request.Status.Should().Be(ShareRequestStatus.ChangesRequested);
        request.StatusBeforeReview.Should().BeNull();
    }

    [Fact]
    public void ReleaseReview_WhenNotInReview_ThrowsInvalidShareRequestStateException()
    {
        // Arrange
        var request = CreateTestShareRequest();

        // Act
        var act = () => request.ReleaseReview(Guid.NewGuid());

        // Assert
        act.Should().Throw<InvalidShareRequestStateException>()
            .Where(e => e.CurrentStatus == ShareRequestStatus.Pending
                && e.AttemptedOperation == "release review");
    }

    [Fact]
    public void ReleaseReview_RaisesShareRequestReviewReleasedEvent()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();
        request.StartReview(adminId);
        request.ClearDomainEvents();

        // Act
        request.ReleaseReview(adminId);

        // Assert
        var evt = request.DomainEvents.OfType<ShareRequestReviewReleasedEvent>().Single();
        evt.ShareRequestId.Should().Be(request.Id);
        evt.AdminId.Should().Be(adminId);
        request.ModifiedBy.Should().Be(adminId);
    }

    [Fact]
    [Trait("Issue", "5562")]
    public void ReleaseReview_ByAnotherAdmin_ThrowsReviewerMismatch_AndKeepsTheReview()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var reviewer = Guid.NewGuid();
        request.StartReview(reviewer);
        var expiresAt = request.ReviewLockExpiresAt;
        request.ClearDomainEvents();
        var otherAdmin = Guid.NewGuid();

        // Act
        var act = () => request.ReleaseReview(otherAdmin);

        // Assert
        act.Should().Throw<ShareRequestReviewerMismatchException>()
            .Where(e => e.ExpectedAdminId == reviewer && e.ActualAdminId == otherAdmin);
        request.Status.Should().Be(ShareRequestStatus.InReview);
        request.ReviewingAdminId.Should().Be(reviewer);
        request.ReviewLockExpiresAt.Should().Be(expiresAt);
        request.ModifiedBy.Should().Be(reviewer);
        request.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    [Trait("Issue", "5562")]
    public void ReleaseReview_WithEmptyAdminId_ThrowsArgumentException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        request.StartReview(Guid.NewGuid());

        // Act
        var act = () => request.ReleaseReview(Guid.Empty);

        // Assert
        act.Should().Throw<ArgumentException>().WithParameterName("adminId");
    }

    [Fact]
    [Trait("Issue", "5515")]
    public void ReleaseReview_OfAReviewWithoutReviewer_ThrowsReviewerMismatch_WithoutExpectedAdmin()
    {
        // Arrange: in review, and the reviewer's account is gone (the key set reviewing_admin_id to NULL).
        var request = CreateReviewWithoutReviewer(lockExpiresAt: DateTime.UtcNow.AddMinutes(20));

        // Act
        var act = () => request.ReleaseReview(Guid.NewGuid());

        // Assert
        act.Should().Throw<ShareRequestReviewerMismatchException>()
            .Where(e => e.ExpectedAdminId == null)
            .WithMessage("*no reviewing admin*");
        request.Status.Should().Be(ShareRequestStatus.InReview);
    }

    #endregion

    #region ExtendReviewLock Tests

    [Fact]
    public void ExtendReviewLock_ExtendsLockExpiration()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();
        request.StartReview(adminId, lockDurationMinutes: 10);
        var originalExpiration = request.ReviewLockExpiresAt;

        // Act
        request.ExtendReviewLock(adminId, additionalMinutes: 30);

        // Assert
        // ExtendReviewLock adds additional minutes to the EXISTING expiration time
        // Original: ~10 min from now, After: ~10 + 30 = ~40 min from now
        request.ReviewLockExpiresAt.Should().NotBeNull();
        request.ReviewLockExpiresAt.Should().BeCloseTo(
            originalExpiration!.Value.AddMinutes(30),
            TimeSpan.FromSeconds(5));
        request.ReviewLockExpiresAt.Should().BeAfter(originalExpiration.Value);
    }

    [Fact]
    public void ExtendReviewLock_WithEmptyAdminId_ThrowsArgumentException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        request.StartReview(Guid.NewGuid());

        // Act
        var act = () => request.ExtendReviewLock(Guid.Empty);

        // Assert
        act.Should().Throw<ArgumentException>()
            .WithParameterName("adminId");
    }

    [Fact]
    public void ExtendReviewLock_WhenNotInReview_ThrowsInvalidShareRequestStateException()
    {
        // Arrange
        var request = CreateTestShareRequest();

        // Act
        var act = () => request.ExtendReviewLock(Guid.NewGuid());

        // Assert
        act.Should().Throw<InvalidShareRequestStateException>()
            .Where(e => e.AttemptedOperation == "extend review lock");
    }

    [Fact]
    public void ExtendReviewLock_ByDifferentAdmin_ThrowsShareRequestReviewerMismatchException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var originalAdmin = Guid.NewGuid();
        var differentAdmin = Guid.NewGuid();
        request.StartReview(originalAdmin);

        // Act
        var act = () => request.ExtendReviewLock(differentAdmin);

        // Assert
        act.Should().Throw<ShareRequestReviewerMismatchException>()
            .Where(e => e.ExpectedAdminId == originalAdmin
                && e.ActualAdminId == differentAdmin);
    }

    [Fact]
    public void ExtendReviewLock_RaisesShareRequestLockExtendedEvent()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();
        request.StartReview(adminId);
        request.ClearDomainEvents();

        // Act
        request.ExtendReviewLock(adminId, 45);

        // Assert
        var evt = request.DomainEvents.OfType<ShareRequestLockExtendedEvent>().Single();
        evt.ShareRequestId.Should().Be(request.Id);
        evt.AdminId.Should().Be(adminId);
        // ExtendReviewLock adds 45 minutes to existing lock (which was 30 min from StartReview)
        // So total is 30 + 45 = 75 minutes from when StartReview was called
        evt.NewExpirationTime.Should().BeCloseTo(DateTime.UtcNow.AddMinutes(30 + 45), TimeSpan.FromSeconds(5));
    }

    #endregion

    #region ExpireLock Tests

    [Theory]
    [Trait("Issue", "5515")]
    [InlineData(ShareRequestStatus.Pending)]
    [InlineData(ShareRequestStatus.ChangesRequested)]
    public void ExpireLock_OfAReviewWithoutReviewer_ReturnsToTheStatusBefore_WithANullAdminInTheEvent(
        ShareRequestStatus originStatus)
    {
        // Arrange: the reviewer's account is gone, and nobody can release the lock but its expiry.
        var request = CreateReviewWithoutReviewer(lockExpiresAt: DateTime.UtcNow.AddMinutes(-5), originStatus);

        // Act
        request.ExpireLock();

        // Assert
        request.Status.Should().Be(originStatus);
        request.ReviewingAdminId.Should().BeNull();
        request.ReviewLockExpiresAt.Should().BeNull();
        var evt = request.DomainEvents.OfType<ShareRequestLockExpiredEvent>().Single();
        evt.AdminId.Should().BeNull();
        evt.ReturnedToStatus.Should().Be(originStatus);

        // Then any admin can start a review again.
        var nextAdmin = Guid.NewGuid();
        request.StartReview(nextAdmin);
        request.ReviewingAdminId.Should().Be(nextAdmin);
    }

    [Fact]
    public void ExpireLock_FromPendingOrigin_ReturnsToPending()
    {
        // Arrange
        var request = CreateExpiredReviewRequest(ShareRequestStatus.Pending);

        // Act
        request.ExpireLock();

        // Assert
        request.Status.Should().Be(ShareRequestStatus.Pending);
        request.ReviewingAdminId.Should().BeNull();
        request.ReviewStartedAt.Should().BeNull();
        request.ReviewLockExpiresAt.Should().BeNull();
    }

    [Fact]
    public void ExpireLock_FromChangesRequestedOrigin_ReturnsToChangesRequested()
    {
        // Arrange
        var request = CreateExpiredReviewRequest(ShareRequestStatus.ChangesRequested);

        // Act
        request.ExpireLock();

        // Assert
        request.Status.Should().Be(ShareRequestStatus.ChangesRequested);
    }

    [Fact]
    public void ExpireLock_WhenNotInReview_ThrowsInvalidShareRequestStateException()
    {
        // Arrange
        var request = CreateTestShareRequest();

        // Act
        var act = () => request.ExpireLock();

        // Assert
        act.Should().Throw<InvalidShareRequestStateException>()
            .Where(e => e.AttemptedOperation == "expire lock");
    }

    [Fact]
    public void ExpireLock_WhenLockNotExpired_ThrowsInvalidOperationException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        request.StartReview(Guid.NewGuid(), lockDurationMinutes: 60);

        // Act
        var act = () => request.ExpireLock();

        // Assert
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*not yet reached its expiration*");
    }

    [Fact]
    public void ExpireLock_RaisesShareRequestLockExpiredEvent()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        var request = CreateExpiredReviewRequest(ShareRequestStatus.Pending, adminId);
        request.ClearDomainEvents();

        // Act
        request.ExpireLock();

        // Assert
        var evt = request.DomainEvents.OfType<ShareRequestLockExpiredEvent>().Single();
        evt.ShareRequestId.Should().Be(request.Id);
        evt.AdminId.Should().Be(adminId);
        evt.ReturnedToStatus.Should().Be(ShareRequestStatus.Pending);
    }

    #endregion

    #region IsLockExpired Tests

    [Fact]
    public void IsLockExpired_WhenNotInReview_ReturnsFalse()
    {
        // Arrange
        var request = CreateTestShareRequest();

        // Act & Assert
        request.IsLockExpired().Should().BeFalse();
    }

    [Fact]
    public void IsLockExpired_WhenLockNotExpired_ReturnsFalse()
    {
        // Arrange
        var request = CreateTestShareRequest();
        request.StartReview(Guid.NewGuid(), lockDurationMinutes: 60);

        // Act & Assert
        request.IsLockExpired().Should().BeFalse();
    }

    [Fact]
    public void IsLockExpired_WhenLockExpired_ReturnsTrue()
    {
        // Arrange
        var request = CreateExpiredReviewRequest(ShareRequestStatus.Pending);

        // Act & Assert
        request.IsLockExpired().Should().BeTrue();
    }

    #endregion

    #region Approve with Lock Expiration Tests

    [Fact]
    public void Approve_WhenLockExpired_ThrowsShareRequestLockExpiredException()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        var request = CreateExpiredReviewRequest(ShareRequestStatus.Pending, adminId);

        // Act
        var act = () => request.Approve(adminId);

        // Assert
        act.Should().Throw<ShareRequestLockExpiredException>()
            .Where(e => e.AdminId == adminId);
    }

    [Fact]
    public void Approve_ByDifferentAdmin_ThrowsShareRequestReviewerMismatchException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var originalAdmin = Guid.NewGuid();
        var differentAdmin = Guid.NewGuid();
        request.StartReview(originalAdmin);

        // Act
        var act = () => request.Approve(differentAdmin);

        // Assert
        act.Should().Throw<ShareRequestReviewerMismatchException>();
    }

    [Fact]
    [Trait("Issue", "5515")]
    public void Approve_OfAReviewWithoutReviewer_ThrowsReviewerMismatch_AndKeepsTheReview()
    {
        // Arrange: the reviewer's account is gone; the lock has not expired yet.
        var request = CreateReviewWithoutReviewer(lockExpiresAt: DateTime.UtcNow.AddMinutes(20));
        var admin = Guid.NewGuid();

        // Act
        var approve = () => request.Approve(admin, Guid.NewGuid());
        var reject = () => request.Reject(admin, "Not a board game");
        var requestChanges = () => request.RequestChanges(admin, "Add the rulebook");
        var extend = () => request.ExtendReviewLock(admin);

        // Assert: nobody decides on a review that nobody holds, and the refusal is the reviewer's, not a crash.
        approve.Should().Throw<ShareRequestReviewerMismatchException>().Where(e => e.ExpectedAdminId == null);
        reject.Should().Throw<ShareRequestReviewerMismatchException>().Where(e => e.ExpectedAdminId == null);
        requestChanges.Should().Throw<ShareRequestReviewerMismatchException>().Where(e => e.ExpectedAdminId == null);
        extend.Should().Throw<ShareRequestReviewerMismatchException>().Where(e => e.ExpectedAdminId == null);
        request.Status.Should().Be(ShareRequestStatus.InReview);
        request.ResolvedAt.Should().BeNull();
    }

    [Fact]
    public void Approve_ClearsLockExpiration()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();
        request.StartReview(adminId);

        // Act
        request.Approve(adminId, Guid.NewGuid());

        // Assert
        request.ReviewLockExpiresAt.Should().BeNull();
        request.StatusBeforeReview.Should().BeNull();
    }

    #endregion

    #region Reject with Lock Expiration Tests

    [Fact]
    public void Reject_WhenLockExpired_ThrowsShareRequestLockExpiredException()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        var request = CreateExpiredReviewRequest(ShareRequestStatus.Pending, adminId);

        // Act
        var act = () => request.Reject(adminId, "Reason");

        // Assert
        act.Should().Throw<ShareRequestLockExpiredException>();
    }

    [Fact]
    public void Reject_ByDifferentAdmin_ThrowsShareRequestReviewerMismatchException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var originalAdmin = Guid.NewGuid();
        var differentAdmin = Guid.NewGuid();
        request.StartReview(originalAdmin);

        // Act
        var act = () => request.Reject(differentAdmin, "Reason");

        // Assert
        act.Should().Throw<ShareRequestReviewerMismatchException>();
    }

    #endregion

    #region RequestChanges with Lock Expiration Tests

    [Fact]
    public void RequestChanges_WhenLockExpired_ThrowsShareRequestLockExpiredException()
    {
        // Arrange
        var adminId = Guid.NewGuid();
        var request = CreateExpiredReviewRequest(ShareRequestStatus.Pending, adminId);

        // Act
        var act = () => request.RequestChanges(adminId, "Feedback");

        // Assert
        act.Should().Throw<ShareRequestLockExpiredException>();
    }

    [Fact]
    public void RequestChanges_ByDifferentAdmin_ThrowsShareRequestReviewerMismatchException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var originalAdmin = Guid.NewGuid();
        var differentAdmin = Guid.NewGuid();
        request.StartReview(originalAdmin);

        // Act
        var act = () => request.RequestChanges(differentAdmin, "Feedback");

        // Assert
        act.Should().Throw<ShareRequestReviewerMismatchException>();
    }

    #endregion

    #region GetRemainingLockTime Tests

    [Fact]
    public void GetRemainingLockTime_WhenNotInReview_ReturnsNull()
    {
        // Arrange
        var request = CreateTestShareRequest();

        // Act & Assert
        request.GetRemainingLockTime().Should().BeNull();
    }

    [Fact]
    public void GetRemainingLockTime_WhenLockExpired_ReturnsNull()
    {
        // Arrange
        var request = CreateExpiredReviewRequest(ShareRequestStatus.Pending);

        // Act & Assert
        request.GetRemainingLockTime().Should().BeNull();
    }

    [Fact]
    public void GetRemainingLockTime_WhenLockActive_ReturnsRemainingTime()
    {
        // Arrange
        var request = CreateTestShareRequest();
        request.StartReview(Guid.NewGuid(), lockDurationMinutes: 30);

        // Act
        var remaining = request.GetRemainingLockTime();

        // Assert
        remaining.Should().NotBeNull();
        remaining!.Value.Should().BeCloseTo(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(5));
    }

    #endregion

    #region Document Limit Tests

    [Fact]
    public void AttachDocument_WhenAtLimit_ThrowsShareRequestDocumentLimitExceededException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        for (int i = 0; i < ShareRequest.MaxDocumentCount; i++)
        {
            request.AttachDocument(Guid.NewGuid(), $"doc{i}.pdf", "application/pdf", 1000);
        }

        // Act
        var act = () => request.AttachDocument(Guid.NewGuid(), "extra.pdf", "application/pdf", 1000);

        // Assert
        act.Should().Throw<ShareRequestDocumentLimitExceededException>()
            .Where(e => e.CurrentCount == ShareRequest.MaxDocumentCount
                && e.MaxAllowed == ShareRequest.MaxDocumentCount);
    }

    [Fact]
    public void AttachDocument_WhenBelowLimit_Succeeds()
    {
        // Arrange
        var request = CreateTestShareRequest();
        for (int i = 0; i < ShareRequest.MaxDocumentCount - 1; i++)
        {
            request.AttachDocument(Guid.NewGuid(), $"doc{i}.pdf", "application/pdf", 1000);
        }

        // Act
        request.AttachDocument(Guid.NewGuid(), "last.pdf", "application/pdf", 1000);

        // Assert
        request.AttachedDocuments.Should().HaveCount(ShareRequest.MaxDocumentCount);
    }

    #endregion

    #region Withdraw with Domain Exceptions Tests

    [Fact]
    public void Withdraw_WhenInReview_ThrowsInvalidShareRequestStateException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        request.StartReview(Guid.NewGuid());

        // Act
        var act = () => request.Withdraw();

        // Assert
        act.Should().Throw<InvalidShareRequestStateException>()
            .Where(e => e.CurrentStatus == ShareRequestStatus.InReview
                && e.AttemptedOperation == "withdraw");
    }

    [Fact]
    public void Withdraw_WhenApproved_ThrowsInvalidShareRequestStateException()
    {
        // Arrange
        var request = CreateTestShareRequest();
        var adminId = Guid.NewGuid();
        request.StartReview(adminId);
        request.Approve(adminId, Guid.NewGuid());

        // Act
        var act = () => request.Withdraw();

        // Assert
        act.Should().Throw<InvalidShareRequestStateException>()
            .Where(e => e.CurrentStatus == ShareRequestStatus.Approved);
    }

    #endregion

    #region Resubmit with Domain Exceptions Tests

    [Fact]
    public void Resubmit_WhenPending_ThrowsInvalidShareRequestStateException()
    {
        // Arrange
        var request = CreateTestShareRequest();

        // Act
        var act = () => request.Resubmit();

        // Assert
        act.Should().Throw<InvalidShareRequestStateException>()
            .Where(e => e.CurrentStatus == ShareRequestStatus.Pending
                && e.AttemptedOperation == "resubmit");
    }

    #endregion

    #region Concurrency token tests

    /// <summary>
    /// #3651 — questo test asseriva <c>RowVersion.Should().BeNull()</c> ed era verde proprio
    /// perché la protezione non esisteva: il token <c>bytea</c> restava NULL su ogni riga da
    /// quando #2305 ha rimosso il trigger che lo popolava, quindi EF confrontava NULL = NULL e
    /// nessun conflitto veniva mai rilevato. Fissava la forma sbagliata, certificando il difetto.
    ///
    /// Il contratto vero: un aggregato appena creato non proviene da una lettura, quindi non ha
    /// ancora un token — vale 0. È corretto e innocuo, perché quel percorso è un INSERT, dove il
    /// token non viene usato ed è Postgres a valorizzarlo. La verifica di merito (due scritture
    /// concorrenti, la seconda rifiutata) sta in <c>ShareRequestXminConcurrencyTests</c>, che
    /// richiede un vero PostgreSQL.
    /// </summary>
    [Fact]
    public void Create_LeavesConcurrencyTokenUnsetUntilFirstRead()
    {
        // Arrange & Act
        var request = CreateTestShareRequest();

        // Assert
        request.Xmin.Should().Be(0,
            "un aggregato appena creato non viene da una lettura: il token lo assegna Postgres " +
            "all'INSERT, e arriva nel dominio solo alla rilettura successiva");
    }

    #endregion

    #region Helper Methods

    private static ShareRequest CreateTestShareRequest()
    {
        return ShareRequest.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            ContributionType.NewGame,
            "Test notes");
    }

    private static ShareRequest CreateExpiredReviewRequest(
        ShareRequestStatus originStatus,
        Guid? adminId = null)
    {
        var userId = Guid.NewGuid();
        var sourceGameId = Guid.NewGuid();
        var reviewerId = adminId ?? Guid.NewGuid();

        // Create a request with an already-expired lock using internal constructor
        return new ShareRequest(
            Guid.NewGuid(),
            userId,
            sourceGameId,
            null,
            null, // sourcePrivateGameId
            ShareRequestStatus.InReview,
            originStatus,
            ContributionType.NewGame,
            null,
            null,
            reviewerId,
            DateTime.UtcNow.AddMinutes(-35),
            DateTime.UtcNow.AddMinutes(-5), // Lock expired 5 minutes ago
            null,
            DateTime.UtcNow.AddMinutes(-60),
            DateTime.UtcNow.AddMinutes(-35),
            userId,
            reviewerId);
    }

    /// <summary>
    /// #5515: a request in review whose reviewer deleted the account — the key on reviewing_admin_id set it to NULL — as
    /// the repository rebuilds it.
    /// </summary>
    private static ShareRequest CreateReviewWithoutReviewer(
        DateTime lockExpiresAt,
        ShareRequestStatus originStatus = ShareRequestStatus.Pending)
    {
        var userId = Guid.NewGuid();
        return new ShareRequest(
            Guid.NewGuid(),
            userId,
            Guid.NewGuid(),
            null,
            null, // sourcePrivateGameId
            ShareRequestStatus.InReview,
            originStatus,
            ContributionType.NewGame,
            null,
            null,
            null, // reviewingAdminId: the reviewer is gone
            lockExpiresAt.AddMinutes(-30),
            lockExpiresAt,
            null,
            DateTime.UtcNow.AddMinutes(-60),
            DateTime.UtcNow.AddMinutes(-35),
            userId,
            null);
    }

    #endregion
}
