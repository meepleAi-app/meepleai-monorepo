using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.SessionTracking.Infrastructure.Services;
using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.DTOs;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Domain.Services;
using Api.BoundedContexts.SessionTracking.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Services;
using Api.SharedKernel.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Npgsql;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Application.Commands;

/// <summary>
/// Integration tests for PauseSessionCommand and ResumeSessionCommand (Session Flow v2.1 — T5).
/// Verifies the "1 Active per GameNight" invariant via auto-pause-on-resume, owner-only auth,
/// and diary event emission for both transitions.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Feature", "SessionFlowV2.1")]
public sealed class PauseResumeSessionTests : IAsyncLifetime
{
    private readonly SharedTestcontainersFixture _fixture;
    private string _databaseName = string.Empty;
    private string _isolatedDbConnectionString = string.Empty;
    private ServiceProvider? _serviceProvider;
    private MeepleAiDbContext? _dbContext;
    private CreateSessionCommandHandler? _createHandler;
    private PauseSessionCommandHandler? _pauseHandler;
    private ResumeSessionCommandHandler? _resumeHandler;
    private readonly TransientDatabaseFaults _faults = new();

    private static CancellationToken TestCancellationToken => TestContext.Current.CancellationToken;

    public PauseResumeSessionTests(SharedTestcontainersFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_pauseresume_{Guid.NewGuid():N}";
        _isolatedDbConnectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        var services = IntegrationServiceCollectionBuilder.CreateBase(_isolatedDbConnectionString);
        // #5315: a session created on an existing night asks GameManagement who sits at its table
        // (IsGameNightParticipantQuery), which reads the night through its repository.
        services.AddScoped<Api.BoundedContexts.GameManagement.Domain.Entities.GameNightEvent.IGameNightEventRepository,
            Api.BoundedContexts.GameManagement.Infrastructure.Persistence.GameNightEventRepository>();
        // #5158: inert until a test arms one. The host retries (CreateBase), so an armed fault is replayed.
        services.ConfigureDbContext<MeepleAiDbContext>(options => options.AddInterceptors(_faults.Save, _faults.Commit));
        _serviceProvider = services.BuildServiceProvider();
        _dbContext = _serviceProvider.GetRequiredService<MeepleAiDbContext>();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await _dbContext.Database.MigrateAsync(TestCancellationToken);
                break;
            }
            catch (NpgsqlException) when (attempt < 2)
            {
                await Task.Delay(500, TestCancellationToken);
            }
        }

        var eventCollector = _serviceProvider.GetRequiredService<IDomainEventCollector>();
        var unitOfWork = _serviceProvider.GetRequiredService<IUnitOfWork>();
        var mediator = _serviceProvider.GetRequiredService<IMediator>();
        var sessionRepo = new SessionRepository(_dbContext, eventCollector);

        var quotaMock = new Mock<ISessionQuotaService>();
        quotaMock
            .Setup(s => s.CheckQuotaAsync(
                It.IsAny<Guid>(),
                It.IsAny<UserTier>(),
                It.IsAny<Role>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(SessionQuotaResult.Allowed(0, 100));

        var loggerFactory = _serviceProvider.GetRequiredService<ILoggerFactory>();
        _createHandler = new CreateSessionCommandHandler(
            sessionRepo,
            unitOfWork,
            quotaMock.Object,
            _dbContext,
            mediator,
            loggerFactory.CreateLogger<CreateSessionCommandHandler>(),
            TimeProvider.System,
            new DiaryStreamService());

        _pauseHandler = new PauseSessionCommandHandler(sessionRepo, unitOfWork, _dbContext, TimeProvider.System, new DiaryStreamService());
        _resumeHandler = new ResumeSessionCommandHandler(sessionRepo, unitOfWork, _dbContext, TimeProvider.System, new DiaryStreamService());
    }

    public async ValueTask DisposeAsync()
    {
        _dbContext?.Dispose();
        if (_serviceProvider is not null)
        {
            await _serviceProvider.DisposeAsync();
        }

        if (!string.IsNullOrEmpty(_databaseName))
        {
            try
            {
                await _fixture.DropIsolatedDatabaseAsync(_databaseName);
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    [Fact]
    public async Task Pause_ActiveSession_ChangesStatusAndEmitsDiaryEvent()
    {
        // Arrange — create an Active session via CreateSessionCommand (gives us a real GameNight envelope).
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var createResult = await _createHandler!.Handle(
            BuildCreateCommand(userId, gameId),
            TestCancellationToken);

        // Act
        await _pauseHandler!.Handle(
            new PauseSessionCommand(createResult.SessionId, userId),
            TestCancellationToken);

        // Assert — status flipped to Paused.
        _dbContext!.ChangeTracker.Clear();
        var persisted = await _dbContext.SessionTrackingSessions
            .AsNoTracking()
            .FirstAsync(s => s.Id == createResult.SessionId, TestCancellationToken);
        persisted.Status.Should().Be(nameof(SessionStatus.Paused));

        // Assert — session_paused diary event present and correlated to the GameNight.
        var diary = await _dbContext.SessionEvents
            .AsNoTracking()
            .Where(e => e.SessionId == createResult.SessionId && e.EventType == "session_paused")
            .ToListAsync(TestCancellationToken);

        diary.Should().HaveCount(1);
        diary[0].GameNightId.Should().Be(createResult.GameNightEventId);
        diary[0].CreatedBy.Should().Be(userId);
        diary[0].Source.Should().Be("system");
    }

    [Fact]
    public async Task Resume_Paused_ReactivatesAndAutoPausesOthersInNight()
    {
        // Arrange — create session 1 (Active) via the real handler so we get a real
        // GameNight envelope + game-night-session link row.
        var (userId, gameId1) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var first = await _createHandler!.Handle(
            BuildCreateCommand(userId, gameId1),
            TestCancellationToken);

        // #5165: the first game holds the night's slot (as if it had gone live) before it is paused. A direct create is
        // a draft, and since #5165 the resume of a draft leaves the night's game in progress alone: this test is about a
        // resume that takes its slot back.
        await PromoteLinkToInProgressAsync(first.SessionId);

        // Arrange — pause it through the production handler (also exercises the diary write).
        await _pauseHandler!.Handle(
            new PauseSessionCommand(first.SessionId, userId),
            TestCancellationToken);

        // Arrange — manually persist a SECOND Active session attached to the same GameNight.
        // We bypass CreateSessionCommandHandler here on purpose: the goal is to set up the
        // "two sessions in one night, one Paused + one Active" state and verify what Resume
        // does with it. Re-running CreateSession would also retrigger quota/KB checks that
        // are already covered by the T4 suite.
        _dbContext!.ChangeTracker.Clear();
        var secondSessionId = await SeedAdditionalActiveSessionInNightAsync(
            userId,
            gameId1,
            first.GameNightEventId);
        _dbContext.ChangeTracker.Clear();

        // Sanity check before resume.
        var beforeFirst = await _dbContext.SessionTrackingSessions
            .AsNoTracking()
            .FirstAsync(s => s.Id == first.SessionId, TestCancellationToken);
        var beforeSecond = await _dbContext.SessionTrackingSessions
            .AsNoTracking()
            .FirstAsync(s => s.Id == secondSessionId, TestCancellationToken);

        beforeFirst.Status.Should().Be(nameof(SessionStatus.Paused));
        beforeSecond.Status.Should().Be(nameof(SessionStatus.Active));

        // Act — resume the first session: handler must auto-pause the second one.
        await _resumeHandler!.Handle(
            new ResumeSessionCommand(first.SessionId, userId),
            TestCancellationToken);

        // Assert — first is Active, second was auto-paused.
        _dbContext.ChangeTracker.Clear();
        var afterFirst = await _dbContext.SessionTrackingSessions
            .AsNoTracking()
            .FirstAsync(s => s.Id == first.SessionId, TestCancellationToken);
        var afterSecond = await _dbContext.SessionTrackingSessions
            .AsNoTracking()
            .FirstAsync(s => s.Id == secondSessionId, TestCancellationToken);

        afterFirst.Status.Should().Be(nameof(SessionStatus.Active));
        afterSecond.Status.Should().Be(nameof(SessionStatus.Paused));

        // Assert — diary entries: session_resumed for first, session_paused (auto) for second.
        var resumedEvents = await _dbContext.SessionEvents
            .AsNoTracking()
            .Where(e => e.SessionId == first.SessionId && e.EventType == "session_resumed")
            .ToListAsync(TestCancellationToken);
        resumedEvents.Should().HaveCount(1);
        resumedEvents[0].GameNightId.Should().Be(first.GameNightEventId);

        var autoPauseEvents = await _dbContext.SessionEvents
            .AsNoTracking()
            .Where(e => e.SessionId == secondSessionId && e.EventType == "session_paused")
            .ToListAsync(TestCancellationToken);
        autoPauseEvents.Should().HaveCount(1);
        autoPauseEvents[0].Payload.Should().Contain("auto_pause_on_resume");

        // #5165: the links say the same. The resumed game holds the slot again; the auto-paused one gave it up to a
        // pause, so its own resume will take it back.
        var firstLink = await ReadLinkAsync(first.SessionId);
        firstLink.Status.Should().Be(nameof(GameNightSessionStatus.InProgress));
        firstLink.ReleasedByPause.Should().BeFalse();
        var secondLink = await ReadLinkAsync(secondSessionId);
        secondLink.Status.Should().Be(nameof(GameNightSessionStatus.Pending));
        secondLink.ReleasedByPause.Should().BeTrue();
    }

    /// <summary>
    /// #5165 — the link of the resumed session was read without tracking, and the assignment that takes the slot back
    /// reached nothing: after pause and resume the session was Active, its link Pending, and the night had no game in
    /// progress, so «Completa partita» answered 409 and another game of the night could go live.
    /// </summary>
    [Fact]
    [Trait("Issue", "5165")]
    public async Task PauseThenResume_OfAGameThatHeldTheSlot_TakesTheSlotBack()
    {
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var created = await _createHandler!.Handle(BuildCreateCommand(userId, gameId), TestCancellationToken);
        await PromoteLinkToInProgressAsync(created.SessionId);

        await _pauseHandler!.Handle(new PauseSessionCommand(created.SessionId, userId), TestCancellationToken);

        var paused = await ReadLinkAsync(created.SessionId);
        paused.Status.Should().Be(nameof(GameNightSessionStatus.Pending), "the pause frees the night's slot");
        paused.ReleasedByPause.Should().BeTrue("and says it did");

        _dbContext!.ChangeTracker.Clear();
        await _resumeHandler!.Handle(new ResumeSessionCommand(created.SessionId, userId), TestCancellationToken);

        var resumed = await ReadLinkAsync(created.SessionId);
        resumed.Status.Should().Be(nameof(GameNightSessionStatus.InProgress), "the resume takes the slot back");
        resumed.ReleasedByPause.Should().BeFalse();
    }

    /// <summary>
    /// #5165 — a draft (a link that was never InProgress) paused and resumed stays a draft. Taking the slot would have
    /// made it the night's game in progress without a go-live, and paused the game that was really being played.
    /// </summary>
    [Fact]
    [Trait("Issue", "5165")]
    public async Task PauseThenResume_OfADraft_LeavesItADraft_AndTheGameInProgressAlone()
    {
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var draft = await _createHandler!.Handle(BuildCreateCommand(userId, gameId), TestCancellationToken);
        await _pauseHandler!.Handle(new PauseSessionCommand(draft.SessionId, userId), TestCancellationToken);
        _dbContext!.ChangeTracker.Clear();
        var liveSessionId = await SeedAdditionalActiveSessionInNightAsync(userId, gameId, draft.GameNightEventId);
        _dbContext.ChangeTracker.Clear();

        await _resumeHandler!.Handle(new ResumeSessionCommand(draft.SessionId, userId), TestCancellationToken);

        _dbContext.ChangeTracker.Clear();
        (await _dbContext.SessionTrackingSessions.AsNoTracking().FirstAsync(s => s.Id == draft.SessionId, TestCancellationToken))
            .Status.Should().Be(nameof(SessionStatus.Active), "the session itself is resumed");
        var draftLink = await ReadLinkAsync(draft.SessionId);
        draftLink.Status.Should().Be(nameof(GameNightSessionStatus.Pending), "a draft does not become the game in progress");
        draftLink.ReleasedByPause.Should().BeFalse();

        (await ReadLinkAsync(liveSessionId)).Status.Should().Be(nameof(GameNightSessionStatus.InProgress),
            "the game the night has in progress keeps its slot");
        (await _dbContext.SessionTrackingSessions.AsNoTracking().FirstAsync(s => s.Id == liveSessionId, TestCancellationToken))
            .Status.Should().Be(nameof(SessionStatus.Active), "and is not paused for a draft");
    }

    /// <summary>
    /// #5165 with #5158 — the first commit of the resume fails and the strategy replays it. The link the failed attempt
    /// had already given the slot back is read again from the database, not taken from the tracker as the attempt left
    /// it, so the replay still takes the slot back.
    /// </summary>
    [Fact]
    [Trait("Issue", "5165")]
    public async Task Resume_WhoseFirstCommitFailed_StillTakesTheSlotBack()
    {
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var created = await _createHandler!.Handle(BuildCreateCommand(userId, gameId), TestCancellationToken);
        await PromoteLinkToInProgressAsync(created.SessionId);
        await _pauseHandler!.Handle(new PauseSessionCommand(created.SessionId, userId), TestCancellationToken);
        _dbContext!.ChangeTracker.Clear();

        _faults.Commit.Armed = true;
        await _resumeHandler!.Handle(new ResumeSessionCommand(created.SessionId, userId), TestCancellationToken);

        _faults.Commit.Tripped.Should().BeTrue("the first commit must have failed, or this proves nothing");
        var link = await ReadLinkAsync(created.SessionId);
        link.Status.Should().Be(nameof(GameNightSessionStatus.InProgress));
        link.ReleasedByPause.Should().BeFalse();
    }

    /// <summary>
    /// #5165 — the night's repository writes every column of an existing link when it saves the night. Without the
    /// mark in the aggregate and its mapping, a save of the night for any other reason between the pause and the resume
    /// would clear it, and the resume would no longer take the slot back.
    /// </summary>
    [Fact]
    [Trait("Issue", "5165")]
    public async Task ASaveOfTheNightBetweenPauseAndResume_KeepsTheMark()
    {
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var created = await _createHandler!.Handle(BuildCreateCommand(userId, gameId), TestCancellationToken);
        await PromoteLinkToInProgressAsync(created.SessionId);
        await _pauseHandler!.Handle(new PauseSessionCommand(created.SessionId, userId), TestCancellationToken);
        _dbContext!.ChangeTracker.Clear();

        var nights = new Api.BoundedContexts.GameManagement.Infrastructure.Persistence.GameNightEventRepository(
            _dbContext,
            _serviceProvider!.GetRequiredService<IDomainEventCollector>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Api.BoundedContexts.GameManagement.Infrastructure.Persistence.GameNightEventRepository>.Instance);
        var night = await nights.GetByIdAsync(created.GameNightEventId, TestCancellationToken);
        night.Should().NotBeNull();
        await nights.UpdateAsync(night!, TestCancellationToken);
        await _dbContext.SaveChangesAsync(TestCancellationToken);

        (await ReadLinkAsync(created.SessionId)).ReleasedByPause.Should().BeTrue();
    }

    /// <summary>Gives the session's link the night's slot, as a go-live does (#3866: set-based, the read is detached).</summary>
    private async Task PromoteLinkToInProgressAsync(Guid sessionId)
    {
        var promoted = await _dbContext!.GameNightSessions
            .Where(l => l.SessionId == sessionId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(l => l.Status, nameof(GameNightSessionStatus.InProgress))
                    .SetProperty(l => l.StartedAt, DateTimeOffset.UtcNow),
                TestCancellationToken);
        promoted.Should().Be(1, "the session's link must exist to hold the slot");
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<Api.Infrastructure.Entities.GameManagement.GameNightSessionEntity> ReadLinkAsync(Guid sessionId)
    {
        _dbContext!.ChangeTracker.Clear();
        return await _dbContext.GameNightSessions
            .AsNoTracking()
            .FirstAsync(l => l.SessionId == sessionId, TestCancellationToken);
    }

    /// <summary>
    /// #5158 — the strategy runs the work again after a transient failure. The session was read before the work,
    /// so the retry found the aggregate the failed attempt had already resumed, and <c>Resume()</c> refused it (not
    /// Paused, a 409): a resume that only needed its commit again failed. Every attempt now reads the session as it
    /// is stored.
    /// </summary>
    [Fact]
    [Trait("Issue", "5158")]
    public async Task Resume_WhoseFirstCommitFailed_ResumesTheSession()
    {
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var created = await _createHandler!.Handle(BuildCreateCommand(userId, gameId), TestCancellationToken);
        await _pauseHandler!.Handle(new PauseSessionCommand(created.SessionId, userId), TestCancellationToken);
        _dbContext!.ChangeTracker.Clear();

        _faults.Commit.Armed = true;
        await _resumeHandler!.Handle(new ResumeSessionCommand(created.SessionId, userId), TestCancellationToken);

        _faults.Commit.Tripped.Should().BeTrue("the first commit must have failed, or this proves nothing");
        _dbContext.ChangeTracker.Clear();
        var persisted = await _dbContext.SessionTrackingSessions
            .AsNoTracking()
            .FirstAsync(s => s.Id == created.SessionId, TestCancellationToken);
        persisted.Status.Should().Be(nameof(SessionStatus.Active));
        (await _dbContext.SessionEvents.AsNoTracking()
                .CountAsync(e => e.SessionId == created.SessionId && e.EventType == "session_resumed", TestCancellationToken))
            .Should().Be(1, "the failed attempt's diary row was rolled back; the retry writes its own");
    }

    /// <summary>
    /// Persists a fresh Active session inside the given GameNight for the given owner,
    /// reusing an existing SharedGame row (no need to duplicate game catalog plumbing).
    /// Mirrors the persistence shape produced by <see cref="CreateSessionCommandHandler"/>:
    /// SessionEntity (Active) + 1 owner ParticipantEntity + GameNightSessionEntity link.
    /// </summary>
    private async Task<Guid> SeedAdditionalActiveSessionInNightAsync(
        Guid userId,
        Guid sharedGameId,
        Guid gameNightEventId)
    {
        var sessionId = Guid.NewGuid();
        var sessionCode = Guid.NewGuid().ToString("N")
            .Substring(0, 6)
            .ToUpperInvariant();

        _dbContext!.SessionTrackingSessions.Add(new Api.Infrastructure.Entities.SessionTracking.SessionEntity
        {
            Id = sessionId,
            UserId = userId,
            GameId = sharedGameId,
            SessionCode = sessionCode,
            SessionType = nameof(SessionType.Generic),
            Status = nameof(SessionStatus.Active),
            SessionDate = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = userId,
            IsDeleted = false,
            Participants = new List<Api.Infrastructure.Entities.SessionTracking.ParticipantEntity>
            {
                new()
                {
                    Id = Guid.NewGuid(),
                    SessionId = sessionId,
                    UserId = userId,
                    DisplayName = "Owner",
                    IsOwner = true,
                    Role = Api.BoundedContexts.SessionTracking.Domain.Enums.ParticipantRole.Host,
                    JoinOrder = 1,
                    CreatedAt = DateTime.UtcNow
                }
            }
        });

        _dbContext.GameNightSessions.Add(new Api.Infrastructure.Entities.GameManagement.GameNightSessionEntity
        {
            Id = Guid.NewGuid(),
            GameNightEventId = gameNightEventId,
            SessionId = sessionId,
            GameId = sharedGameId,
            GameTitle = "SF21 Test Game",
            PlayOrder = 2,
            Status = Api.BoundedContexts.GameManagement.Domain.Enums.GameNightSessionStatus.InProgress.ToString(),
            StartedAt = DateTimeOffset.UtcNow
        });

        await _dbContext.SaveChangesAsync(TestCancellationToken);
        return sessionId;
    }

    [Fact]
    public async Task Pause_NonExistentSession_ThrowsNotFound()
    {
        var ex = await Assert.ThrowsAsync<NotFoundException>(
            () => _pauseHandler!.Handle(
                new PauseSessionCommand(Guid.NewGuid(), Guid.NewGuid()),
                TestCancellationToken));

        ex.Message.Should().Contain("not found");
    }

    [Fact]
    public async Task Pause_NotOwner_ThrowsForbidden()
    {
        // Arrange — owner creates a session.
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var createResult = await _createHandler!.Handle(
            BuildCreateCommand(userId, gameId),
            TestCancellationToken);

        var someoneElse = Guid.NewGuid();

        // Act / Assert
        await Assert.ThrowsAsync<ForbiddenException>(
            () => _pauseHandler!.Handle(
                new PauseSessionCommand(createResult.SessionId, someoneElse),
                TestCancellationToken));

        // Assert — session was NOT mutated.
        _dbContext!.ChangeTracker.Clear();
        var persisted = await _dbContext.SessionTrackingSessions
            .AsNoTracking()
            .FirstAsync(s => s.Id == createResult.SessionId, TestCancellationToken);
        persisted.Status.Should().Be(nameof(SessionStatus.Active));
    }

    private static CreateSessionCommand BuildCreateCommand(
        Guid userId,
        Guid gameId,
        Guid? gameNightEventId = null) =>
        new(
            UserId: userId,
            GameId: gameId,
            SessionType: nameof(SessionType.Generic),
            SessionDate: null,
            Location: null,
            Participants: new List<ParticipantDto>
            {
                new() { DisplayName = "Owner", IsOwner = true, UserId = userId }
            },
            GameNightEventId: gameNightEventId,
            GuestNames: null);

    // Issue #3157 C1 — the restored ix_game_night_sessions_unique_active partial unique
    // index must reject a second InProgress link in the same GameNight.
    // Epic #3188 Slice 3: a direct create now yields a DRAFT (Pending link), so we first flip
    // session1's link to InProgress to occupy the night's single live slot (as if it had gone
    // live); seeding a second InProgress link then violates the index.
    [Fact]
    public async Task RestoredUniqueIndex_RejectsSecondInProgressLinkInSameNight()
    {
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var first = await _createHandler!.Handle(BuildCreateCommand(userId, gameId), TestCancellationToken);
        _dbContext!.ChangeTracker.Clear();

        // Issue #3866: promoting the link used to be an assignment on the entity read back from the
        // context followed by SaveChangesAsync. With the production NoTracking default (PERF-06)
        // that read is DETACHED: the link stayed Pending, no InProgress slot existed, and the
        // partial unique index this test is about had nothing to reject.
        var promoted = await _dbContext.GameNightSessions
            .Where(l => l.SessionId == first.SessionId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.Status, nameof(Api.BoundedContexts.GameManagement.Domain.Enums.GameNightSessionStatus.InProgress)),
                TestCancellationToken);
        promoted.Should().Be(1, "the first session must hold the night's live slot");
        _dbContext.ChangeTracker.Clear();

        var act = async () => await SeedAdditionalActiveSessionInNightAsync(userId, gameId, first.GameNightEventId);

        // Assert the specific partial-unique-index violation (23505) so a future constraint
        // that trips first cannot produce a false green.
        var ex = await act.Should().ThrowAsync<DbUpdateException>();
        ex.Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
    }

    // Issue #3157 C1 — finalizing a session must close its game_night_sessions link so it does not
    // leave an orphaned open live slot that would block the restored unique index from admitting the
    // next session in the same night.
    //
    // Epic #3188 Slice 4 — RE-PURPOSED as the never-promoted DRAFT path. Post-Slice-3 a direct create
    // is born a DRAFT: the link is Pending (NOT InProgress) and the Session stays Active without ever
    // going live. This test pins that finalizing such a Session transitions its Pending draft link →
    // Completed (not orphaned Pending). The complementary live path (InProgress → Completed) is pinned
    // by Finalize_ClosesInProgressLiveLink_AfterGoLive below.
    //
    // Which guard fires: the FinalizeSessionCommandHandler up-front link-close WHERE clause (now
    // matching Pending || InProgress) governs — the tracking-Session finalize itself is status-driven
    // on Active/Paused (Session.Finalize), independent of the link status.
    [Fact]
    public async Task Finalize_ClosesInProgressLink()
    {
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var created = await _createHandler!.Handle(BuildCreateCommand(userId, gameId), TestCancellationToken);
        _dbContext!.ChangeTracker.Clear();

        // Precondition: the born link is a Pending DRAFT (never promoted to InProgress). This is the
        // Slice 3 born-status change that re-purposes this test onto the draft path.
        var draftLink = await _dbContext.GameNightSessions
            .AsNoTracking()
            .FirstAsync(l => l.SessionId == created.SessionId, TestCancellationToken);
        draftLink.Status.Should().Be(
            nameof(Api.BoundedContexts.GameManagement.Domain.Enums.GameNightSessionStatus.Pending));

        var ownerParticipantId = await _dbContext.Set<Api.Infrastructure.Entities.SessionTracking.ParticipantEntity>()
            .AsNoTracking()
            .Where(p => p.SessionId == created.SessionId)
            .Select(p => p.Id)
            .FirstAsync(TestCancellationToken);

        var finalizeHandler = BuildFinalizeHandler();

        await finalizeHandler.Handle(
            new FinalizeSessionCommand(created.SessionId, new Dictionary<Guid, int> { [ownerParticipantId] = 1 }, userId),
            TestCancellationToken);

        _dbContext.ChangeTracker.Clear();
        var link = await _dbContext.GameNightSessions
            .AsNoTracking()
            .FirstAsync(l => l.SessionId == created.SessionId, TestCancellationToken);
        link.Status.Should().Be(nameof(Api.BoundedContexts.GameManagement.Domain.Enums.GameNightSessionStatus.Completed));
    }

    // Epic #3188 Slice 4 — the complementary LIVE path: a session that went live (Slice 2 go-live
    // promotes the link Pending → InProgress) must still close InProgress → Completed on finalize.
    // We simulate go-live by flipping the link to InProgress directly (the go-live handler lives in a
    // separate slice), so this keeps explicit regression coverage of the original C1 behaviour now that
    // a direct create no longer yields an InProgress link.
    [Fact]
    public async Task Finalize_ClosesInProgressLiveLink_AfterGoLive()
    {
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);
        var created = await _createHandler!.Handle(BuildCreateCommand(userId, gameId), TestCancellationToken);
        _dbContext!.ChangeTracker.Clear();

        // Simulate go-live: promote the draft link Pending → InProgress.
        // #3866: set-based — an assignment on a detached read wrote nothing, so the "live" link
        // this test needs never existed and the finalize had a Pending link to close instead.
        var wentLive = await _dbContext.GameNightSessions
            .Where(l => l.SessionId == created.SessionId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(l => l.Status, nameof(Api.BoundedContexts.GameManagement.Domain.Enums.GameNightSessionStatus.InProgress))
                    .SetProperty(l => l.StartedAt, DateTimeOffset.UtcNow),
                TestCancellationToken);
        wentLive.Should().Be(1, "the draft link must exist before it can go live");
        _dbContext.ChangeTracker.Clear();

        var ownerParticipantId = await _dbContext.Set<Api.Infrastructure.Entities.SessionTracking.ParticipantEntity>()
            .AsNoTracking()
            .Where(p => p.SessionId == created.SessionId)
            .Select(p => p.Id)
            .FirstAsync(TestCancellationToken);

        var finalizeHandler = BuildFinalizeHandler();

        await finalizeHandler.Handle(
            new FinalizeSessionCommand(created.SessionId, new Dictionary<Guid, int> { [ownerParticipantId] = 1 }, userId),
            TestCancellationToken);

        _dbContext.ChangeTracker.Clear();
        var link = await _dbContext.GameNightSessions
            .AsNoTracking()
            .FirstAsync(l => l.SessionId == created.SessionId, TestCancellationToken);
        link.Status.Should().Be(nameof(Api.BoundedContexts.GameManagement.Domain.Enums.GameNightSessionStatus.Completed));
    }

    /// <summary>
    /// Builds a real <see cref="FinalizeSessionCommandHandler"/> over the integration DbContext.
    /// IScoreEntryRepository / ISessionSyncService are not registered by the integration service
    /// builder — mock them (these tests target the game_night_sessions link close, not scoring/SSE).
    /// The Session itself is the real persisted aggregate.
    /// </summary>
    private FinalizeSessionCommandHandler BuildFinalizeHandler()
    {
        var eventCollector = _serviceProvider!.GetRequiredService<IDomainEventCollector>();
        var unitOfWork = _serviceProvider.GetRequiredService<IUnitOfWork>();
        var sessionRepo = new SessionRepository(_dbContext!, eventCollector);
        var scoreRepoMock = new Mock<IScoreEntryRepository>();
        scoreRepoMock.Setup(r => r.GetBySessionIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ScoreEntry>());
        var syncMock = new Mock<ISessionSyncService>();
        syncMock.Setup(s => s.PublishEventAsync(It.IsAny<Guid>(), It.IsAny<INotification>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return new FinalizeSessionCommandHandler(
            sessionRepo,
            scoreRepoMock.Object,
            unitOfWork,
            syncMock.Object,
            _dbContext!,
            TimeProvider.System,
            new DiaryStreamService());
    }

    // Issue #3157 C2a — RE-PURPOSED for epic #3188 Slice 3 (D1 / #19).
    // Pre-Slice-3 premise (two direct-creates in one night race on the InProgress live-slot index →
    // one 409) NO LONGER HOLDS: after the born-Pending flip, a direct create yields a DRAFT (Pending
    // link, Session stays Active/not-live). Two direct-creates on the same night therefore BOTH make
    // Pending links and BOTH succeed — drafts coexist per night. The partial-unique live-slot index
    // only bites at go-live (an InProgress link), so the real max-1-live race is now covered by
    // Slice 2's GoLiveSessionConcurrencyTests. This test pins the coexistence invariant end-to-end.
    [Fact]
    public async Task CreateSession_SecondDirectCreateInSameNight_CoexistsAsDraft_No409()
    {
        var (userId, gameId) = await _fixture.SeedUserWithLibraryGameAndIndexedKbAsync(_dbContext!, vectorCount: 2);

        // First direct create → ad-hoc Published night + draft link 1 (Pending).
        var first = await _createHandler!.Handle(BuildCreateCommand(userId, gameId), TestCancellationToken);
        _dbContext!.ChangeTracker.Clear();

        // Second direct create attached to the SAME night → must NOT 409 (drafts coexist, #19).
        var second = await _createHandler.Handle(
            BuildCreateCommand(userId, gameId, first.GameNightEventId), TestCancellationToken);
        _dbContext.ChangeTracker.Clear();

        second.GameNightEventId.Should().Be(first.GameNightEventId);
        second.SessionId.Should().NotBe(first.SessionId);

        // Both links exist and are Pending — neither create promoted a session to live.
        var links = await _dbContext.GameNightSessions
            .AsNoTracking()
            .Where(l => l.GameNightEventId == first.GameNightEventId)
            .ToListAsync(TestCancellationToken);
        links.Should().HaveCount(2);
        links.Should().OnlyContain(l =>
            l.Status == nameof(Api.BoundedContexts.GameManagement.Domain.Enums.GameNightSessionStatus.Pending));
        links.Should().OnlyContain(l => l.StartedAt == null);

        // No InProgress link (the night's single live slot stays free) and the night stays Published.
        var night = await _dbContext.GameNightEvents
            .AsNoTracking()
            .FirstAsync(e => e.Id == first.GameNightEventId, TestCancellationToken);
        night.Status.Should().Be(
            nameof(Api.BoundedContexts.GameManagement.Domain.Enums.GameNightStatus.Published));
    }
}
