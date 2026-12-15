using Api.BoundedContexts.DocumentProcessing.Application.DTOs;
using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.DocumentProcessing.Application.Queries;

/// <param name="GameId">Un gioco del catalogo o un gioco privato.</param>
/// <param name="RequestingUserId">
/// Chi chiede (#4348). Serve per un gioco privato, i cui PDF vede solo il proprietario; senza, un
/// gioco privato risponde come uno inesistente. Su un gioco del catalogo (#5281) l'elenco dà i PDF
/// che chi chiede può scaricare (ADR-101 §10): i pubblici, i suoi, e tutti se ha dichiarato di
/// possedere il gioco; senza chi chiede, solo i pubblici. Con chi chiede, ogni PDF dice anche se le sue risposte lo
/// leggono, lo leggeranno quando avrà un indice cercabile, non lo leggono perché non se ne è ricavato testo (#5363) o mai
/// (<c>PdfDocumentDto.ViewerAnswers</c>, #5315); senza, il dato manca.
/// </param>
/// <param name="RequesterIsAdmin">
/// Chi chiede è un admin (#5281): su un gioco del catalogo vede tutti i PDF, come la sandbox dell'admin. In
/// <c>ViewerAnswers</c> (#5315), che dice cosa leggono le risposte di chi chiede, apre solo l'accesso al gioco (regola 1 di
/// <c>RagAccessService</c>): i PDF restano, per un admin come per tutti, i pubblici e i suoi (ADR-101).
/// </param>
internal record GetPdfDocumentsByGameQuery(
    Guid GameId,
    Guid? RequestingUserId = null,
    bool RequesterIsAdmin = false
) : IQuery<IReadOnlyList<PdfDocumentDto>>;
