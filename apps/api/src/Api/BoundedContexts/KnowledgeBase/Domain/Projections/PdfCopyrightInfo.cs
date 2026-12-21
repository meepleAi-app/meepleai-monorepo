using Api.SharedKernel.Domain.Enums;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Projections;

/// <summary>
/// Read-only DTO for copyright tier resolution.
/// Projected from DocumentProcessing BC's PdfDocumentEntity without direct BC coupling.
/// </summary>
public sealed record PdfCopyrightInfo(
    string DocumentId,
    LicenseType LicenseType,
    DocumentCategory DocumentCategory,
    Guid? UploadedByUserId, // #5369: null quando l'account di chi l'ha caricato è stato cancellato
    Guid? GameId,
    Guid? PrivateGameId,
    bool IsPublic);
