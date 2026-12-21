using System.Globalization;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Domain.Exceptions;

namespace Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;

/// <summary>
/// Entity representing a message in a chat thread.
/// Changed from ValueObject to Entity to support update/delete operations (Issue #1184).
/// </summary>
internal sealed class ChatMessage
{
    public Guid Id { get; private set; }
    public string Content { get; private set; }
    public string Role { get; private set; } // "user" or "assistant"
    public DateTime Timestamp { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public bool IsDeleted { get; private set; }
    public DateTime? DeletedAt { get; private set; }
    public Guid? DeletedByUserId { get; private set; }
    public bool IsInvalidated { get; private set; }
    public int SequenceNumber { get; private set; }

    // Issue #4362: Agent-specific metadata
    public string? AgentType { get; private set; }
    public float? Confidence { get; private set; }
    public string? CitationsJson { get; private set; }
    public int? TokenCount { get; private set; }

    // #4168 (ADR-095 D2): la versione del profilo che ha prodotto la risposta, e la sua lingua
    public Guid? ProfileVersionId { get; private set; }
    public string? Language { get; private set; }

    // #4397: il codice del testo che il turno dell'assistente ha scritto al posto del modello; null se il testo è del modello
    public string? FallbackCode { get; private set; }

    // #4456: il costo del turno dell'assistente; null se il messaggio non ne ha uno (domande, messaggi salvati prima)
    public decimal? CostUsd { get; private set; }

    /// <summary>
    /// #5367 (D2): where in the manual an answer comes from, one reference per PDF and page, in the order they came.
    /// Empty for a question, for an answer without sources and for a message saved before this existed.
    /// </summary>
    public IReadOnlyList<AnswerReference> References { get; private set; } = [];

    // Known roles
    public static readonly string UserRole = "user";
    public static readonly string AssistantRole = "assistant";

    /// <summary>The longest question the domain accepts. The request validator is stricter (2000).</summary>
    public const int MaxUserContentLength = 10_000;

    /// <summary>
    /// #5265: the longest answer of the assistant, in the domain and in the request validator, which read it from
    /// here so the two do not drift apart again. An answer is much longer than a question: a 1500-token answer,
    /// then its continuation (#5231). The thread is rebuilt from the database through the constructor, so a limit
    /// here shorter than the validator's would make the whole thread unreadable.
    /// </summary>
    public const int MaxAssistantContentLength = 32_000;

    // Private constructor for EF Core
    private ChatMessage()
    {
        Content = string.Empty;
        Role = string.Empty;
    }

    public ChatMessage(string content, string role, int sequenceNumber, DateTime? timestamp = null, Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(content))
            throw new ValidationException("Message content cannot be empty");

        if (!string.Equals(role, UserRole, StringComparison.Ordinal) && !string.Equals(role, AssistantRole, StringComparison.Ordinal))
            throw new ValidationException($"Role must be '{UserRole}' or '{AssistantRole}'");

        var trimmed = content.Trim();
        var maxLength = string.Equals(role, AssistantRole, StringComparison.Ordinal)
            ? MaxAssistantContentLength
            : MaxUserContentLength;
        if (trimmed.Length > maxLength)
            throw new ValidationException(TooLongMessage(maxLength));

        Id = id ?? Guid.NewGuid();
        Content = trimmed;
        Role = role;
        SequenceNumber = sequenceNumber;
        Timestamp = timestamp ?? DateTime.UtcNow;
        IsDeleted = false;
        IsInvalidated = false;
    }

    public bool IsUserMessage => string.Equals(Role, UserRole, StringComparison.Ordinal);
    public bool IsAssistantMessage => string.Equals(Role, AssistantRole, StringComparison.Ordinal);

    /// <summary>
    /// Updates the message content. Only user messages can be edited.
    /// </summary>
    public void UpdateContent(string newContent)
    {
        if (!IsUserMessage)
            throw new InvalidOperationException("Only user messages can be edited");

        if (IsDeleted)
            throw new InvalidOperationException("Cannot edit deleted message");

        if (string.IsNullOrWhiteSpace(newContent))
            throw new ValidationException("Message content cannot be empty");

        var trimmed = newContent.Trim();
        if (trimmed.Length > MaxUserContentLength)
            throw new ValidationException(TooLongMessage(MaxUserContentLength));

        Content = trimmed;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// #5231: replaces the text of an answer of the assistant with the whole text after «Continua». Unlike
    /// <see cref="UpdateContent"/>, the edit of a question, it keeps every message after this one. Replacing with the
    /// same text again changes nothing, so a retried request does not double the continuation.
    /// </summary>
    public void ReplaceAnswer(string content)
    {
        if (!IsAssistantMessage)
            throw new ConflictException("Only an answer of the assistant can be replaced");

        if (IsDeleted)
            throw new ConflictException("A deleted answer cannot be replaced");

        if (IsInvalidated)
            throw new ConflictException("An invalidated answer cannot be replaced");

        if (string.IsNullOrWhiteSpace(content))
            throw new ValidationException("Message content cannot be empty");

        var trimmed = content.Trim();
        if (trimmed.Length > MaxAssistantContentLength)
            throw new ValidationException(TooLongMessage(MaxAssistantContentLength));

        Content = trimmed;
        UpdatedAt = DateTime.UtcNow;
    }

    private static string TooLongMessage(int maxLength) =>
        $"Message content cannot exceed {maxLength.ToString("N0", CultureInfo.InvariantCulture)} characters";

    /// <summary>
    /// Soft-deletes the message.
    /// </summary>
    public void Delete(Guid deletedByUserId)
    {
        if (IsDeleted)
            return; // Idempotent

        IsDeleted = true;
        DeletedAt = DateTime.UtcNow;
        DeletedByUserId = deletedByUserId;
    }

    /// <summary>
    /// Marks the message as invalidated (for AI responses after user message edit/delete).
    /// </summary>
    public void Invalidate()
    {
        if (!IsAssistantMessage)
            throw new InvalidOperationException("Only assistant messages can be invalidated");

        IsInvalidated = true;
    }

    /// <summary>
    /// Sets agent-specific metadata on an assistant message (Issue #4362).
    /// Called after SSE stream completes to persist agent response metadata.
    /// </summary>
    public void SetAgentMetadata(string? agentType = null, float? confidence = null, string? citationsJson = null, int? tokenCount = null)
    {
        if (!IsAssistantMessage)
            throw new InvalidOperationException("Agent metadata can only be set on assistant messages");

        AgentType = agentType;
        Confidence = confidence;
        CitationsJson = citationsJson;
        TokenCount = tokenCount;
    }

    /// <summary>
    /// #4168 (ADR-095 D2): registra quale versione del profilo ha prodotto la risposta e in che lingua,
    /// così il feedback e le valutazioni possono riferirsi a quella versione.
    /// </summary>
    public void SetAnswerProvenance(Guid? profileVersionId, string? language)
    {
        if (!IsAssistantMessage)
            throw new InvalidOperationException("Answer provenance can only be set on assistant messages");

        ProfileVersionId = profileVersionId;
        Language = language;
    }

    /// <summary>
    /// #5367 (D2): saves where in the manual the answer comes from. It replaces what was there, keeps one of each PDF
    /// and page, and keeps them in the order they arrive. Only an answer has references.
    /// </summary>
    public void SetReferences(IEnumerable<AnswerReference> references)
    {
        ArgumentNullException.ThrowIfNull(references);

        if (!IsAssistantMessage)
            throw new InvalidOperationException("References can only be set on assistant messages");

        References = references.Distinct().ToList();
    }

    /// <summary>
    /// #4397: segna una risposta dell'assistente che non viene dal modello, ma dal turno che l'ha scritta al
    /// suo posto (un guasto, una scadenza, una risposta vuota). Così non torna al modello nella storia.
    /// </summary>
    public void MarkAsFallback(string code)
    {
        if (!IsAssistantMessage)
            throw new InvalidOperationException("Only an assistant message can be a fallback");

        if (string.IsNullOrWhiteSpace(code))
            throw new ValidationException("A fallback needs its code");

        FallbackCode = code;
    }

    /// <summary>
    /// #4456: il costo del turno dell'assistente che ha prodotto la risposta, sommato su tutte le sue chiamate al
    /// modello, con i token. Il costo di una partita è la somma sui messaggi del suo thread. È una stima: un turno
    /// finito in eccezione prima del salvataggio non lascia messaggio, e il suo costo resta solo in llm_cost_logs.
    /// Scrive anche <see cref="TokenCount"/>, quindi va chiamato dopo <see cref="SetAgentMetadata"/>.
    /// </summary>
    public void SetTurnCost(decimal costUsd, int tokenCount)
    {
        if (!IsAssistantMessage)
            throw new InvalidOperationException("Only an assistant message has a turn cost");

        if (costUsd < 0 || tokenCount < 0)
            throw new ValidationException("A turn cost cannot be negative");

        CostUsd = costUsd;
        TokenCount = tokenCount;
    }

    public override string ToString() => $"[{Role}] {Content.Substring(0, Math.Min(50, Content.Length))}...";
}
