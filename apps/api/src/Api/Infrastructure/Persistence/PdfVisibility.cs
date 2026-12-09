using System.Linq.Expressions;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Domain.ValueObjects;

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
    /// <summary>The PDFs <paramref name="userId"/> may read: the public ones and their own.</summary>
    public static Expression<Func<PdfDocumentEntity, bool>> VisibleToUser(Guid userId) =>
        p => p.IsPublic || p.UploadedByUserId == userId;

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
