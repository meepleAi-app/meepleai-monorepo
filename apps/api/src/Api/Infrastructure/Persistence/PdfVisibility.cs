using System.Linq.Expressions;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Domain.ValueObjects;
using Npgsql;
using NpgsqlTypes;

namespace Api.Infrastructure.Persistence;

/// <summary>
/// #5281: who sees a PDF, in one place. A PDF is visible to a user when it is public, or when that user uploaded it.
/// A PDF on a catalog game (<c>SharedGameId</c> set, <c>PrivateGameId</c> null) is public when an editor or an admin
/// uploaded it, or when it reached the catalog through an approved share request; a user's own upload stays theirs
/// until they contribute it. On a private game the owner decides.
/// </summary>
/// <remarks>
/// Before #5281 retrieval ignored <c>IsPublic</c>, so a user's private upload on a catalog game answered everyone,
/// while the KB views refused to show it to them; and the uploads of the staff were born private, so the rule could
/// not be applied without taking their corpus away from the users. The rule is written in ADR-101.
/// </remarks>
internal static class PdfVisibility
{
    /// <summary>The name of the parameter <see cref="SqlPredicate"/> reads; bind it with <see cref="SqlParameter"/>.</summary>
    public const string SqlParameterName = "pdfViewer";

    /// <summary>The PDFs <paramref name="userId"/> may read: the public ones and their own.</summary>
    public static Expression<Func<PdfDocumentEntity, bool>> VisibleToUser(Guid userId) =>
        p => p.IsPublic || p.UploadedByUserId == userId;

    /// <summary>The PDFs <paramref name="viewer"/> may read: the public ones, and theirs when a user is asking.</summary>
    public static Expression<Func<PdfDocumentEntity, bool>> VisibleTo(PdfViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return viewer.UserId is { } userId ? VisibleToUser(userId) : p => p.IsPublic;
    }

    /// <summary>
    /// The same rule as <see cref="VisibleTo"/>, on a PDF already read: for the checks that load one PDF's visibility
    /// and uploader and decide in memory (the KB views, the readiness of a game's documents). Kept next to the
    /// expression so the two cannot drift; a test compares them on every combination.
    /// </summary>
    /// <param name="isPublic">The PDF's <c>IsPublic</c>.</param>
    /// <param name="uploadedByUserId">The PDF's <c>UploadedByUserId</c>.</param>
    /// <param name="viewer">Who is asking; <see cref="PdfViewer.PublicOnly"/> when nobody is.</param>
    public static bool IsVisibleTo(bool isPublic, Guid uploadedByUserId, PdfViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return isPublic || (viewer.UserId is { } userId && uploadedByUserId == userId);
    }

    /// <summary>The ids of the PDFs <paramref name="viewer"/> may read, as a subquery EF inlines.</summary>
    public static IQueryable<Guid> VisiblePdfIds(MeepleAiDbContext db, PdfViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.PdfDocuments.Where(VisibleTo(viewer)).Select(p => p.Id);
    }

    /// <summary>
    /// The same rule for the searches written in SQL, on a <c>pdf_documents</c> row aliased <paramref name="alias"/>.
    /// It goes into the WHERE, before the LIMIT: a filter applied to the results after the LIMIT loses the public
    /// passages that other users' private chunks pushed out. With nobody asking the parameter is NULL, the comparison
    /// is not true, and only the public PDFs pass.
    /// </summary>
    public static string SqlPredicate(string alias) =>
        "(" + alias + ".\"IsPublic\" OR " + alias + ".\"UploadedByUserId\" = @" + SqlParameterName + ")";

    /// <summary>The value of <see cref="SqlPredicate"/>'s parameter, typed even when it is NULL.</summary>
    public static NpgsqlParameter SqlParameter(PdfViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return new NpgsqlParameter(SqlParameterName, NpgsqlDbType.Uuid)
        {
            Value = viewer.UserId is { } id ? id : DBNull.Value,
        };
    }

    /// <summary>
    /// Whether a PDF is born public. Only on a catalog game, and only when the uploader is an editor or above
    /// (editor, admin, superadmin — not a creator): their uploads are catalog content. A private game's PDF, and a
    /// user's upload, are born private.
    /// </summary>
    public static bool IsPublicAtCreation(string? uploaderRole, Guid? sharedGameId, Guid? privateGameId) =>
        IsOnCatalogGame(sharedGameId, privateGameId) && IsStaff(uploaderRole);

    /// <summary>
    /// Whether <paramref name="callerRole"/> may make a PDF public. On a catalog game only an editor or above may: a
    /// user contributes a document through a share request, which an admin approves. Elsewhere the owner decides —
    /// whether the caller may touch the PDF at all is checked by the caller.
    /// </summary>
    public static bool MayMakePublic(string? callerRole, Guid? sharedGameId, Guid? privateGameId) =>
        !IsOnCatalogGame(sharedGameId, privateGameId) || IsStaff(callerRole);

    /// <summary>
    /// Whether <paramref name="callerRole"/> may make a PDF private. A PDF that reached the catalog through an approved
    /// share request (<paramref name="contributorId"/> set) is the catalog's: its contributor is its uploader, but only an
    /// editor or above may take it out — and only they could put it back (review of #5294). Any other PDF's owner may.
    /// </summary>
    public static bool MayMakePrivate(string? callerRole, Guid? contributorId) =>
        contributorId is null || IsStaff(callerRole);

    private static bool IsOnCatalogGame(Guid? sharedGameId, Guid? privateGameId) =>
        sharedGameId is not null && privateGameId is null;

    private static bool IsStaff(string? role) =>
        Role.TryParse(role, out var parsed) && parsed.HasPermission(Role.Editor);
}
