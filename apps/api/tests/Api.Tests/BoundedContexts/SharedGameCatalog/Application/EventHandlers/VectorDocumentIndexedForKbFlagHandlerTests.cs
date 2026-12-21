using Api.BoundedContexts.KnowledgeBase.Domain.Events;
using Api.BoundedContexts.SharedGameCatalog.Application.EventHandlers;
using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SharedGameCatalog.Application.EventHandlers;

/// <summary>
/// VectorDocumentIndexedForKbFlagHandler maintains <c>has_knowledge_base</c> on <c>shared_games</c> when a document is
/// indexed. #5280: it recomputes the flag from the source, in both directions, through
/// <see cref="ICatalogKbFlagProjection"/>; what the source says, the UPDATE and the evictions are tested on Postgres in
/// <c>CatalogKbFlagProjectionIntegrationTests</c>.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SharedGameCatalog")]
[Trait("Issue", "5280")]
public sealed class VectorDocumentIndexedForKbFlagHandlerTests
{
    private readonly Mock<ICatalogKbFlagProjection> _kbFlag = new();

    private VectorDocumentIndexedForKbFlagHandler Handler() =>
        new(_kbFlag.Object, NullLogger<VectorDocumentIndexedForKbFlagHandler>.Instance);

    [Fact]
    public async Task Handle_AnIndexedDocumentOfACatalogGame_RecomputesThatGamesFlag()
    {
        var sharedGameId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        await Handler().Handle(
            new VectorDocumentIndexedEvent(Guid.NewGuid(), Guid.NewGuid(), chunkCount: 42, sharedGameId: sharedGameId),
            cts.Token);

        _kbFlag.Verify(p => p.RecomputeAsync(sharedGameId, cts.Token), Times.Once);
        _kbFlag.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handle_ADocumentWithNoCatalogGame_RecomputesNothing(bool emptyId)
    {
        Guid? sharedGameId = emptyId ? Guid.Empty : null;

        await Handler().Handle(
            new VectorDocumentIndexedEvent(Guid.NewGuid(), Guid.NewGuid(), chunkCount: 5, sharedGameId: sharedGameId),
            CancellationToken.None);

        _kbFlag.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Handle_NullNotification_Throws()
    {
        var act = () => Handler().Handle(null!, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }
}
