namespace Api.BoundedContexts.GameManagement.Domain.ValueObjects;

/// <summary>
/// Immutable value object representing a single append-only diary entry in a live game session.
/// Multi-author public diary — distinct from the host-level <c>Notes</c> single-string field.
/// Intended to be persisted as a separate owned table (live_session_diary_entries) in T2.
/// </summary>
internal sealed record DiaryEntry
{
    /// <summary>Unique identifier for this diary entry.</summary>
    public Guid Id { get; init; }

    /// <summary>
    /// UserId of the player who authored the entry. A new entry always has one; <c>null</c> comes only from
    /// <see cref="Restore"/>, when the author's account is gone (#5515): the entry stays in the diary.
    /// </summary>
    public Guid? AuthorId { get; init; }

    /// <summary>UTC timestamp when the entry was created.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The diary entry text (trimmed, non-empty).</summary>
    public string Text { get; init; }

    /// <summary>
    /// Creates a new <see cref="DiaryEntry"/>: a new entry needs its author.
    /// </summary>
    public DiaryEntry(Guid id, Guid authorId, DateTimeOffset createdAt, string text)
        : this(id, createdAt, text)
    {
        if (authorId == Guid.Empty)
            throw new ArgumentException("Author ID cannot be empty.", nameof(authorId));

        AuthorId = authorId;
    }

    private DiaryEntry(Guid id, DateTimeOffset createdAt, string text)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Diary entry ID cannot be empty.", nameof(id));

        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Diary entry text cannot be empty.", nameof(text));

        Id = id;
        CreatedAt = createdAt;
        Text = text.Trim();
    }

    /// <summary>
    /// Rebuilds an entry read from persistence. <paramref name="authorId"/> is <c>null</c> when the author's account
    /// is gone (#5515): the entry stays in the session's diary, without an author.
    /// </summary>
    internal static DiaryEntry Restore(Guid id, Guid? authorId, DateTimeOffset createdAt, string text) =>
        new(id, createdAt, text) { AuthorId = authorId };
}
