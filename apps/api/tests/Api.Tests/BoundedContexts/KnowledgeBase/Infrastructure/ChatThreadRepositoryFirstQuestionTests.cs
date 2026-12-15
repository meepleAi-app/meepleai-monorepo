using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Infrastructure;

/// <summary>
/// #5367 (D9): la riga di «Le tue conversazioni» senza un titolo dato con Rinomina mostra la prima domanda. È la
/// prima domanda che si vede ancora, quindi la prima dell'utente non cancellata, letta dal testo del thread come
/// lo scrive il repository.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5367")]
public sealed class ChatThreadRepositoryFirstQuestionTests : IDisposable
{
    private readonly MeepleAiDbContext _db;

    public ChatThreadRepositoryFirstQuestionTests()
    {
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseInMemoryDatabase($"ChatThreadRepoFirstQuestion_{Guid.NewGuid()}")
            .Options;
        _db = new MeepleAiDbContext(
            options,
            new Mock<IMediator>().Object,
            new Mock<IDomainEventCollector>().Object);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task FirstQuestionOf_IsTheFirstUserMessageNotDeleted()
    {
        var userId = Guid.NewGuid();
        var thread = new ChatThread(Guid.NewGuid(), userId);
        var deleted = new ChatMessage("Q1", ChatMessage.UserRole, 1);
        thread.AddMessage(deleted);
        thread.AddMessage(new ChatMessage("A1", ChatMessage.AssistantRole, 2));
        thread.AddMessage(new ChatMessage("Q2", ChatMessage.UserRole, 3));
        thread.DeleteMessage(deleted.Id, userId);

        // Il testo come lo scrive il repository: le chiavi sono quelle del suo DTO di persistenza, non una copia.
        await new ChatThreadRepository(_db, new Mock<IDomainEventCollector>().Object).AddAsync(thread);
        await _db.SaveChangesAsync();
        var messagesJson = _db.ChatThreads.Single().MessagesJson;

        ChatThreadRepository.FirstQuestionOf(messagesJson).Should().Be("Q2");
    }

    [Fact]
    public void FirstQuestionOf_AnEmptyThread_IsNull()
    {
        ChatThreadRepository.FirstQuestionOf("[]").Should().BeNull();
    }

    [Fact]
    public void FirstQuestionOf_MalformedJson_IsNull()
    {
        // Una riga illeggibile perde il suo titolo di ripiego, non l'elenco intero.
        ChatThreadRepository.FirstQuestionOf("{").Should().BeNull();
    }
}
