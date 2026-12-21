/**
 * La chiave della home «I miei giochi» e il modo di rinnovarla (#5464, tappa 4 di #5297).
 *
 * `/library` legge `GET /api/v1/library/home` con `staleTime` di due minuti. Ogni scrittura che cambia l'elenco, quando
 * riesce, chiama `invalidateLibraryHome`: la voce si segna come da rileggere, e **si rilegge subito solo se la home è
 * montata** (`invalidateQueries` non tocca una query senza osservatori). Chi scrive da un'altra pagina la lascia in
 * cache, invalidata: è `refetchOnMount: true` in `useLibraryHome` a rileggerla al ritorno, invece di mostrare l'elenco
 * vecchio (con un link morto per un gioco privato cancellato). Senza quell'opzione, il default dell'app
 * (`refetchOnMount: false`) la mostrerebbe com'è.
 *
 * Sta in un modulo suo, leggero, perché la usano anche componenti e store che non sono hook di React Query e
 * i cui test non montano un `QueryClientProvider`: senza un client passato, si usa quello del browser
 * (`getQueryClient`, lo stesso che `QueryProvider` monta). Sotto `['library']`: chi invalida `libraryKeys.all`
 * rinnova anche la home, e `useLibraryHome.test` lo fissa.
 */

import { getQueryClient } from '@/lib/queryClient';

import type { QueryClient } from '@tanstack/react-query';

export const libraryHomeKey = ['library', 'home'] as const;

export function invalidateLibraryHome(queryClient: QueryClient = getQueryClient()): Promise<void> {
  return queryClient.invalidateQueries({ queryKey: libraryHomeKey });
}
