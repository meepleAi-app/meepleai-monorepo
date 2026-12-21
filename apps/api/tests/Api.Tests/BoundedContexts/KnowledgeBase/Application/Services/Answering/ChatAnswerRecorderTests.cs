using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services.Answering;

/// <summary>
/// #5367 (D1, A-8): il registro salva domanda e risposta nel thread di chi chiede, sullo stesso gioco, e la risposta
/// intera dopo «Continua». Rilegge il thread al salvataggio: un thread di un altro, di un altro gioco o senza gioco,
/// dell'assistente in partita, chiuso o sparito non riceve niente, e lo dice con un log informativo, non con un
/// errore. Un guasto del salvataggio dà null; l'annullamento risale. Che il salvataggio avvenga in uno scope suo, e
/// che un tentativo fallito non resti alla richiesta, lo prova <c>ChatAnswerRecorderFailedSaveIntegrationTests</c>.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
public sealed class ChatAnswerRecorderTests : IDisposable
{
    private static readonly Guid UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OtherUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid GameId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OtherGameId = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid ProfileVersionId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid PdfA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid PdfB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid PdfC = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    private static readonly DateTime AskedAt = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime AnsweredAt = new(2026, 12, 14, 10, 0, 9, DateTimeKind.Utc);

    private const string Question = "Quante carte si pescano a inizio turno?";
    private const string Answer = "Se ne pescano due, poi si scarta.";

    private readonly Mock<IChatThreadRepository> _threads = new();
    private readonly Mock<IUnitOfWork> _unitOfWork = new();
    private readonly Mock<ILogger<ChatAnswerRecorder>> _logger = new();

    /// <summary>Gli scope da cui il registro prende il repository e l'unità di lavoro: qui danno i due doppi.</summary>
    private readonly ServiceProvider _services;

    public ChatAnswerRecorderTests()
    {
        _services = new ServiceCollection()
            .AddScoped(_ => _threads.Object)
            .AddScoped(_ => _unitOfWork.Object)
            .BuildServiceProvider();
    }

    public void Dispose() => _services.Dispose();

    private ChatAnswerRecorder CreateRecorder() =>
        new(_services.GetRequiredService<IServiceScopeFactory>(), _logger.Object);

    private static ChatThread ThreadOf(Guid userId, Guid? gameId, Guid? liveSessionId = null) =>
        new(Guid.NewGuid(), userId, gameId, liveSessionId: liveSessionId);

    /// <summary>Il thread che il repository restituisce quando il registro lo rilegge.</summary>
    private ChatThread Stored(ChatThread thread)
    {
        _threads.Setup(r => r.GetByIdAsync(thread.Id, It.IsAny<CancellationToken>())).ReturnsAsync(thread);
        return thread;
    }

    private static ChatAnswerToRecord AnswerIn(Guid threadId) =>
        new(threadId, UserId, GameId, Question, AskedAt, Answer, AnsweredAt,
            [new AnswerReference(PdfA, 3)], ProfileVersionId, "it");

    /// <summary>Un thread di chi chiede con uno scambio già salvato; la risposta porta due riferimenti.</summary>
    private static (ChatThread Thread, ChatMessage Answer) ThreadWithAnExchange()
    {
        var thread = ThreadOf(UserId, GameId);
        var answer = thread.RecordExchange(
            Question, AskedAt, "Se ne pescano", AnsweredAt,
            [new AnswerReference(PdfA, 3), new AnswerReference(PdfB, 7)], ProfileVersionId, "it");
        return (thread, answer);
    }

    private void VerifyNothingSaved()
    {
        _threads.Verify(r => r.UpdateAsync(It.IsAny<ChatThread>(), It.IsAny<CancellationToken>()), Times.Never);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private void VerifyLogged(LogLevel level, Times times) =>
        _logger.Verify(
            l => l.Log(
                level,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

    /// <summary>
    /// Un thread che non riceve lo scambio è un caso previsto: un log informativo, nessun errore. Senza questa
    /// asserzione un controllo mancante non si vedrebbe, perché il dominio rifiuta da sé un thread chiuso o un
    /// messaggio che non è una risposta, e il guasto finirebbe nel ramo degli errori con lo stesso null.
    /// </summary>
    private void VerifyRefusedAsExpected()
    {
        VerifyNothingSaved();
        VerifyLogged(LogLevel.Information, Times.Once());
        VerifyLogged(LogLevel.Error, Times.Never());
    }

    [Fact]
    public async Task RecordAnswerAsync_OnTheAskersThread_SavesQuestionAndAnswer()
    {
        var thread = Stored(ThreadOf(UserId, GameId));
        var calls = new List<string>();
        ChatThread? saved = null;
        _threads.Setup(r => r.UpdateAsync(It.IsAny<ChatThread>(), It.IsAny<CancellationToken>()))
            .Callback<ChatThread, CancellationToken>((t, _) =>
            {
                saved = t;
                calls.Add("update");
            })
            .Returns(Task.CompletedTask);
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("save"))
            .ReturnsAsync(1);

        var result = await CreateRecorder().RecordAnswerAsync(AnswerIn(thread.Id), TestContext.Current.CancellationToken);

        saved.Should().BeSameAs(thread);
        saved!.Messages.Should().HaveCount(2);
        var (asked, answered) = (saved.Messages[0], saved.Messages[1]);
        asked.IsUserMessage.Should().BeTrue();
        asked.Content.Should().Be(Question);
        asked.Timestamp.Should().Be(AskedAt);
        answered.IsAssistantMessage.Should().BeTrue();
        answered.Content.Should().Be(Answer);
        answered.Timestamp.Should().Be(AnsweredAt);
        answered.References.Should().Equal(new AnswerReference(PdfA, 3));
        answered.ProfileVersionId.Should().Be(ProfileVersionId);
        answered.Language.Should().Be("it");

        result.Should().NotBeNull();
        result!.AnswerMessageId.Should().Be(answered.Id);
        result.References.Should().Equal(new AnswerReference(PdfA, 3));

        _threads.Verify(r => r.UpdateAsync(thread, It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        calls.Should().Equal("update", "save");
    }

    [Fact]
    public async Task RecordAnswerAsync_OnAThreadOfAnotherUser_SavesNothing()
    {
        var thread = Stored(ThreadOf(OtherUserId, GameId));

        var result = await CreateRecorder().RecordAnswerAsync(AnswerIn(thread.Id), TestContext.Current.CancellationToken);

        result.Should().BeNull();
        thread.Messages.Should().BeEmpty();
        VerifyRefusedAsExpected();
    }

    [Fact]
    public async Task RecordAnswerAsync_OnAThreadOfAnotherGame_SavesNothing()
    {
        var thread = Stored(ThreadOf(UserId, OtherGameId));

        var result = await CreateRecorder().RecordAnswerAsync(AnswerIn(thread.Id), TestContext.Current.CancellationToken);

        result.Should().BeNull();
        thread.Messages.Should().BeEmpty();
        VerifyRefusedAsExpected();
    }

    [Fact]
    public async Task RecordAnswerAsync_OnAThreadWithoutAGame_SavesNothing()
    {
        // ChatThreadHistoryPolicy.WhyNot lascia passare un thread senza gioco: la sua storia può accompagnare ogni
        // domanda del proprietario. La chat del gioco però non salva fuori dal thread del suo gioco.
        var thread = Stored(ThreadOf(UserId, gameId: null));
        ChatThreadHistoryPolicy.WhyNot(thread, UserId, GameId).Should().BeNull();

        var result = await CreateRecorder().RecordAnswerAsync(AnswerIn(thread.Id), TestContext.Current.CancellationToken);

        result.Should().BeNull();
        thread.Messages.Should().BeEmpty();
        VerifyRefusedAsExpected();
    }

    [Fact]
    public async Task RecordAnswerAsync_OnAnInGameAssistantThread_SavesNothing()
    {
        // Anche sullo stesso gioco: il thread dell'assistente in partita lo scrive solo l'assistente.
        var thread = Stored(ThreadOf(UserId, GameId, liveSessionId: Guid.NewGuid()));

        var result = await CreateRecorder().RecordAnswerAsync(AnswerIn(thread.Id), TestContext.Current.CancellationToken);

        result.Should().BeNull();
        thread.Messages.Should().BeEmpty();
        VerifyRefusedAsExpected();
    }

    [Fact]
    public async Task RecordAnswerAsync_OnAClosedThread_SavesNothing()
    {
        var thread = ThreadOf(UserId, GameId);
        thread.CloseThread();
        Stored(thread);

        var result = await CreateRecorder().RecordAnswerAsync(AnswerIn(thread.Id), TestContext.Current.CancellationToken);

        result.Should().BeNull();
        thread.Messages.Should().BeEmpty();
        VerifyRefusedAsExpected();
    }

    [Fact]
    public async Task RecordAnswerAsync_OnAThreadThatIsGone_SavesNothing()
    {
        // Cancellato durante lo stream: non si salva, e il thread non si ricrea.
        var threadId = Guid.NewGuid();
        _threads.Setup(r => r.GetByIdAsync(threadId, It.IsAny<CancellationToken>())).ReturnsAsync((ChatThread?)null);

        var result = await CreateRecorder().RecordAnswerAsync(AnswerIn(threadId), TestContext.Current.CancellationToken);

        result.Should().BeNull();
        _threads.Verify(r => r.AddAsync(It.IsAny<ChatThread>(), It.IsAny<CancellationToken>()), Times.Never);
        VerifyRefusedAsExpected();
    }

    [Fact]
    public async Task RecordAnswerAsync_WhenTheSaveFails_ReturnsNull()
    {
        // La risposta è già stata letta: un guasto del salvataggio non deve farla sparire con un errore.
        var thread = Stored(ThreadOf(UserId, GameId));
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateException("the row is gone"));

        // Un'eccezione che uscisse di qui farebbe fallire il test: l'assenza di un throw è asserita dall'await.
        var result = await CreateRecorder().RecordAnswerAsync(AnswerIn(thread.Id), TestContext.Current.CancellationToken);

        result.Should().BeNull();
        VerifyLogged(LogLevel.Error, Times.Once());
    }

    [Fact]
    public async Task RecordAnswerAsync_WhenCancelled_Throws()
    {
        var thread = Stored(ThreadOf(UserId, GameId));
        _unitOfWork.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var act = () => CreateRecorder().RecordAnswerAsync(AnswerIn(thread.Id), TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<OperationCanceledException>();
        VerifyLogged(LogLevel.Error, Times.Never());
    }

    [Fact]
    public async Task RecordContinuationAsync_ReplacesTheAnswer_AndAddsTheNewReferences()
    {
        var (thread, answer) = ThreadWithAnExchange();
        Stored(thread);
        const string whole = "Se ne pescano due, poi si scarta una carta.";
        var continuation = new ContinuationToRecord(
            thread.Id, UserId, GameId, answer.Id, whole,
            [new AnswerReference(PdfB, 7), new AnswerReference(PdfC, 1)]);

        var result = await CreateRecorder().RecordContinuationAsync(continuation, TestContext.Current.CancellationToken);

        thread.Messages.Should().HaveCount(2);
        var continued = thread.Messages[1];
        continued.Id.Should().Be(answer.Id);
        continued.Content.Should().Be(whole);
        var all = new[] { new AnswerReference(PdfA, 3), new AnswerReference(PdfB, 7), new AnswerReference(PdfC, 1) };
        continued.References.Should().Equal(all);

        // Il Complete della continuazione porta l'insieme salvato: i riferimenti di prima e i nuovi, in ordine.
        result.Should().NotBeNull();
        result!.AnswerMessageId.Should().Be(answer.Id);
        result.References.Should().Equal(all);

        _threads.Verify(r => r.UpdateAsync(thread, It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWork.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("the question")]
    [InlineData("an id that is not in the thread")]
    [InlineData("a deleted answer")]
    [InlineData("an invalidated answer")]
    public async Task RecordContinuationAsync_OfAMessageThatIsNotAnAnswerOfTheThread_SavesNothing(string target)
    {
        var (thread, answer) = ThreadWithAnExchange();
        var question = thread.Messages[0];
        Stored(thread);
        var messageId = target switch
        {
            "the question" => question.Id,
            "an id that is not in the thread" => Guid.NewGuid(),
            "a deleted answer" => answer.Id,
            "an invalidated answer" => answer.Id,
            _ => throw new ArgumentOutOfRangeException(nameof(target), target, null),
        };
        if (target == "a deleted answer")
        {
            thread.DeleteMessage(answer.Id, UserId);
        }
        else if (target == "an invalidated answer")
        {
            // Una domanda modificata invalida le risposte che la seguono.
            thread.UpdateMessage(question.Id, "Quante carte si pescano, davvero?", UserId);
        }

        var contentBefore = thread.Messages.Select(m => m.Content).ToList();
        var continuation = new ContinuationToRecord(
            thread.Id, UserId, GameId, messageId, "Se ne pescano due, poi si scarta.",
            [new AnswerReference(PdfC, 1)]);

        var result = await CreateRecorder().RecordContinuationAsync(continuation, TestContext.Current.CancellationToken);

        result.Should().BeNull();
        thread.Messages.Select(m => m.Content).Should().Equal(contentBefore);
        VerifyRefusedAsExpected();
    }
}
