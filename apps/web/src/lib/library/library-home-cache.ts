/**
 * La chiave della home «I miei giochi» e il modo di rinnovarla (#5464, tappa 4 di #5297).
 *
 * `/library` legge `GET /api/v1/library/home` con `refetchOnMount: false` (il default dell'app) e `staleTime`
 * di due minuti: chi torna sulla pagina dopo aver aggiunto, tolto o cambiato un gioco vede l'elenco in cache,
 * con un link morto se il gioco non c'è più. Ogni scrittura che cambia l'elenco, quando riesce, chiama
 * `invalidateLibraryHome`.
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
