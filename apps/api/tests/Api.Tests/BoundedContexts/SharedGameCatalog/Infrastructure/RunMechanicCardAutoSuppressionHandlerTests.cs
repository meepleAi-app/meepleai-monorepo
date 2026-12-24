using Api.BoundedContexts.SharedGameCatalog.Application.Commands.MechanicExtractor;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Infrastructure;

/// <summary>
/// La fixture di <see cref="RunMechanicCardAutoSuppressionHandlerTests"/>.
/// </summary>
/// <remarks>
/// <para>
/// #4050. Host condiviso per la classe, database fresco per test. Prima questa classe
/// costruiva l'host dentro il proprio <c>InitializeAsync</c>, che xUnit chiama una volta per
/// METODO: ~24s a test, contro ~0,1s per il clone del database.
/// </para>
/// </remarks>
public sealed class RunMechanicCardAutoSuppressionHandlerTestsHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "me534_handler");

/// <summary>
/// Integration tests for the #534 auto-suppression batch command, sent through the real MediatR pipeline:
/// threshold breach → suppress + audit + counters; AND-condition; count-floor; kill-switch; config override.
/// </summary>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("BoundedContext", "SharedGameCatalog")]
public sealed class RunMechanicCardAutoSuppressionHandlerTests
    : IClassFixture<RunMechanicCardAutoSuppressionHandlerTestsHostFixture>, IAsyncLifetime
{
    private readonly RunMechanicCardAutoSuppressionHandlerTestsHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private Guid _userId;

    public RunMechanicCardAutoSuppressionHandlerTests(RunMechanicCardAutoSuppressionHandlerTestsHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (_userId, _) = await TestSessionHelper.CreateUserSessionAsync(db, Guid.NewGuid());
    }

    // Host, client e database appartengono alla fixture.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<AutoSuppressionResult> RunAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        return await mediator.Send(new RunMechanicCardAutoSuppressionCommand());
    }

    [Fact]
    public async Task Breaching_Card_IsSuppressed_WithAudit_AndCounters()
    {
        Guid cardId;
        using (var scope = _factory.Services.CreateScope())
        {
            cardId = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(scope, _userId, negatives: 5, positives: 0);
        }

        var result = await RunAsync();

        result.Suppressed.Should().Be(1);
        using var read = _factory.Services.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var card = await db.MechanicCards.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == cardId);
        card.IsSuppressed.Should().BeTrue();
        card.SuppressedReason.Should().Contain("auto_feedback");
        card.ErrorReportsCount.Should().Be(5);
        // #5515: the suppression is the system's, and there is no system user.
        card.SuppressedBy.Should().BeNull();
        var audit = await db.MechanicCardAuditLog.AsNoTracking().Where(a => a.CardId == cardId).ToListAsync();
        audit.Should().ContainSingle().Which.ActorId.Should().BeNull();
    }

    /// <summary>
    /// #5515: the feedback goes with the account of who gave it. A card left with none keeps no old counters: they
    /// are reset, as the feedback that made them is gone.
    /// </summary>
    [Fact]
    public async Task ACardLeftWithoutFeedback_HasItsCountersReset()
    {
        Guid stale, untouched;
        using (var scope = _factory.Services.CreateScope())
        {
            stale = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(
                scope, _userId, negatives: 0, positives: 0, errorReportsCount: 6, feedbackScore: 0.25m);
            untouched = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(scope, _userId, negatives: 0, positives: 0);
        }

        var before = await ReadCardAsync(untouched);
        var result = await RunAsync();

        result.Should().BeEquivalentTo(new AutoSuppressionResult(1, 0), "only the card with counters is evaluated");
        var card = await ReadCardAsync(stale);
        card.ErrorReportsCount.Should().Be(0);
        card.FeedbackScore.Should().BeNull();
        card.IsSuppressed.Should().BeFalse();
        (await ReadCardAsync(untouched)).UpdatedAt.Should().Be(before.UpdatedAt, "a card already at zero is not written");
    }

    /// <summary>
    /// #5515: a suppressed card is recounted too, with feedback or without, and only its counters change: it stays
    /// suppressed, with its author and reason, and the threshold is not evaluated (no second suppression, no audit row).
    /// </summary>
    [Fact]
    public async Task ASuppressedCard_IsRecounted_AndStaysSuppressed()
    {
        Guid withFeedback, withoutFeedback;
        using (var scope = _factory.Services.CreateScope())
        {
            // 5 negatives, no positives: an active card with these would be suppressed.
            withFeedback = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(
                scope, _userId, negatives: 5, positives: 0, isSuppressed: true, errorReportsCount: 2, feedbackScore: 0.50m);
            withoutFeedback = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(
                scope, _userId, negatives: 0, positives: 0, isSuppressed: true, errorReportsCount: 3, feedbackScore: 0.10m);
        }

        var result = await RunAsync();

        result.Should().BeEquivalentTo(new AutoSuppressionResult(0, 0), "a suppressed card is not evaluated");
        var recounted = await ReadCardAsync(withFeedback);
        recounted.ErrorReportsCount.Should().Be(5);
        recounted.FeedbackScore.Should().Be(0m);
        var reset = await ReadCardAsync(withoutFeedback);
        reset.ErrorReportsCount.Should().Be(0);
        reset.FeedbackScore.Should().BeNull();
        foreach (var card in new[] { recounted, reset })
        {
            card.IsSuppressed.Should().BeTrue("nothing lifts a suppression but a republish");
            card.SuppressedBy.Should().Be(_userId);
            card.SuppressedReason.Should().Be(MechanicCardAutoSuppressionSeed.SeededSuppressionReason);
        }

        using var read = _factory.Services.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        (await db.MechanicCardAuditLog.CountAsync(a => a.CardId == withFeedback || a.CardId == withoutFeedback))
            .Should().Be(0);
    }

    /// <summary>
    /// #5515: the card the system suppressed is read back from the repository and saved again by the next runs, and
    /// its author stays NULL; a run with nothing to change does not write it.
    /// </summary>
    [Fact]
    public async Task ASystemSuppressedCard_KeepsNoAuthor_WhenRecountedAndSavedAgain()
    {
        Guid cardId;
        using (var scope = _factory.Services.CreateScope())
        {
            cardId = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(scope, _userId, negatives: 5, positives: 0);
        }

        (await RunAsync()).Suppressed.Should().Be(1);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            await MechanicCardAutoSuppressionSeed.AddFeedbackAsync(db, cardId, _userId, isPositive: false);
        }

        (await RunAsync()).Suppressed.Should().Be(0);
        var recounted = await ReadCardAsync(cardId);
        recounted.ErrorReportsCount.Should().Be(6, "the second run saved the card again");
        recounted.IsSuppressed.Should().BeTrue();
        recounted.SuppressedBy.Should().BeNull();

        await RunAsync();
        (await ReadCardAsync(cardId)).UpdatedAt.Should().Be(recounted.UpdatedAt, "nothing changed, nothing is written");
    }

    private async Task<Api.Infrastructure.Entities.SharedGameCatalog.MechanicCardEntity> ReadCardAsync(Guid cardId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.MechanicCards.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == cardId);
    }

    [Fact]
    public async Task TwoBreachingCards_BothSuppressed_AcrossLoopIterations()
    {
        Guid cardA, cardB;
        using (var scope = _factory.Services.CreateScope())
        {
            cardA = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(scope, _userId, negatives: 5, positives: 0);
            cardB = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(scope, _userId, negatives: 6, positives: 1);
        }

        var result = await RunAsync();

        result.Suppressed.Should().Be(2);
        using var read = _factory.Services.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var suppressed = await db.MechanicCards.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.Id == cardA || c.Id == cardB).ToListAsync();
        suppressed.Should().OnlyContain(c => c.IsSuppressed);
        // Each suppression writes exactly one audit row — no cross-iteration event/tracker leakage.
        (await db.MechanicCardAuditLog.CountAsync(a => a.CardId == cardA || a.CardId == cardB)).Should().Be(2);
    }

    [Fact]
    public async Task HighScore_Card_IsNotSuppressed_ButCountersUpdated()
    {
        Guid cardId;
        using (var scope = _factory.Services.CreateScope())
        {
            // 5 negatives / 10 positives → score 0.667 ≥ 0.5 threshold → AND fails.
            cardId = await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(scope, _userId, negatives: 5, positives: 10);
        }

        var result = await RunAsync();

        result.Suppressed.Should().Be(0);
        using var read = _factory.Services.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var card = await db.MechanicCards.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == cardId);
        card.IsSuppressed.Should().BeFalse();
        card.ErrorReportsCount.Should().Be(5);
    }

    [Fact]
    public async Task BelowCountThreshold_IsNotSuppressed()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(scope, _userId, negatives: 4, positives: 0); // 4 < 5
        }

        (await RunAsync()).Suppressed.Should().Be(0);
    }

    [Fact]
    public async Task KillSwitchDisabled_SuppressesNothing()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(scope, _userId, negatives: 5, positives: 0);
            await MechanicCardAutoSuppressionSeed.SetConfigAsync(db, "MechanicCard:AutoSuppressionEnabled", "false", "bool", _userId);
        }

        (await RunAsync()).Should().BeEquivalentTo(new AutoSuppressionResult(0, 0));
    }

    [Fact]
    public async Task ConfigOverride_LowersThreshold()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
            await MechanicCardAutoSuppressionSeed.CardWithFeedbackAsync(scope, _userId, negatives: 3, positives: 0);
            await MechanicCardAutoSuppressionSeed.SetConfigAsync(db, "MechanicCard:ErrorReportsThreshold", "3", "int", _userId);
        }

        (await RunAsync()).Suppressed.Should().Be(1);
    }
}
