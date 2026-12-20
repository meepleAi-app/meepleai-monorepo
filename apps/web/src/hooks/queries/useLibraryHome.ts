/**
 * useLibraryHome — la libreria come home (#5464, tappa 4 di #5297): `GET /api/v1/library/home`, i giochi dell'utente
 * del catalogo e privati, in un solo elenco.
 *
 * La chiave sta sotto `libraryKeys.all`, ma questo **non basta** a tenerla fresca: le mutazioni della libreria
 * invalidano sotto-chiavi strette (`libraryKeys.lists()`, `stats()`, `gameStatus(id)`…), nessuna prefisso di
 * `['library', 'home']`, e con `refetchOnMount: false` la pagina mostrerebbe l'elenco in cache (e un link morto
 * per un gioco privato cancellato). Per questo ogni scrittura che cambia l'elenco, quando riesce, chiama
 * `invalidateLibraryHome` (`lib/library/library-home-cache.ts`): gli hook di `useLibrary.ts` per aggiungere,
 * togliere e cambiare un gioco, e i punti che scrivono con l'API diretta — creazione, modifica e cancellazione
 * dei giochi privati, aggiunta dal foglio e dall'onboarding. Chi invalida `libraryKeys.all` la rinnova già.
 *
 * Non ancora collegato: il giorno dell'ultima partita e la partita in corso (`lastCompletedAt`, `inProgress`)
 * cambiano quando una sessione si chiude o parte; fino ad allora si rileggono dopo due minuti, o al ritorno sulla
 * finestra.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { LibraryHomeResponse } from '@/lib/api/schemas/library-home.schemas';
import { libraryHomeKey } from '@/lib/library/library-home-cache';

export { libraryHomeKey };

export function useLibraryHome(): UseQueryResult<LibraryHomeResponse, Error> {
  return useQuery<LibraryHomeResponse, Error>({
    queryKey: libraryHomeKey,
    queryFn: () => api.library.getLibraryHome(),
    // Come la lista della libreria: cambia spesso, ma non a ogni schermata.
    staleTime: 2 * 60 * 1000,
  });
}
