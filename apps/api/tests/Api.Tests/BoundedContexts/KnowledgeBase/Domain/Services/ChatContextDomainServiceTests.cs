using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using FluentAssertions;
using Xunit;
using Api.Tests.Constants;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Domain.Services;

[Trait("Category", TestCategories.Unit)]
public class ChatContextDomainServiceTests
{
    private readonly ChatContextDomainService _service = new();

    // ========================================================================
    // BuildChatHistoryContext
    // ========================================================================

    [Fact]
    public void BuildChatHistoryContext_WithEmptyThread_ReturnsEmpty()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        var result = _service.BuildChatHistoryContext(thread);
        result.Should().BeEmpty();
    }

    [Fact]
    public void BuildChatHistoryContext_WithMessages_FormatsCorrectly()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        thread.AddUserMessage("First question");
        thread.AddAssistantMessage("First answer");

        var result = _service.BuildChatHistoryContext(thread);

        result.Should().Contain("Previous conversation:");
        result.Should().Contain("user: First question");
        result.Should().Contain("assistant: First answer");
    }

    [Fact]
    public void BuildChatHistoryContext_WithFewMessages_ReturnsAllVerbatim()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        for (int i = 0; i < ChatContextDomainService.VerbatimWindowSize; i++)
        {
            thread.AddUserMessage($"Message {i}");
        }

        var result = _service.BuildChatHistoryContext(thread);

        // All messages within verbatim window should be present
        result.Should().Contain("Message 0");
        result.Should().Contain($"Message {ChatContextDomainService.VerbatimWindowSize - 1}");
    }

    [Fact]
    public void BuildChatHistoryContext_BeyondWindow_KeepsOnlyRecentVerbatim()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        for (int i = 0; i < 15; i++)
        {
            thread.AddUserMessage($"Message {i}");
        }

        var result = _service.BuildChatHistoryContext(thread);

        // Most recent messages should be present (verbatim window = 6)
        result.Should().Contain("Message 14"); // Most recent
        result.Should().Contain("Message 9");  // 6th from end

        // Old messages outside verbatim window should NOT be present
        // (no summary exists, so they're just dropped)
        result.Should().NotContain("Message 0");
    }

    // #5265: the window walked the messages oldest first and stopped at the first one that did not fit the
    // budget, so it kept the oldest turns and dropped the most recent ones. Once long answers are saved, one
    // of them is enough to cut every later turn out of the history the model reads.

    [Fact]
    public void BuildChatHistoryContext_ALongAnswer_DoesNotDropTheMoreRecentTurns()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        thread.AddUserMessage("Prima domanda");
        thread.AddAssistantMessage(new string('x', 6000));
        thread.AddUserMessage("Seconda domanda");
        thread.AddAssistantMessage("Seconda risposta");

        var result = _service.BuildChatHistoryContext(thread);

        result.Should().Contain("user: Seconda domanda");
        result.Should().Contain("assistant: Seconda risposta");
        result.IndexOf("user: Seconda domanda", StringComparison.Ordinal)
            .Should().BeLessThan(result.IndexOf("assistant: Seconda risposta", StringComparison.Ordinal),
                "the history stays in chronological order");
        result.Should().Contain("assistant: xxx", "the long answer enters cut to what is left of the budget");
        result.Should().NotContain("Prima domanda", "the budget is spent before the oldest turn");
        VerbatimLength(result).Should().BeLessThanOrEqualTo(ChatContextDomainService.MaxVerbatimChars);
    }

    [Fact]
    public void BuildChatHistoryContext_OverTheBudget_KeepsTheMostRecentMessages()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        for (var i = 0; i < ChatContextDomainService.VerbatimWindowSize; i++)
        {
            thread.AddUserMessage($"Message {i} " + new string('m', 900));
        }

        var result = _service.BuildChatHistoryContext(thread);

        result.Should().Contain("Message 5 ", "the most recent message is the last one to drop");
        result.Should().Contain("Message 4 ");
        result.Should().NotContain("Message 0 ", "the oldest one is the first to go");
        VerbatimLength(result).Should().BeLessThanOrEqualTo(ChatContextDomainService.MaxVerbatimChars);
    }

    // The budget counts the message lines, without the header and the line breaks between them.
    private static int VerbatimLength(string history) =>
        history.Replace("Previous conversation:\n", string.Empty, StringComparison.Ordinal)
            .Split('\n')
            .Sum(line => line.Length);

    [Fact]
    public void BuildChatHistoryContext_WithSummary_IncludesBothSummaryAndRecent()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        for (int i = 0; i < 10; i++)
        {
            thread.AddUserMessage($"Message {i}");
        }

        thread.UpdateConversationSummary("The user asked about Catan setup rules and trading mechanics.");

        var result = _service.BuildChatHistoryContext(thread);

        result.Should().Contain("Conversation summary (earlier context):");
        result.Should().Contain("Catan setup rules");
        result.Should().Contain("Message 9"); // Most recent still verbatim
    }

    // ========================================================================
    // BuildChatHistoryContext before an answer (#5399): the history of «Continua»
    // ========================================================================
    //
    // A continuation goes on from the context of the answer it extends: the messages of the thread that came before
    // the question of that answer. That exchange is already in the thread, saved before the token was issued, and the
    // prompt of the continuation carries its question and the partial answer on their own.

    private static readonly DateTime At = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Saves «Question n?» and «Answer n.» the way the game chat does (<see cref="ChatThread.RecordExchange"/>).
    /// </summary>
    /// <returns>The answer.</returns>
    private static ChatMessage Exchange(ChatThread thread, int n) =>
        thread.RecordExchange($"Question {n}?", At.AddMinutes(n), $"Answer {n}.", At.AddMinutes(n).AddSeconds(5), [], null, null);

    /// <summary>A thread with <paramref name="count"/> exchanges.</summary>
    /// <returns>The thread and its answers, in order.</returns>
    private static (ChatThread Thread, List<ChatMessage> Answers) AThreadWithExchanges(int count)
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        var answers = Enumerable.Range(0, count).Select(n => Exchange(thread, n)).ToList();
        return (thread, answers);
    }

    [Fact]
    public void BuildChatHistoryContext_BeforeAnAnswer_StopsBeforeItsQuestion()
    {
        var (thread, answers) = AThreadWithExchanges(2);

        var history = _service.BuildChatHistoryContext(thread, before: answers[1].Id);

        history.Should().Be("Previous conversation:\nuser: Question 0?\nassistant: Answer 0.");
    }

    [Fact]
    public void BuildChatHistoryContext_BeforeTheFirstAnswer_IsEmpty()
    {
        var (thread, answers) = AThreadWithExchanges(2);

        _service.BuildChatHistoryContext(thread, before: answers[0].Id)
            .Should().BeEmpty("nothing came before the first question");
    }

    [Fact]
    public void BuildChatHistoryContext_BeforeAnAnswerNotInTheThread_UsesTheWholeThread()
    {
        // The truncated answer was not saved: the thread does not hold the exchange, and its history is all of it.
        var (thread, _) = AThreadWithExchanges(2);
        var whole = _service.BuildChatHistoryContext(thread);

        _service.BuildChatHistoryContext(thread, before: Guid.NewGuid()).Should().Be(whole);
        _service.BuildChatHistoryContext(thread, before: null).Should().Be(whole);
        whole.Should().Contain("assistant: Answer 1.");
    }

    [Fact]
    public void BuildChatHistoryContext_BeforeAnAnswer_OnALongThread_AppliesTheWindowToThePrefix()
    {
        var (thread, answers) = AThreadWithExchanges(8);

        var history = _service.BuildChatHistoryContext(thread, before: answers[6].Id);

        // The prefix is the first six exchanges: the window keeps their last six messages.
        history.Should().Be(
            "Previous conversation:\n" +
            "user: Question 3?\nassistant: Answer 3.\n" +
            "user: Question 4?\nassistant: Answer 4.\n" +
            "user: Question 5?\nassistant: Answer 5.");
    }

    [Fact]
    public void BuildChatHistoryContext_BeforeAnAnswer_KeepsASummaryOfTheMessagesBeforeTheCut()
    {
        // Summarized when the thread had six exchanges, exactly the prefix of the seventh answer: all of it is before
        // the cut.
        var (thread, answers) = AThreadWithExchanges(6);
        thread.UpdateConversationSummary("The setup of the game.");
        answers.Add(Exchange(thread, 6));
        answers.Add(Exchange(thread, 7));

        var history = _service.BuildChatHistoryContext(thread, before: answers[6].Id);

        history.Should().Be(
            "Conversation summary (earlier context):\nThe setup of the game.\n\n" +
            "Previous conversation:\n" +
            "user: Question 3?\nassistant: Answer 3.\n" +
            "user: Question 4?\nassistant: Answer 4.\n" +
            "user: Question 5?\nassistant: Answer 5.");
    }

    [Fact]
    public void BuildChatHistoryContext_BeforeAnAnswer_LeavesOutASummaryMadeAfterTheCut()
    {
        // Summarized after the answer being continued: the summary may tell the turns the continuation must not see.
        var (thread, answers) = AThreadWithExchanges(8);
        thread.UpdateConversationSummary("It covers the answer being continued.");

        var history = _service.BuildChatHistoryContext(thread, before: answers[6].Id);

        history.Should().NotContain("Conversation summary").And.NotContain("It covers the answer being continued.");
        history.Should().Be(
            "Previous conversation:\n" +
            "user: Question 3?\nassistant: Answer 3.\n" +
            "user: Question 4?\nassistant: Answer 4.\n" +
            "user: Question 5?\nassistant: Answer 5.",
            "the window still holds without the summary");
        _service.BuildChatHistoryContext(thread)
            .Should().Contain("It covers the answer being continued.", "a new question still reads the summary");
    }

    [Fact]
    public void BuildChatHistoryContext_BeforeAnAnswer_FollowsTheOrderOfTheThread_NotTheClock()
    {
        // The second question was asked while the first answer was being written: its clock is earlier than the
        // first answer's, its place in the thread is after it.
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        thread.RecordExchange("Question 0?", At, "Answer 0.", At.AddMinutes(5), [], null, null);
        thread.RecordExchange("Question 1?", At.AddMinutes(1), "Answer 1.", At.AddMinutes(6), [], null, null);
        var continued = thread.RecordExchange("Question 2?", At.AddMinutes(7), "Answer 2.", At.AddMinutes(8), [], null, null);

        _service.BuildChatHistoryContext(thread, before: continued.Id).Should().Be(
            "Previous conversation:\nuser: Question 0?\nassistant: Answer 0.\nuser: Question 1?\nassistant: Answer 1.");
    }

    [Fact]
    public void BuildChatHistoryContext_BeforeAnAnswer_OfAThreadReadBackFromTheDatabase()
    {
        // ChatThreadRepository reads a SequenceNumber of 0 as its position plus one: the first question and its answer
        // come back both numbered 1.
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        var firstAnswer = new ChatMessage("Answer 0.", ChatMessage.AssistantRole, 1, At.AddSeconds(5));
        var secondAnswer = new ChatMessage("Answer 1.", ChatMessage.AssistantRole, 3, At.AddMinutes(1).AddSeconds(5));
        thread.AddMessage(new ChatMessage("Question 0?", ChatMessage.UserRole, 1, At));
        thread.AddMessage(firstAnswer);
        thread.AddMessage(new ChatMessage("Question 1?", ChatMessage.UserRole, 2, At.AddMinutes(1)));
        thread.AddMessage(secondAnswer);

        _service.BuildChatHistoryContext(thread, before: firstAnswer.Id).Should().BeEmpty();
        _service.BuildChatHistoryContext(thread, before: secondAnswer.Id)
            .Should().Be("Previous conversation:\nuser: Question 0?\nassistant: Answer 0.");
    }

    // ========================================================================
    // GetMessagesToSummarize
    // ========================================================================

    [Fact]
    public void GetMessagesToSummarize_BelowThreshold_ReturnsEmpty()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        for (int i = 0; i < ChatContextDomainService.SummarizationThreshold - 1; i++)
        {
            thread.AddUserMessage($"Message {i}");
        }

        var result = _service.GetMessagesToSummarize(thread);
        result.Should().BeEmpty();
    }

    [Fact]
    public void GetMessagesToSummarize_AboveThreshold_ReturnsOlderMessages()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        for (int i = 0; i < 12; i++)
        {
            thread.AddUserMessage($"Message {i}");
        }

        var result = _service.GetMessagesToSummarize(thread);

        // Messages outside the verbatim window (12 - 6 = 6 messages)
        result.Should().NotBeEmpty();
        result.Should().Contain(m => m.Content == "Message 0");
        result.Should().NotContain(m => m.Content == "Message 11"); // Within window
    }

    [Fact]
    public void GetMessagesToSummarize_EmptyThread_ReturnsEmpty()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        var result = _service.GetMessagesToSummarize(thread);
        result.Should().BeEmpty();
    }

    // ========================================================================
    // ShouldIncludeChatHistory
    // ========================================================================

    [Fact]
    public void ShouldIncludeChatHistory_WithActiveThreadAndMessages_ReturnsTrue()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        thread.AddUserMessage("Test");
        _service.ShouldIncludeChatHistory(thread).Should().BeTrue();
    }

    [Fact]
    public void ShouldIncludeChatHistory_WithClosedThread_ReturnsFalse()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        thread.AddUserMessage("Test");
        thread.CloseThread();
        _service.ShouldIncludeChatHistory(thread).Should().BeFalse();
    }

    [Fact]
    public void ShouldIncludeChatHistory_WithEmptyThread_ReturnsFalse()
    {
        var thread = new ChatThread(Guid.NewGuid(), Guid.NewGuid());
        _service.ShouldIncludeChatHistory(thread).Should().BeFalse();
    }

    [Fact]
    public void ShouldIncludeChatHistory_WithNull_ReturnsFalse()
    {
        _service.ShouldIncludeChatHistory(null!).Should().BeFalse();
    }

    // ========================================================================
    // EnrichPromptWithHistory
    // ========================================================================

    [Fact]
    public void EnrichPromptWithHistory_WithHistory_CombinesCorrectly()
    {
        var question = "What is the rule?";
        var history = "Previous conversation:\nuser: How many players?\nassistant: 2-4 players";

        var result = _service.EnrichPromptWithHistory(question, history);

        result.Should().Contain(history);
        result.Should().Contain("Current question: What is the rule?");
    }

    [Fact]
    public void EnrichPromptWithHistory_WithoutHistory_ReturnsOriginal()
    {
        var question = "What is the rule?";
        var result = _service.EnrichPromptWithHistory(question, "");
        result.Should().Be(question);
    }

    [Fact]
    public void EnrichPromptWithHistory_WithEmptyQuestion_Throws()
    {
        var act = () => _service.EnrichPromptWithHistory("", "some history");
        act.Should().Throw<ArgumentException>();
    }

    // ========================================================================
    // ValidateGameContext
    // ========================================================================

    [Fact]
    public void ValidateGameContext_WithValidGuid_ReturnsTrue()
    {
        _service.ValidateGameContext(Guid.NewGuid()).Should().BeTrue();
    }

    [Fact]
    public void ValidateGameContext_WithEmpty_ReturnsFalse()
    {
        _service.ValidateGameContext(Guid.Empty).Should().BeFalse();
        _service.ValidateGameContext(null).Should().BeFalse();
    }

    // ========================================================================
    // BuildSystemPrompt (Issue #5260)
    // ========================================================================

    [Fact]
    public void BuildSystemPrompt_WithoutHistory_ReturnsBasePrompt()
    {
        var result = _service.BuildSystemPrompt("CatanTutor", hasConversationHistory: false);

        result.Should().Contain("CatanTutor");
        result.Should().Contain("board game AI assistant");
        result.Should().NotContain("Conversation Guidelines");
    }

    [Fact]
    public void BuildSystemPrompt_WithHistory_IncludesMultiTurnGuidelines()
    {
        var result = _service.BuildSystemPrompt("CatanTutor", hasConversationHistory: true);

        result.Should().Contain("CatanTutor");
        result.Should().Contain("Conversation Guidelines");
        result.Should().Contain("conversation history");
        result.Should().Contain("follow-up");
    }

    [Fact]
    public void BuildSystemPrompt_WithEmptyAgentName_Throws()
    {
        var act = () => _service.BuildSystemPrompt("", hasConversationHistory: false);
        act.Should().Throw<ArgumentException>();
    }

    // ========================================================================
    // BuildStructuredUserPrompt (Issue #5260)
    // ========================================================================

    [Fact]
    public void BuildStructuredUserPrompt_WithAllSections_IncludesAll()
    {
        var result = _service.BuildStructuredUserPrompt(
            "What are the rules?",
            "Page 5: Setup requires placing settlements...",
            "Previous conversation:\nuser: How many players?\nassistant: 2-4 players");

        result.Should().Contain("=== Game Documentation ===");
        result.Should().Contain("=== Conversation History ===");
        result.Should().Contain("=== Current Question ===");
        result.Should().Contain("What are the rules?");
        result.Should().Contain("Page 5: Setup requires");
        result.Should().Contain("How many players?");
    }

    [Fact]
    public void BuildStructuredUserPrompt_WithoutRagContext_ShowsNoContextNote()
    {
        var result = _service.BuildStructuredUserPrompt(
            "What about trading?",
            null,
            "Previous conversation:\nuser: How to setup?\nassistant: Place settlements.");

        result.Should().NotContain("=== Game Documentation ===");
        result.Should().Contain("=== Conversation History ===");
        result.Should().Contain("=== Current Question ===");
        result.Should().Contain("No relevant context found");
    }

    [Fact]
    public void BuildStructuredUserPrompt_WithoutHistory_OmitsHistorySection()
    {
        var result = _service.BuildStructuredUserPrompt(
            "First question about Catan",
            "Page 1: Catan is a board game...",
            null);

        result.Should().Contain("=== Game Documentation ===");
        result.Should().NotContain("=== Conversation History ===");
        result.Should().Contain("=== Current Question ===");
    }

    [Fact]
    public void BuildStructuredUserPrompt_OnlyQuestion_MinimalPrompt()
    {
        var result = _service.BuildStructuredUserPrompt("Hello", null, null);

        result.Should().Contain("=== Current Question ===");
        result.Should().Contain("Hello");
        result.Should().NotContain("=== Game Documentation ===");
        result.Should().NotContain("=== Conversation History ===");
    }

    [Fact]
    public void BuildStructuredUserPrompt_EmptyQuestion_Throws()
    {
        var act = () => _service.BuildStructuredUserPrompt("", "rag", "history");
        act.Should().Throw<ArgumentException>();
    }

    // ========================================================================
    // BuildSystemPrompt (typology-aware overload) — Issue #5278
    // Typology was removed in AgentSystemSimplification — overload delegates to base.
    // ========================================================================

    [Fact]
    public void BuildSystemPrompt_WithTypology_DelegatesToBasePrompt()
    {
        var prompt = _service.BuildSystemPrompt("TestAgent", "Tutor", "Catan", hasConversationHistory: false);
        prompt.Should().Contain("TestAgent");
        prompt.Should().Contain("board game AI assistant");
    }

    [Fact]
    public void BuildSystemPrompt_WithNullTypology_DelegatesToBasePrompt()
    {
        var prompt = _service.BuildSystemPrompt("TestAgent", null, "Catan", hasConversationHistory: false);
        prompt.Should().Contain("TestAgent");
        prompt.Should().Contain("board game AI assistant");
    }

    [Fact]
    public void BuildSystemPrompt_OldOverload_StillWorks()
    {
        var prompt = _service.BuildSystemPrompt("TestAgent", hasConversationHistory: false);
        prompt.Should().Contain("TestAgent");
    }

    [Fact]
    public void BuildSystemPrompt_TypologyOverload_WithHistory_IncludesGuidelines()
    {
        var prompt = _service.BuildSystemPrompt("Agent", "Tutor", "TestGame", hasConversationHistory: true);
        prompt.Should().Contain("Conversation Guidelines");
        prompt.Should().Contain("follow-up");
    }
}

