using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.DocumentProcessing.Application.Queries;

/// <param name="GameId">Un gioco del catalogo o un gioco privato.</param>
/// <param name="RequestingUserId">
/// Chi chiede (#4348). Serve per un gioco privato, i cui PDF vede solo il proprietario; senza, un
/// gioco privato risponde come uno inesistente. Su un gioco del catalogo (#5281) l'elenco dà i PDF
/// che chi chiede può scaricare (ADR-101 §10): i pubblici, i suoi, e tutti se ha dichiarato di
/// possedere il gioco; senza chi chiede, solo i pubblici.
/// </param>
/// <param name="RequesterIsAdmin">
/// Chi chiede è un admin (#5281): su un gioco del catalogo vede tutti i PDF, come la sandbox dell'admin.
/// </param>
internal record GetPdfDocumentsByGameQuery(
    Guid GameId,
    Guid? RequestingUserId = null,
    bool RequesterIsAdmin = false
) : IQuery<IReadOnlyList<PdfDocumentDto>>;
