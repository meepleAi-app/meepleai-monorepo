/**
 * #5464 (tappa 4 di #5297): la ricerca e i tre filtri della libreria come home. Il server manda l'elenco intero
 * (`GET /api/v1/library/home`) e il filtro è del client: con qualche decina di giochi non serve una pagina per volta, e
 * la ricerca risponde a ogni tasto.
 *
 * - **ricerca:** nel titolo, senza badare a maiuscole, accenti e spazi agli estremi; vale con qualunque filtro;
 * - **`all`:** tutti, in ordine di titolo;
 * - **`rules-ready`:** solo i giochi con le regole pronte, in ordine di titolo;
 * - **`recent`:** solo i giochi con una partita in corso o già giocati: prima quelli in corso, poi dal più recente,
 *   poi a pari data per titolo.
 */

import { parseLastCompleted, type LibraryHomeGame } from '@/lib/api/schemas/library-home.schemas';

export type LibraryHomeFilter = 'all' | 'rules-ready' | 'recent';

// `sensitivity: 'base'`: «Èra» e «Era», «azul» e «Azul» sono lo stesso titolo per l'ordine. Un solo collator: crearne
// uno a ogni confronto costa più dell'ordinamento.
const TITLE_COLLATOR = new Intl.Collator('it', { sensitivity: 'base' });

/** Il testo di una ricerca o di un titolo, ridotto a ciò che si confronta: senza accenti, in minuscolo. */
function normalizeForSearch(text: string): string {
  return text
    .trim()
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .toLocaleLowerCase('it');
}

function compareByTitle(a: LibraryHomeGame, b: LibraryHomeGame): number {
  return TITLE_COLLATOR.compare(a.title, b.title);
}

/** L'istante dell'ultima partita; una data illeggibile vale «la più vecchia», non un errore. */
function lastCompletedTime(game: LibraryHomeGame): number {
  return parseLastCompleted(game.lastCompletedAt)?.getTime() ?? Number.NEGATIVE_INFINITY;
}

function compareRecent(a: LibraryHomeGame, b: LibraryHomeGame): number {
  if (a.inProgress !== b.inProgress) return a.inProgress ? -1 : 1;
  const timeA = lastCompletedTime(a);
  const timeB = lastCompletedTime(b);
  // Il più recente per primo. Due giochi in corso senza data, o con date illeggibili, sono pari: il titolo decide.
  if (timeA !== timeB) return timeB > timeA ? 1 : -1;
  return compareByTitle(a, b);
}

/**
 * I giochi da mostrare per un filtro e una ricerca. Non modifica l'elenco ricevuto.
 */
export function filterLibraryHome(
  games: readonly LibraryHomeGame[],
  filter: LibraryHomeFilter,
  query: string
): LibraryHomeGame[] {
  const needle = normalizeForSearch(query);
  const matching = games.filter(game => {
    if (needle !== '' && !normalizeForSearch(game.title).includes(needle)) return false;
    switch (filter) {
      case 'rules-ready':
        return game.rulesReady;
      case 'recent':
        return game.inProgress || game.lastCompletedAt !== null;
      case 'all':
        return true;
    }
  });
  return matching.sort(filter === 'recent' ? compareRecent : compareByTitle);
}
