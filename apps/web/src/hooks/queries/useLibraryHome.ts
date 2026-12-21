/**
 * useLibraryHome — la libreria come home (#5464, tappa 4 di #5297): `GET /api/v1/library/home`, i giochi dell'utente
 * del catalogo e privati, in un solo elenco.
 *
 * La chiave sta sotto `libraryKeys.all`, ma questo **non basta** a tenerla fresca. Primo: le mutazioni della libreria
 * invalidano sotto-chiavi strette (`libraryKeys.lists()`, `stats()`, `gameStatus(id)`…), nessuna prefisso di
 * `['library', 'home']`; per questo ogni scrittura che cambia l'elenco, quando riesce, chiama `invalidateLibraryHome`
 * (`lib/library/library-home-cache.ts`): gli hook di `useLibrary.ts` per aggiungere, togliere e cambiare un gioco, e i
 * punti che scrivono con l'API diretta — creazione, modifica e cancellazione dei giochi privati, aggiunta dal foglio e
 * dall'onboarding. Chi invalida `libraryKeys.all` la rinnova già.
 *
 * Secondo: `invalidateQueries` rilegge **solo le query con un osservatore montato**. Chi scrive da un'altra pagina (la
 * scheda del gioco, l'onboarding, la modifica di un gioco privato) lascia la home smontata: la voce resta in cache,
 * solo segnata come da rileggere. Il default dell'app, `refetchOnMount: false`, al ritorno su `/library` la mostrerebbe
 * com'è, con un link morto per un gioco privato cancellato. Per questo la query chiede `refetchOnMount: true`: rilegge
 * una voce invalidata o scaduta e lascia stare una fresca.
 *
 * Terzo: il pallino «regole pronte», il giorno dell'ultima partita e la partita in corso (`rulesReady`,
 * `lastCompletedAt`, `inProgress`) non cambiano con la libreria ma con due altre scritture, ed entrambe rinnovano la
 * home: la dichiarazione di possesso (`OwnershipDeclarationDialog`, per tutti i punti che la offrono) e ogni cambio di
 * stato di una partita (avvia, pausa, riprendi, completa), tramite `invalidateLiveSessionDependents`
 * (`hooks/queries/useInProgressLiveSession.ts`), la stessa chiamata che rinnova la barra. Ciò che nessuna scrittura del
 * client annuncia (un PDF che finisce l'indicizzazione, una partita sull'altro telefono) si rilegge al ritorno sulla
 * pagina dopo due minuti, o sulla finestra.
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
    // Al ritorno sulla pagina rilegge una voce invalidata da una scrittura fatta altrove, o scaduta; una fresca no.
    // Il default dell'app (`false`) la mostrerebbe com'è: `invalidateQueries` non tocca una query smontata.
    refetchOnMount: true,
  });
}
