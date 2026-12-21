using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.UserLibrary.Application.Queries.GetLibraryHome;

/// <summary>
/// #5464 (tappa 4 di #5297): la lettura della home, la libreria. In una chiamata, ogni gioco della libreria del
/// chiamante, del catalogo e privato, con quello che la griglia della home mostra: titolo, tinta, copertina,
/// giocatori, se le regole sono pronte, quando si è giocato l'ultima volta e se c'è una partita non finita.
/// </summary>
/// <remarks>
/// Nessuna paginazione: la libreria ha il tetto della quota. L'ordine lo decide il client.
/// </remarks>
/// <param name="UserId">Il chiamante: di chi è la libreria, i giochi privati e le partite.</param>
/// <param name="UserRole">
/// Il ruolo del chiamante, come lo legge la rotta dello stato della KB (<c>GetKnowledgeBaseStatusQuery</c>): serve a
/// dire se le regole sono pronte per lui.
/// </param>
internal sealed record GetLibraryHomeQuery(Guid UserId, string UserRole) : IQuery<LibraryHomeDto>;
