using Api.BoundedContexts.KnowledgeBase.Application.SessionAssistant;
using Api.SharedKernel.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.SessionAssistant;

/// <summary>
/// #5420: la quota dei turni la leggono il turno e il pannello, ma un turno passato senza poterla verificare c'è
/// solo quando il turno è ammesso. Il warning e la metrica stanno lì: se li desse ogni lettura del pannello, il
/// contatore conterebbe turni che non esistono.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5420")]
public sealed class AssistantTurnQuotaTests
{
    private static readonly Guid Host = Guid.Parse("00000000-0000-0000-0000-0000000000b1");

    private readonly Mock<ITierEnforcementService> _tiers = new();
    private readonly Mock<ILogger<AssistantTurnQuota>> _logger = new();
    private readonly AssistantTurnQuota _sut;

    public AssistantTurnQuotaTests()
    {
        _sut = new AssistantTurnQuota(_tiers.Object, _logger.Object);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void TheCounterSays(int current, int max, bool readable) =>
        _tiers.Setup(t => t.CheckUsageAsync(Host, TierAction.SessionAgentQuery, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TierUsageCheck(current, max, readable, new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc)));

    private void VerifyWarnings(Times times) =>
        _logger.Verify(
            l => l.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    [Fact]
    public async Task ReadingAnUnreadableCounter_DoesNotWarn_BecauseNoTurnWentThroughYet()
    {
        TheCounterSays(current: 0, max: 30, readable: false);

        var check = await _sut.CheckAsync(Host, Ct);

        check.Exceeded.Should().BeFalse("un contatore che non si legge non ferma nessuno");
        VerifyWarnings(Times.Never());
    }

    /// <summary>
    /// Il listener è di processo, quindi vede anche i turni di altri test che girano insieme: si asserisce che
    /// questo c'è, non quanti sono.
    /// </summary>
    [Fact]
    public async Task AdmittingATurnWithAnUnreadableCounter_WarnsOnce_AndTheMetricCountsIt()
    {
        TheCounterSays(current: 0, max: 30, readable: false);
        var check = await _sut.CheckAsync(Host, Ct);
        long counted = 0;
        using var listener = new System.Diagnostics.Metrics.MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (string.Equals(instrument.Name, "meepleai.session_assistant.quota.unreadable", StringComparison.Ordinal))
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, _, _) => Interlocked.Add(ref counted, measurement));
        listener.Start();

        await _sut.CountAdmittedTurnAsync(check, Ct);

        VerifyWarnings(Times.Once());
        Interlocked.Read(ref counted).Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task AdmittingATurnWithAReadableCounter_CountsIt_WithoutWarning()
    {
        TheCounterSays(current: 3, max: 30, readable: true);
        var check = await _sut.CheckAsync(Host, Ct);

        await _sut.CountAdmittedTurnAsync(check, Ct);

        _tiers.Verify(t => t.RecordUsageAsync(Host, TierAction.SessionAgentQuery, It.IsAny<CancellationToken>()), Times.Once);
        VerifyWarnings(Times.Never());
    }
}
