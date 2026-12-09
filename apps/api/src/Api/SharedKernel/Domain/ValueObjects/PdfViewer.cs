namespace Api.SharedKernel.Domain.ValueObjects;

/// <summary>
/// #5281: for whom a search reads the PDFs of a game. Every search that answers from documents takes one, with no
/// default, so the compiler names every caller: a PDF reaches the answer when it is public, or when it is the viewer's
/// own upload (<c>PdfVisibility</c>). Where nobody is asking — a background job, an evaluation, an admin tool that
/// measures what a user would see — the search reads the public PDFs only.
/// </summary>
/// <remarks>
/// Before #5281 retrieval filtered by game only, so a user's private upload on a catalog game answered everyone, while
/// the KB views refused to show it to them. The rule is written in ADR-101.
/// </remarks>
public sealed class PdfViewer : IEquatable<PdfViewer>
{
    private PdfViewer(Guid? userId) => UserId = userId;

    /// <summary>The user whose own PDFs the search reads besides the public ones; null when nobody is asking.</summary>
    public Guid? UserId { get; }

    /// <summary>Nobody is asking: the public PDFs only.</summary>
    public static PdfViewer PublicOnly { get; } = new(null);

    /// <summary>A user is asking: the public PDFs and theirs.</summary>
    /// <exception cref="ArgumentException"><paramref name="userId"/> is empty: say <see cref="PublicOnly"/> instead.</exception>
    public static PdfViewer User(Guid userId) =>
        userId == Guid.Empty
            ? throw new ArgumentException("An empty user id is nobody: use PdfViewer.PublicOnly", nameof(userId))
            : new PdfViewer(userId);

    /// <summary>A user if there is one, the public PDFs only otherwise (an absent or empty id).</summary>
    public static PdfViewer Of(Guid? userId) =>
        userId is { } id && id != Guid.Empty ? new PdfViewer(id) : PublicOnly;

    public bool Equals(PdfViewer? other) => other is not null && UserId == other.UserId;

    public override bool Equals(object? obj) => Equals(obj as PdfViewer);

    public override int GetHashCode() => UserId.GetHashCode();

    public override string ToString() => UserId is { } id ? $"user:{id}" : "public";
}
