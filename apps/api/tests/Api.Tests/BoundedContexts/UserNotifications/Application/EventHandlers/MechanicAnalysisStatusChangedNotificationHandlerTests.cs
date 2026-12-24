using Api.BoundedContexts.SharedGameCatalog.Domain.Aggregates;
using Api.BoundedContexts.SharedGameCatalog.Domain.Entities;
using Api.BoundedContexts.SharedGameCatalog.Domain.Enums;
using Api.BoundedContexts.SharedGameCatalog.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.BoundedContexts.UserNotifications.Application.EventHandlers;
using Api.BoundedContexts.UserNotifications.Application.Services;
using Api.BoundedContexts.UserNotifications.Domain.ValueObjects;
using Api.Infrastructure;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.UserNotifications.Application.EventHandlers;

/// <summary>
/// #5515: la notifica del cambio di stato di un'analisi va al creatore, e il creatore è NULL quando ha cancellato
/// l'account (chiave <c>SET NULL</c> su <c>mechanic_analyses.created_by</c>). Allora non c'è nessuno da avvisare: la
/// notifica si salta, senza eccezioni, e il rifiuto automatico che l'ha prodotta va avanti.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "UserNotifications")]
[Trait("Issue", "5515")]
public sealed class MechanicAnalysisStatusChangedNotificationHandlerTests : IDisposable
{
    private readonly MeepleAiDbContext _dbContext = TestDbContextFactory.CreateInMemoryDbContext();
    private readonly Mock<INotificationDispatcher> _dispatcher = new();
    private readonly Mock<IMechanicAnalysisRepository> _repository = new();

    public void Dispose() => _dbContext.Dispose();

    private MechanicAnalysisStatusChangedNotificationHandler CreateHandler() => new(
        _dbContext,
        _dispatcher.Object,
        _repository.Object,
        Mock.Of<ILogger<MechanicAnalysisStatusChangedNotificationHandler>>());

    private MechanicAnalysis StoredAnalysis(Guid? createdBy)
    {
        var analysis = MechanicAnalysis.Reconstitute(
            id: Guid.NewGuid(),
            sharedGameId: Guid.NewGuid(),
            pdfDocumentId: Guid.NewGuid(),
            promptVersion: "v1",
            status: MechanicAnalysisStatus.Rejected,
            createdBy: createdBy,
            createdAt: DateTime.UtcNow.AddHours(-3),
            reviewedBy: null,
            reviewedAt: DateTime.UtcNow,
            rejectionReason: "stale_draft_expired",
            totalTokensUsed: 0,
            estimatedCostUsd: 0m,
            modelUsed: "deepseek-chat",
            provider: "deepseek",
            costCapUsd: 1m,
            costCapOverrideAt: null,
            costCapOverrideBy: null,
            costCapOverrideReason: null,
            isSuppressed: false,
            suppressedAt: null,
            suppressedBy: null,
            suppressionReason: null,
            suppressionRequestedAt: null,
            suppressionRequestSource: null,
            claims: Array.Empty<MechanicClaim>());
        _repository
            .Setup(r => r.GetByIdAsync(analysis.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(analysis);
        return analysis;
    }

    private static MechanicAnalysisStatusChangedEvent AutomaticRejection(Guid analysisId) => new(
        analysisId,
        MechanicAnalysisStatus.Draft,
        MechanicAnalysisStatus.Rejected,
        actorId: null,
        note: "stale_draft_expired");

    [Fact]
    public async Task ACreatorWhoDeletedTheAccount_GetsNoNotification_AndNothingThrows()
    {
        var analysis = StoredAnalysis(createdBy: null);

        var act = () => CreateHandler().Handle(AutomaticRejection(analysis.Id), CancellationToken.None);

        await act.Should().NotThrowAsync("an analysis without its creator is a normal state after #5515");
        _dispatcher.Verify(
            d => d.DispatchAsync(It.IsAny<NotificationMessage>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// L'altra direzione: senza, la guardia potrebbe saltare ogni notifica e il test di sopra resterebbe verde.
    /// </summary>
    [Fact]
    public async Task ACreatorWhoIsStillThere_IsNotified_EvenWhenTheSystemMadeTheTransition()
    {
        var creator = Guid.NewGuid();
        var analysis = StoredAnalysis(createdBy: creator);

        await CreateHandler().Handle(AutomaticRejection(analysis.Id), CancellationToken.None);

        _dispatcher.Verify(
            d => d.DispatchAsync(
                It.Is<NotificationMessage>(m =>
                    m.RecipientUserId == creator && m.Type == NotificationType.MechanicAnalysisRejected),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
