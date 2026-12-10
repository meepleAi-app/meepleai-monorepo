using System.Diagnostics.Metrics;
using Api.BoundedContexts.DocumentProcessing.Application.Jobs;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Quartz;
using Xunit;

namespace Api.Tests.BoundedContexts.DocumentProcessing.Application.Jobs;

/// <summary>
/// Issue #2248 (epic #2242, Sub #6 Block B), #5280: the periodic reconcile of <c>has_knowledge_base</c>. A game it
/// raises is a broken event chain (SLO=0: Error and the drift counter); a game it lowers is expected (Information and
/// its own counter). What the source says, and the UPDATEs, are <see cref="ICatalogKbFlagProjection"/>'s, tested on
/// Postgres in <c>CatalogKbFlagProjectionIntegrationTests</c>.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "DocumentProcessing")]
[Trait("Issue", "5280")]
public sealed class KbFlagDriftAuditJobTests
{
    private const string DriftCounter = "meepleai.pdf.indexed.no.kb.flag.total";
    private const string LoweredCounter = "meepleai.catalog.kb.flag.lowered.total";

    private readonly Mock<ICatalogKbFlagProjection> _kbFlag = new();
    private readonly RecordingLogger _logger = new();

    private KbFlagDriftAuditJob CreateJob() => new(_kbFlag.Object, _logger);

    private void Reconciles(CatalogKbFlagReconciliation result) =>
        _kbFlag.Setup(p => p.ReconcileAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(result);

    private static IJobExecutionContext FakeContext(CancellationToken token = default)
    {
        var ctx = new Mock<IJobExecutionContext>();
        ctx.SetupGet(c => c.FireTimeUtc).Returns(DateTimeOffset.UtcNow);
        ctx.SetupGet(c => c.CancellationToken).Returns(token);
        ctx.SetupProperty(c => c.Result);
        return ctx.Object;
    }

    [Fact]
    public async Task Execute_NothingDrifted_LogsNoErrorAndCountsNothing()
    {
        Reconciles(CatalogKbFlagReconciliation.None);
        using var counters = new CounterRecorder();
        var context = FakeContext();

        await CreateJob().Execute(context);

        _logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Information);
        counters.Total(DriftCounter).Should().Be(0);
        counters.Total(LoweredCounter).Should().Be(0);
        context.Result.Should().BeEquivalentTo(new { RepairedGames = 0, LoweredGames = 0 });
    }

    [Fact]
    public async Task Execute_AGameItRaises_IsABrokenEventChain_ErrorAndTheSloCounter()
    {
        var game = Guid.NewGuid();
        Reconciles(new CatalogKbFlagReconciliation([game], 1, [], 0));
        using var counters = new CounterRecorder();
        var context = FakeContext();

        await CreateJob().Execute(context);

        counters.Total(DriftCounter).Should().Be(1);
        counters.Total(LoweredCounter).Should().Be(0);
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error)
            .Which.Message.Should().Contain("SLO=0").And.Contain(game.ToString());
        context.Result.Should().BeEquivalentTo(new { RepairedGames = 1, LoweredGames = 0 });
    }

    [Fact]
    public async Task Execute_AGameItLowers_IsExpected_InformationAndItsOwnCounter()
    {
        var game = Guid.NewGuid();
        Reconciles(new CatalogKbFlagReconciliation([], 0, [game], 1));
        using var counters = new CounterRecorder();
        var context = FakeContext();

        await CreateJob().Execute(context);

        counters.Total(LoweredCounter).Should().Be(1);
        counters.Total(DriftCounter).Should().Be(0, "lowering the flag is not a broken event chain");
        _logger.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information)
            .Which.Message.Should().Contain(game.ToString());
        context.Result.Should().BeEquivalentTo(new { RepairedGames = 0, LoweredGames = 1 });
    }

    [Fact]
    public async Task Execute_CountsWhatTheUpdatesChanged_NotWhatTheyFound()
    {
        // Two games found on each side, one of each fixed by another writer in between: the counters say what this
        // run changed.
        Reconciles(new CatalogKbFlagReconciliation([Guid.NewGuid(), Guid.NewGuid()], 1, [Guid.NewGuid(), Guid.NewGuid()], 1));
        using var counters = new CounterRecorder();

        await CreateJob().Execute(FakeContext());

        counters.Total(DriftCounter).Should().Be(1);
        counters.Total(LoweredCounter).Should().Be(1);
    }

    [Fact]
    public async Task Execute_PassesTheBoundAndTheJobsToken()
    {
        Reconciles(CatalogKbFlagReconciliation.None);
        using var cts = new CancellationTokenSource();

        await CreateJob().Execute(FakeContext(cts.Token));

        _kbFlag.Verify(p => p.ReconcileAsync(100, cts.Token), Times.Once);
    }

    [Fact]
    public async Task Execute_WhenTheReconcileThrows_DoesNotThrow_AndLogsTheError()
    {
        // Background job: an exception would make Quartz suspend the trigger.
        _kbFlag.Setup(p => p.ReconcileAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db down"));
        var context = FakeContext();

        var act = () => CreateJob().Execute(context);

        await act.Should().NotThrowAsync();
        _logger.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Exception != null);
        context.Result.Should().BeEquivalentTo(new { Error = "db down" });
    }

    private sealed class CounterRecorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly Dictionary<string, long> _totals = new(StringComparer.Ordinal);

        public CounterRecorder()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name is DriftCounter or LoweredCounter)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
            {
                lock (_totals)
                {
                    _totals[instrument.Name] = Total(instrument.Name) + value;
                }
            });
            _listener.Start();
        }

        public long Total(string name)
        {
            lock (_totals)
            {
                return _totals.TryGetValue(name, out var total) ? total : 0;
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    private sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private sealed class RecordingLogger : ILogger<KbFlagDriftAuditJob>
    {
        private readonly List<LogEntry> _entries = [];

        public IReadOnlyList<LogEntry> Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_entries)
            {
                _entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
            }
        }
    }
}
