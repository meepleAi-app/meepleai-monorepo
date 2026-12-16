using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Services;

/// <summary>
/// Domain service for managing chat context in RAG queries.
/// Handles game-specific context filtering, chat history integration,
/// and sliding window strategy with progressive summarization.
/// Issue #857: Chat history context
/// Issue #5259: Sliding window + conversation summarization
/// </summary>
internal class ChatContextDomainService
{
    /// <summary>Maximum number of recent messages kept verbatim in the prompt.</summary>
    internal const int VerbatimWindowSize = 6;

    /// <summary>Maximum characters for the verbatim message section.</summary>
    internal const int MaxVerbatimChars = 3000;

    /// <summary>Maximum characters for the conversation summary section.</summary>
    internal const int MaxSummaryChars = 500;

    /// <summary>
    /// Message count threshold that triggers summarization of older messages.
    /// Below this threshold, all messages are kept verbatim.
    /// </summary>
    internal const int SummarizationThreshold = 8;

    /// <summary>
    /// Filters search results by game context from chat thread.
    /// Ensures RAG results are relevant to the thread's game.
    /// </summary>
    public virtual List<SearchResult> FilterByGameContext(
        List<SearchResult> results,
        Guid gameId)
    {
        if (gameId == Guid.Empty)
            throw new ArgumentException("GameId cannot be empty", nameof(gameId));

        return results;
    }

    /// <summary>
    /// Builds chat history context using sliding window strategy.
    /// For short conversations: all messages verbatim.
    /// For long conversations: summary of older messages + recent messages verbatim.
    /// </summary>
    public virtual string BuildChatHistoryContext(ChatThread thread) => BuildChatHistoryContext(thread, before: null);

    /// <summary>
    /// #5399: the history of the thread as the answer <paramref name="before"/> was asked for, which is what «Continua»
    /// goes on from. The exchange it continues is already in the thread, saved before the token was issued, and the
    /// prompt carries its question and the partial answer on their own: the history is the messages before the question
    /// of that answer, in the order of the thread (<see cref="ChatMessage.SequenceNumber"/>), with the same window. The
    /// summary stays only if it was made before the cut, otherwise it would tell turns that came after it. When
    /// <paramref name="before"/> is null, or names no message of the thread (an answer that was not saved), the history
    /// is the whole thread, as <see cref="BuildChatHistoryContext(ChatThread)"/>.
    /// </summary>
    public virtual string BuildChatHistoryContext(ChatThread thread, Guid? before)
    {
        ArgumentNullException.ThrowIfNull(thread);

        if (before is { } answerId && thread.GetMessageById(answerId) is { } answer)
        {
            // The question of the answer is the last one before it. Without one, the cut is the answer itself.
            var cut = thread.Messages
                .Where(m => m.IsUserMessage && m.SequenceNumber < answer.SequenceNumber)
                .Select(m => (int?)m.SequenceNumber)
                .Max() ?? answer.SequenceNumber;
            var prefix = thread.Messages
                .Where(m => m.SequenceNumber < cut)
                .OrderBy(m => m.SequenceNumber)
                .ToList();

            // LastSummarizedMessageCount is how many messages the thread had when it was summarized.
            var summaryBeforeTheCut = thread.LastSummarizedMessageCount <= prefix.Count
                ? thread.ConversationSummary
                : null;
            return BuildHistory(prefix, summaryBeforeTheCut);
        }

        if (thread.IsEmpty)
            return string.Empty;

        var allMessages = thread.Messages
            .OrderBy(m => m.Timestamp)
            .ToList();

        return BuildHistory(allMessages, thread.ConversationSummary);
    }

    /// <summary>
    /// The sliding window over <paramref name="allMessages"/>, oldest first, after the summary when they are many.
    /// </summary>
    private static string BuildHistory(IReadOnlyList<ChatMessage> allMessages, string? conversationSummary)
    {
        // Short conversation: all messages verbatim
        if (allMessages.Count <= VerbatimWindowSize)
        {
            return FormatVerbatimMessages(allMessages);
        }

        // Long conversation: summary + recent verbatim window
        var recentMessages = allMessages
            .Skip(Math.Max(0, allMessages.Count - VerbatimWindowSize))
            .ToList();

        var parts = new List<string>();

        // Include conversation summary if available
        if (!string.IsNullOrWhiteSpace(conversationSummary))
        {
            var summary = conversationSummary.Length > MaxSummaryChars
                ? string.Concat(conversationSummary.AsSpan(0, MaxSummaryChars - 3), "...")
                : conversationSummary;
            parts.Add($"Conversation summary (earlier context):\n{summary}");
        }

        // Include recent messages verbatim
        var verbatim = FormatVerbatimMessages(recentMessages);
        if (!string.IsNullOrEmpty(verbatim))
        {
            parts.Add(verbatim);
        }

        return parts.Count == 0 ? string.Empty : string.Join("\n\n", parts);
    }

    /// <summary>
    /// Gets messages that should be summarized (messages outside the verbatim window
    /// that were added since the last summarization). Returns empty if no new messages
    /// need summarizing.
    /// </summary>
    public virtual IReadOnlyList<ChatMessage> GetMessagesToSummarize(ChatThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);

        if (thread.MessageCount < SummarizationThreshold)
            return Array.Empty<ChatMessage>();

        var allMessages = thread.Messages
            .OrderBy(m => m.Timestamp)
            .ToList();

        var windowStart = Math.Max(0, allMessages.Count - VerbatimWindowSize);

        // Messages outside the verbatim window
        var messagesOutsideWindow = allMessages.Take(windowStart).ToList();

        if (messagesOutsideWindow.Count == 0)
            return Array.Empty<ChatMessage>();

        // If a previous summary exists, only return messages that are genuinely new
        // (added after the last summarization). LastSummarizedMessageCount tracks
        // how many messages existed when the summary was last updated.
        if (thread.LastSummarizedMessageCount > 0)
        {
            // The old summary covered messages 0..lastSummarizedOutsideWindow-1.
            // New messages outside the window are from that index onwards.
            var lastSummarizedWindowStart = Math.Max(0, thread.LastSummarizedMessageCount - VerbatimWindowSize);
            var newMessages = messagesOutsideWindow.Skip(lastSummarizedWindowStart).ToList();

            return newMessages.Count > 0 ? newMessages : Array.Empty<ChatMessage>();
        }

        return messagesOutsideWindow;
    }

    /// <summary>
    /// Validates that a game ID is present for context filtering.
    /// </summary>
    public virtual bool ValidateGameContext(Guid? gameId)
    {
        return gameId.HasValue && gameId.Value != Guid.Empty;
    }

    /// <summary>
    /// Determines if chat history should be included based on thread state.
    /// </summary>
    public virtual bool ShouldIncludeChatHistory(ChatThread thread)
    {
        if (thread == null)
            return false;

        return !thread.IsEmpty && thread.Status.IsActive;
    }

    /// <summary>
    /// Enriches user prompt with chat history context.
    /// </summary>
    public virtual string EnrichPromptWithHistory(string userQuestion, string chatHistoryContext)
    {
        if (string.IsNullOrWhiteSpace(userQuestion))
            throw new ArgumentException("User question cannot be empty", nameof(userQuestion));

        if (string.IsNullOrWhiteSpace(chatHistoryContext))
            return userQuestion;

        return $"{chatHistoryContext}\n\nCurrent question: {userQuestion}";
    }

    /// <summary>
    /// Builds a structured multi-turn system prompt that includes conversation awareness.
    /// Issue #5260: Structured prompt template for multi-turn conversations.
    /// </summary>
    public virtual string BuildSystemPrompt(string agentName, bool hasConversationHistory)
    {
        if (string.IsNullOrWhiteSpace(agentName))
            throw new ArgumentException("Agent name cannot be empty", nameof(agentName));

        var basePrompt = $"You are {agentName}, a specialized board game AI assistant. " +
                         "Answer questions based ONLY on the provided context from the game rules and documentation. " +
                         "If the context doesn't contain the answer, say so clearly. " +
                         "Always cite the page number when referencing specific rules.";

        if (!hasConversationHistory)
            return basePrompt;

        return basePrompt +
               "\n\nConversation Guidelines:" +
               "\n- You have access to the conversation history below. Use it to maintain context and coherence." +
               "\n- If the user refers to something discussed earlier, use the history to provide a consistent answer." +
               "\n- Avoid repeating information already provided unless the user asks for clarification." +
               "\n- When the user asks a follow-up, connect your answer to the relevant previous exchange.";
    }

    /// <summary>
    /// Builds system prompt (typology-aware overload — typology removed, delegates to base).
    /// Issue #5278: Typology-aware system prompts (AgentTypology removed in Task 10).
    /// </summary>
    public virtual string BuildSystemPrompt(
        string agentName,
        string? typologyName,
        string? gameName,
        bool hasConversationHistory)
    {
        return BuildSystemPrompt(agentName, hasConversationHistory);
    }

    /// <summary>
    /// Builds the complete structured user prompt with RAG context and conversation history.
    /// Issue #5260: Structured prompt template for multi-turn conversations.
    /// </summary>
    public virtual string BuildStructuredUserPrompt(
        string userQuestion,
        string? ragContext,
        string? chatHistoryContext)
    {
        if (string.IsNullOrWhiteSpace(userQuestion))
            throw new ArgumentException("User question cannot be empty", nameof(userQuestion));

        var sections = new List<string>();

        // Section 1: RAG context
        if (!string.IsNullOrWhiteSpace(ragContext))
        {
            sections.Add($"=== Game Documentation ===\n{ragContext}");
        }

        // Section 2: Conversation history
        if (!string.IsNullOrWhiteSpace(chatHistoryContext))
        {
            sections.Add($"=== Conversation History ===\n{chatHistoryContext}");
        }

        // Section 3: Current question
        sections.Add($"=== Current Question ===\n{userQuestion}");

        // Section 4: Instructions based on available context
        if (string.IsNullOrWhiteSpace(ragContext))
        {
            sections.Add("Note: No relevant context found in knowledge base. Answer based on conversation history if available, or inform the user.");
        }
        else
        {
            sections.Add("Provide a clear answer based on the game documentation above. Cite page numbers where applicable.");
        }

        return string.Join("\n\n", sections);
    }

    /// <summary>
    /// Formats a list of messages as verbatim text for the prompt.
    /// </summary>
    private static string FormatVerbatimMessages(IReadOnlyList<ChatMessage> messages)
    {
        // #5265: newest first. Walking from the oldest and stopping at the first message that did not fit kept
        // the oldest turns and dropped the most recent ones, and once long answers are saved one of them is
        // enough to cut every later turn out. Whole messages while they fit; the first that does not enters
        // cut to what is left of the budget, keeping its beginning; then the walk stops.
        var contextLines = new List<string>();
        var remaining = MaxVerbatimChars;

        for (var i = messages.Count - 1; i >= 0 && remaining > 0; i--)
        {
            var line = $"{messages[i].Role}: {messages[i].Content}";

            if (line.Length <= remaining)
            {
                contextLines.Add(line);
                remaining -= line.Length;
                continue;
            }

            // Room for the role, its separator and at least one character of the message, plus the ellipsis.
            if (remaining > messages[i].Role.Length + 3)
            {
                contextLines.Add(line[..(remaining - 1)] + "…");
            }

            break;
        }

        if (contextLines.Count == 0)
            return string.Empty;

        contextLines.Reverse();
        return "Previous conversation:\n" + string.Join("\n", contextLines);
    }
}
