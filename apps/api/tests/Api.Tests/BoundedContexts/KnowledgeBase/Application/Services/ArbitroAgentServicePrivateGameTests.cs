using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.GameManagement.Domain.Services;
using Api.BoundedContexts.GameManagement.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.Services.ContextEngineering;
using Api.Services;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// #5315 — l'arbitro su una sessione di un gioco privato.
/// </summary>
/// <remarks>
/// Una sessione su un gioco privato ha <c>GameId</c> nullo. Stato di gioco, regole strutturate (RuleSpec) e FAQ
/// dei conflitti esistono solo per i giochi del catalogo: l'arbitro risponde «incerto» senza cercarli e senza
/// chiamare il modello, invece di cadere su un <c>GameId</c> che non c'è.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5315")]
public sealed class ArbitroAgentServicePrivateGameTests
{
    [Fact]
    public async Task ValidateMoveAsync_OnPrivateGameSession_IsUncertain_AndAsksNothingAboutTheGame()
    {
        using var context = TestDbContextFactory.CreateInMemoryDbContext();
        var snapshots = new Mock<IAgentGameStateSnapshotRepository>(MockBehavior.Strict);
        var faqs = new Mock<IRuleConflictFaqRepository>(MockBehavior.Strict);
        var llm = new Mock<ILlmService>(MockBehavior.Strict);
        var service = new ArbitroAgentService(
            new GameStateSource(snapshots.Object, Mock.Of<ITokenEstimator>()),
            new MoveValidationDomainService(context, Mock.Of<ILogger<MoveValidationDomainService>>()),
            faqs.Object,
            llm.Object,
            Mock.Of<ILogger<ArbitroAgentService>>(),
            TimeProvider.System,
            Mock.Of<IUnitOfWork>());

        var session = new GameSession(
            Guid.NewGuid(), gameId: null, [new SessionPlayer("Alice", 1, "Red")], privateGameId: Guid.NewGuid());
        session.Start();

        var result = await service.ValidateMoveAsync(
            session, new Move("Alice", "roll dice"), TestContext.Current.CancellationToken);

        result.Decision.Should().Be("UNCERTAIN");
        result.Confidence.Should().Be(0.0);
        // I doppi sono Strict: una qualunque chiamata a stato, FAQ o modello avrebbe già fatto fallire il test.
        snapshots.VerifyNoOtherCalls();
        faqs.VerifyNoOtherCalls();
        llm.VerifyNoOtherCalls();
    }
}
