using System.Text;
using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Domain.Events;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Entities;
using System.Globalization;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Entities;

/// <summary>
/// ChatThread aggregate root representing a conversation thread with Q&amp;A history.
/// </summary>
internal sealed class ChatThread : AggregateRoot<Guid>
{
    public Guid UserId { get; private set; }

    /// <summary>
    /// Il gioco del thread: un gioco del catalogo condiviso oppure, se <see cref="GameIsPrivate"/>, un
    /// gioco privato. Chi legge il thread vede un gioco solo; la distinzione serve a chi lo salva,
    /// perché in tabella i due stanno in colonne diverse (#4244).
    /// </summary>
    public Guid? GameId { get; private set; }

    /// <summary>Issue #4244: <see cref="GameId"/> è l'id di un gioco privato.</summary>
    public bool GameIsPrivate { get; private set; }

    /// <summary>Il gioco del catalogo condiviso, o null se il thread è su un gioco privato.</summary>
    public Guid? SharedGameId => GameIsPrivate ? null : GameId;

    /// <summary>Il gioco privato, o null se il thread è su un gioco del catalogo.</summary>
    public Guid? PrivateGameId => GameIsPrivate ? GameId : null;
    public Guid? AgentId { get; private set; } // Issue #2030 - Track which agent was used
    public string? AgentType { get; private set; } // Issue #4362; since #4404 the answer intent: auto/tutor/secca (an older value reads as auto)

    /// <summary>
    /// Spec 2026-10-11 §6.2: la sessione live a cui appartiene il thread dell'assistente in partita. Quel
    /// thread nasce senza <see cref="GameId"/>, perché la chiave esterna del gioco punta al catalogo
    /// condiviso e una sessione può essere su un gioco privato.
    /// </summary>
    public Guid? LiveSessionId { get; private set; }
    public string? Title { get; private set; }
    public ThreadStatus Status { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime LastMessageAt { get; private set; }

    /// <summary>
    /// Progressive summary of older conversation messages (Issue #5259).
    /// Used by sliding window strategy to maintain context for long conversations.
    /// </summary>
    public string? ConversationSummary { get; private set; }

    /// <summary>
    /// Tracks the message count at the time of the last summarization.
    /// Used to determine which messages are new since the last summary update.
    /// </summary>
    public int LastSummarizedMessageCount { get; private set; }

    /// <summary>
    /// JSON-serialized list of VectorDocument IDs selected for RAG.
    /// Null = use all VectorDocuments for the game (default behavior).
    /// </summary>
    public string? SelectedKnowledgeBaseIdsJson { get; private set; }

    private readonly List<ChatMessage> _messages = new();
    public IReadOnlyList<ChatMessage> Messages => _messages.AsReadOnly();

    // CA1869: Cache JsonSerializerOptions for better performance
    private static readonly JsonSerializerOptions s_exportOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Private constructor for EF Core.
    /// </summary>
#pragma warning disable CS8618
    private ChatThread() : base()
#pragma warning restore CS8618
    {
    }

    /// <summary>
    /// Creates a new chat thread.
    /// </summary>
    public ChatThread(
        Guid id,
        Guid userId,
        Guid? gameId = null,
        string? title = null,
        Guid? agentId = null,
        string? agentType = null, // Issue #4362 - Added agentType parameter
        Guid? liveSessionId = null, // #4276
        bool gameIsPrivate = false) : base(id) // #4244
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("UserId cannot be empty", nameof(userId));
        if (gameIsPrivate && gameId is null)
            throw new ArgumentException("A thread on a private game needs the game", nameof(gameIsPrivate));

        UserId = userId;
        GameId = gameId;
        GameIsPrivate = gameIsPrivate; // #4244
        AgentId = agentId; // Issue #2030
        AgentType = agentType?.Trim(); // Issue #4362
        LiveSessionId = liveSessionId; // #4276
        Title = title?.Trim();
        Status = ThreadStatus.Active;
        CreatedAt = DateTime.UtcNow;
        LastMessageAt = CreatedAt;

        AddDomainEvent(new ChatThreadCreatedEvent(id, gameId ?? Guid.Empty, userId));
    }

    /// <summary>
    /// Adds a message to the thread.
    /// </summary>
    public void AddMessage(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (Status.IsClosed)
            throw new InvalidOperationException("Cannot add message to closed thread");

        _messages.Add(message);
        LastMessageAt = message.Timestamp;

        AddDomainEvent(new MessageAddedEvent(Id, message.Id, message.Role, message.Content.Length));
    }

    /// <summary>
    /// Adds a user message to the thread.
    /// </summary>
    public void AddUserMessage(string content)
    {
        var sequenceNumber = _messages.Count;
        var message = new ChatMessage(content, ChatMessage.UserRole, sequenceNumber);
        AddMessage(message);
    }

    /// <summary>
    /// Adds an assistant message to the thread.
    /// </summary>
    public void AddAssistantMessage(string content, Guid? profileVersionId = null, string? language = null)
    {
        var sequenceNumber = _messages.Count;
        var message = new ChatMessage(content, ChatMessage.AssistantRole, sequenceNumber);
        if (profileVersionId.HasValue || language != null)
        {
            message.SetAnswerProvenance(profileVersionId, language);
        }

        AddMessage(message);
    }

    /// <summary>
    /// Adds an assistant message with agent metadata (Issue #4362).
    /// Used after SSE stream completion to persist the full response with metadata.
    /// </summary>
    public void AddAssistantMessageWithMetadata(
        string content,
        string? agentType = null,
        float? confidence = null,
        string? citationsJson = null,
        int? tokenCount = null)
    {
        var sequenceNumber = _messages.Count;
        var message = new ChatMessage(content, ChatMessage.AssistantRole, sequenceNumber);
        message.SetAgentMetadata(agentType, confidence, citationsJson, tokenCount);
        AddMessage(message);
    }

    /// <summary>
    /// #5367 (D1): saves a question and its answer in one step, the way the game chat does when the answer is
    /// complete. The question is dated when it was asked, the answer carries the version that wrote it and where in
    /// the manual it comes from. Both messages are checked before either is added, so a refused answer does not
    /// leave a question alone in the thread.
    /// </summary>
    /// <returns>The answer, which the caller needs for its id.</returns>
    /// <exception cref="ConflictException">The thread is closed.</exception>
    public ChatMessage RecordExchange(
        string question,
        DateTime askedAt,
        string answer,
        DateTime answeredAt,
        IReadOnlyList<AnswerReference> references,
        Guid? profileVersionId,
        string? language)
    {
        ArgumentNullException.ThrowIfNull(references);

        if (Status.IsClosed)
            throw new ConflictException("Cannot record an exchange in a closed thread");

        var asked = new ChatMessage(question, ChatMessage.UserRole, _messages.Count, askedAt);
        var answered = new ChatMessage(answer, ChatMessage.AssistantRole, _messages.Count + 1, answeredAt);
        answered.SetAnswerProvenance(profileVersionId, language);
        answered.SetReferences(references);

        AddMessage(asked);
        AddMessage(answered);
        return answered;
    }

    /// <summary>
    /// #5367 (A-9): after «Continua», saves the whole answer in the same message and adds the references the
    /// continuation brought. Those the answer already had stay, once each.
    /// </summary>
    /// <returns>The answer, with its new text and references.</returns>
    /// <exception cref="NotFoundException">The message is not in the thread.</exception>
    /// <exception cref="ConflictException">The thread is closed, or the message is not an answer that can change.</exception>
    public ChatMessage ContinueAnswer(
        Guid answerMessageId,
        string wholeAnswer,
        IReadOnlyList<AnswerReference> moreReferences)
    {
        ArgumentNullException.ThrowIfNull(moreReferences);

        ReplaceAssistantAnswer(answerMessageId, wholeAnswer);

        var answer = _messages.First(m => m.Id == answerMessageId);
        answer.SetReferences(answer.References.Concat(moreReferences));
        return answer;
    }

    /// <summary>
    /// Updates a user message and invalidates subsequent AI responses.
    /// </summary>
    public void UpdateMessage(Guid messageId, string newContent, Guid userId)
    {
        var message = _messages.FirstOrDefault(m => m.Id == messageId);
        if (message == null)
            throw new InvalidOperationException($"Message {messageId} not found in thread");

        // Update the message (domain logic validates it's a user message)
        message.UpdateContent(newContent);

        // Invalidate all subsequent AI responses
        InvalidateMessagesAfter(message.SequenceNumber);

        AddDomainEvent(new MessageUpdatedEvent(Id, messageId, newContent.Length));
    }

    /// <summary>
    /// #5231: saves the whole answer of the assistant after «Continua», in the same message. The id, the place and
    /// the feedback of the answer stay, and no message after it is invalidated: a continuation is not the edit of a
    /// question. Between two tabs the last write wins; the thread has no concurrency token. It raises the event of
    /// any change to a message, so the audit says that the text is no longer the one that was added.
    /// </summary>
    public void ReplaceAssistantAnswer(Guid messageId, string content)
    {
        var message = _messages.FirstOrDefault(m => m.Id == messageId)
            ?? throw new NotFoundException("ChatMessage", messageId.ToString());

        if (Status.IsClosed)
            throw new ConflictException("Cannot change an answer in a closed thread");

        message.ReplaceAnswer(content);

        AddDomainEvent(new MessageUpdatedEvent(Id, messageId, message.Content.Length));
    }

    /// <summary>
    /// Soft-deletes a message and invalidates subsequent AI responses.
    /// </summary>
    public void DeleteMessage(Guid messageId, Guid deletedByUserId, bool isAdmin = false)
    {
        var message = _messages.FirstOrDefault(m => m.Id == messageId);
        if (message == null)
            throw new InvalidOperationException($"Message {messageId} not found in thread");

        // Authorization check (unless admin)
        if (!isAdmin && message.IsUserMessage)
        {
            // In a real system, we'd check message.CreatedByUserId == deletedByUserId
            // For now, we assume the handler validates this
        }

        // Delete the message
        message.Delete(deletedByUserId);

        // Invalidate all subsequent AI responses
        InvalidateMessagesAfter(message.SequenceNumber);

        AddDomainEvent(new MessageDeletedEvent(Id, messageId));
    }

    /// <summary>
    /// Invalidates all assistant messages after the given sequence number.
    /// </summary>
    private void InvalidateMessagesAfter(int sequenceNumber)
    {
        foreach (var msg in _messages.Where(m =>
            m.SequenceNumber > sequenceNumber &&
            m.IsAssistantMessage &&
            !m.IsInvalidated))
        {
            msg.Invalidate();
        }
    }

    /// <summary>
    /// Gets a message by ID.
    /// </summary>
    public ChatMessage? GetMessageById(Guid messageId)
    {
        return _messages.FirstOrDefault(m => m.Id == messageId);
    }

    /// <summary>
    /// Sets or updates the thread title.
    /// </summary>
    public void SetTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Title cannot be empty", nameof(title));

        var trimmed = title.Trim();
        if (trimmed.Length > 200)
            throw new ArgumentException("Title cannot exceed 200 characters", nameof(title));

        Title = trimmed;
    }

    /// <summary>
    /// Switches the agent type on an active thread (Issue #4465).
    /// </summary>
    public void SwitchAgent(string agentType)
    {
        if (string.IsNullOrWhiteSpace(agentType))
            throw new ArgumentException("AgentType cannot be empty", nameof(agentType));

        if (Status.IsClosed)
            throw new InvalidOperationException("Cannot switch agent on a closed thread");

        // #4404: the three intents of the chat and nothing else (the ids of the old selector are read, not written).
        if (!AnswerIntent.IsAcceptedWhenSwitching(agentType))
            throw new ArgumentException($"Invalid agent type: {agentType}. Valid types: {string.Join(", ", AnswerIntent.All)}", nameof(agentType));

        var normalized = agentType.Trim().ToLowerInvariant();

        var previousType = AgentType;
        AgentType = normalized;

        AddDomainEvent(new Events.AgentSwitchedInThreadEvent(Id, previousType, normalized));
    }

    /// <summary>
    /// Updates the progressive conversation summary (Issue #5259).
    /// Records the current message count so GetMessagesToSummarize can
    /// return only messages added since this point.
    /// </summary>
    public void UpdateConversationSummary(string summary)
    {
        if (string.IsNullOrWhiteSpace(summary))
            throw new ArgumentException("Summary cannot be empty", nameof(summary));

        ConversationSummary = summary.Trim();
        LastSummarizedMessageCount = _messages.Count;
    }

    /// <summary>
    /// Sets the selected knowledge base IDs for this chat thread.
    /// </summary>
    public void SetSelectedKnowledgeBases(List<Guid>? knowledgeBaseIds)
    {
        if (knowledgeBaseIds == null || knowledgeBaseIds.Count == 0)
        {
            SelectedKnowledgeBaseIdsJson = null;
            return;
        }

        SelectedKnowledgeBaseIdsJson = JsonSerializer.Serialize(knowledgeBaseIds);
    }

    /// <summary>
    /// Gets the selected knowledge base IDs, or null if all should be used.
    /// </summary>
    public List<Guid>? GetSelectedKnowledgeBaseIds()
    {
        if (string.IsNullOrEmpty(SelectedKnowledgeBaseIdsJson))
            return null;

        return JsonSerializer.Deserialize<List<Guid>>(SelectedKnowledgeBaseIdsJson);
    }

    /// <summary>
    /// Gets total message count.
    /// </summary>
    public int MessageCount => _messages.Count;

    /// <summary>
    /// Checks if thread is empty.
    /// </summary>
    public bool IsEmpty => _messages.Count == 0;

    /// <summary>
    /// Gets the last message in the thread.
    /// </summary>
    public ChatMessage? LastMessage => _messages.Count > 0 ? _messages[^1] : null;

    /// <summary>
    /// Closes the thread, preventing further messages.
    /// </summary>
    public void CloseThread()
    {
        if (Status.IsClosed)
            throw new InvalidOperationException("Thread is already closed");

        Status = ThreadStatus.Closed;

        AddDomainEvent(new ThreadClosedEvent(Id, _messages.Count));
    }

    /// <summary>
    /// Reopens a closed thread.
    /// </summary>
    public void ReopenThread()
    {
        if (Status.IsActive)
            throw new InvalidOperationException("Thread is already active");

        Status = ThreadStatus.Active;

        AddDomainEvent(new ThreadReopenedEvent(Id));
    }

    /// <summary>
    /// Exports the chat thread in the specified format.
    /// </summary>
    /// <param name="format">The export format (JSON or Markdown).</param>
    /// <returns>Exported chat data as a value object.</returns>
    public ExportedChatData Export(ExportFormat format)
    {
        var content = format switch
        {
            ExportFormat.Json => ExportAsJson(),
            ExportFormat.Markdown => ExportAsMarkdown(),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Invalid export format")
        };

        return new ExportedChatData(format, content);
    }

    /// <summary>
    /// Exports thread as JSON.
    /// </summary>
    private string ExportAsJson()
    {
        var export = new
        {
            id = Id,
            userId = UserId,
            gameId = GameId,
            title = Title ?? "Untitled Chat",
            status = Status.Value,
            createdAt = CreatedAt,
            lastMessageAt = LastMessageAt,
            messageCount = MessageCount,
            messages = Messages.Select(m => new
            {
                role = m.Role,
                content = m.Content,
                timestamp = m.Timestamp
            }).ToList()
        };

        return JsonSerializer.Serialize(export, s_exportOptions);
    }

    /// <summary>
    /// Exports thread as Markdown.
    /// </summary>
    private string ExportAsMarkdown()
    {
        var sb = new StringBuilder();

        // Header
        sb.AppendLine($"# {Title ?? "Untitled Chat"}");
        sb.AppendLine();
        sb.AppendLine($"**Created:** {CreatedAt.ToString("yyyy-MM-dd HH:mm:ss UTC", CultureInfo.InvariantCulture)}  ");
        sb.AppendLine($"**Last Activity:** {LastMessageAt.ToString("yyyy-MM-dd HH:mm:ss UTC", CultureInfo.InvariantCulture)}  ");
        sb.AppendLine($"**Status:** {Status.Value}  ");
#pragma warning disable MA0011 // False positive: MessageCount is an int, no culture-sensitive formatting
        sb.AppendLine($"**Messages:** {MessageCount}");
#pragma warning restore MA0011
        sb.AppendLine();
        sb.AppendLine("---");
        sb.AppendLine();

        // Messages
        if (Messages.Count == 0)
        {
            sb.AppendLine("*No messages in this conversation.*");
        }
        else
        {
            foreach (var message in Messages)
            {
                var roleLabel = string.Equals(message.Role, ChatMessage.UserRole, StringComparison.Ordinal) ? "👤 User" : "🤖 Assistant";
                var timestamp = message.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

                sb.AppendLine($"## {roleLabel} ({timestamp})");
                sb.AppendLine();
                sb.AppendLine(message.Content);
                sb.AppendLine();
                sb.AppendLine("---");
                sb.AppendLine();
            }
        }

        // Footer
        sb.AppendLine($"*Exported on {DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss UTC", CultureInfo.InvariantCulture)}*");

        return sb.ToString();
    }
}
