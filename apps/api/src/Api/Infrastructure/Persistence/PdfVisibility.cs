using System.Linq.Expressions;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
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
    /// <param name="uploadedByUserId">The PDF's <c>UploadedByUserId</c>. #5369: <c>null</c> quando l'account di chi l'ha
    /// caricato è stato cancellato, e allora non è l'uploader di nessuno.</param>
    /// <param name="viewer">Who is asking; <see cref="PdfViewer.PublicOnly"/> when nobody is.</param>
    public static bool IsVisibleTo(bool isPublic, Guid? uploadedByUserId, PdfViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return isPublic || (viewer.UserId is { } userId && uploadedByUserId == userId);
    }

    /// <summary>
    /// The ids of the PDFs whose chunks the answers read for <paramref name="viewer"/>, as a subquery EF inlines: those
    /// they may read, and active for RAG (#5289 — an admin or the owner can take a PDF out of the search, its vectors
    /// stay). For the searches; the KB views and the file rule read <see cref="VisibleTo"/>, so a PDF taken out stays
    /// visible to whoever can put it back.
    /// </summary>
    public static IQueryable<Guid> VisiblePdfIds(MeepleAiDbContext db, PdfViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.PdfDocuments.Where(VisibleTo(viewer)).Where(p => p.IsActiveForRag).Select(p => p.Id);
    }

    /// <summary>
    /// The same rule as <see cref="VisiblePdfIds"/> for the searches written in SQL, on a <c>pdf_documents</c> row aliased
    /// <paramref name="alias"/>: visible to the viewer, and active for RAG (#5289). It goes into the WHERE, before the
    /// LIMIT: a filter applied to the results after the LIMIT loses the public passages that other users' private chunks
    /// pushed out. With nobody asking the parameter is NULL, the comparison is not true, and only the public PDFs pass.
    /// </summary>
    public static string SqlPredicate(string alias) =>
        "((" + alias + ".\"IsPublic\" OR " + alias + ".\"UploadedByUserId\" = @" + SqlParameterName + ") AND "
        + alias + ".is_active_for_rag)";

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
    /// #5281 (ADR-101 §10): whether <paramref name="requesterId"/> may download a PDF's file or read its text. A
    /// permission of its own, wider than the answers: a public PDF is any user's, whatever its game; one that is not
    /// public is its uploader's, an admin's, and — on a catalog game — of whoever declared to own that game (ADR-096). A
    /// private game's PDF that is not public stays its uploader's and an admin's. Declared ownership does not bring
    /// another user's PDF into the answers or the KB views: those read <see cref="VisibleTo"/>.
    /// </summary>
    /// <remarks>
    /// A public PDF is public as a file too: the KB views already show its chunks to everyone
    /// (<see cref="IsVisibleTo"/>), and the owner of a private game may make its PDF public (<see cref="MayMakePublic"/>).
    /// </remarks>
    /// <param name="pdf">The PDF's visibility, uploader and game.</param>
    /// <param name="requesterId">Who asks for the file; <see cref="Guid.Empty"/> is nobody, and uploaded nothing.</param>
    /// <param name="requesterIsAdmin">Whether they are an admin (or a superadmin).</param>
    /// <param name="requesterDeclaredOwnership">Whether they declared to own the PDF's catalog game.</param>
    public static bool MayReadTheFile(
        PdfFileFacts pdf, Guid requesterId, bool requesterIsAdmin, bool requesterDeclaredOwnership)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        return requesterIsAdmin
            || (requesterId != Guid.Empty && pdf.UploadedByUserId == requesterId)
            || pdf.IsPublic
            || (IsOnCatalogGame(pdf.SharedGameId, pdf.PrivateGameId) && requesterDeclaredOwnership);
    }

    /// <summary>
    /// #5281: whether a page of a PDF may become its catalog game's cover (<c>SharedGame.PdfCoverR2Key</c>). The catalog
    /// cover is shown to everyone, above the BGG one, so it comes only from a PDF everyone may read: a public PDF of a
    /// catalog game. A user's own upload, or a private game's PDF, keeps its page to itself.
    /// </summary>
    /// <param name="isPublic">The PDF's <c>IsPublic</c>.</param>
    /// <param name="sharedGameId">The PDF's catalog game, if any.</param>
    /// <param name="privateGameId">The PDF's private game, if any.</param>
    public static bool MayBecomeTheCatalogCover(bool isPublic, Guid? sharedGameId, Guid? privateGameId) =>
        isPublic && IsOnCatalogGame(sharedGameId, privateGameId);

    /// <summary>
    /// <see cref="MayReadTheFile"/> on one PDF, looking up the requester's declared ownership of its catalog game only
    /// when the answer depends on it: a public PDF, one's own upload and an admin need no query.
    /// </summary>
    /// <param name="db">Where the ownership is read.</param>
    /// <param name="pdf">The PDF's visibility, uploader and game.</param>
    /// <param name="requesterId">Who asks for the file.</param>
    /// <param name="requesterIsAdmin">Whether they are an admin (or a superadmin).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<bool> MayReadTheFileAsync(
        MeepleAiDbContext db, PdfFileFacts pdf, Guid requesterId, bool requesterIsAdmin, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (MayReadTheFile(pdf, requesterId, requesterIsAdmin, requesterDeclaredOwnership: false))
        {
            return true;
        }

        if (!IsOnCatalogGame(pdf.SharedGameId, pdf.PrivateGameId))
        {
            return false;
        }

        var declared = await HasDeclaredOwnershipAsync(db, requesterId, pdf.SharedGameId!.Value, cancellationToken)
            .ConfigureAwait(false);
        return MayReadTheFile(pdf, requesterId, requesterIsAdmin, declared);
    }

    /// <summary>
    /// Whether <paramref name="userId"/> declared to own the catalog game <paramref name="sharedGameId"/>: a library
    /// entry with <c>OwnershipDeclaredAt</c> set (ADR-096), the same fact the per-game gate of the answers reads.
    /// </summary>
    /// <param name="db">Where the library is read.</param>
    /// <param name="userId">The user.</param>
    /// <param name="sharedGameId">The catalog game.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static Task<bool> HasDeclaredOwnershipAsync(
        MeepleAiDbContext db, Guid userId, Guid sharedGameId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.UserLibraryEntries
            .AsNoTracking()
            .AnyAsync(
                e => e.UserId == userId && e.SharedGameId == sharedGameId && e.OwnershipDeclaredAt != null,
                cancellationToken);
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

    /// <summary>
    /// #5289: whether <paramref name="callerRole"/> may take a PDF out of the answers, or put it back
    /// (<c>IsActiveForRag</c>). A public PDF of a catalog game answers everyone, and an approved contribution is the
    /// catalog's: only an editor or above changes them, both ways — a contributor who could put back what the staff took
    /// out would undo a takedown (review of #5289). The owner of any other PDF may — whether the caller may touch the PDF
    /// at all is checked by the caller.
    /// </summary>
    public static bool MayChangeWhetherItAnswers(
        string? callerRole, bool isPublic, Guid? sharedGameId, Guid? privateGameId, Guid? contributorId) =>
        IsStaff(callerRole)
        || (contributorId is null && !(isPublic && IsOnCatalogGame(sharedGameId, privateGameId)));

    private static bool IsOnCatalogGame(Guid? sharedGameId, Guid? privateGameId) =>
        sharedGameId is not null && privateGameId is null;

    /// <summary>
    /// Whether <paramref name="role"/> is the staff of the catalog's KB: an editor or above. Also who may rebuild a catalog
    /// game's KB (<c>KbReindexScope</c>, #5332).
    /// </summary>
    public static bool IsStaff(string? role) =>
        Role.TryParse(role, out var parsed) && parsed.HasPermission(Role.Editor);
}

/// <summary>#5281: what decides who may read a PDF's file (<see cref="PdfVisibility.MayReadTheFile"/>).</summary>
/// <param name="IsPublic">The PDF's <c>IsPublic</c>.</param>
/// <param name="UploadedByUserId">The PDF's <c>UploadedByUserId</c>.</param>
/// <param name="SharedGameId">The PDF's catalog game, if any.</param>
/// <param name="PrivateGameId">The PDF's private game, if any.</param>
internal sealed record PdfFileFacts(bool IsPublic, Guid? UploadedByUserId, Guid? SharedGameId, Guid? PrivateGameId);
