/**
 * useInProgressLiveSession — la partita che l'utente sta giocando, per la barra in cima a ogni pagina (#5464, tappa 4
 * di #5297): `GET /api/v1/live-sessions/in-progress`. Dato `null` se non c'è una partita iniziata e non finita, o se
 * l'utente non ha accesso.
 *
 * La barra legge il server, non uno store del client: c'è anche dopo un ricaricamento e su un altro dispositivo. Il
 * prezzo è che chi cambia lo stato di una partita (avvia, pausa, riprendi, completa) deve dirlo qui, con
 * {@link invalidateLiveSessionDependents} (o l'hook {@link useInvalidateInProgressLiveSession}): con i default
 * dell'app (cinque minuti di freschezza, niente rilettura al montaggio) la barra altrimenti direbbe «In corso» per una
 * partita già finita fino al giro successivo.
 *
 * Le letture che dipendono dalle partite sono **due**: la barra e la home della libreria (il «in corso» e il giorno
 * dell'ultima partita di una carta). Le rinnova una funzione sola, perché un punto che ne invalidasse una e scordasse
 * l'altra lascerebbe la carta e la barra in disaccordo fino a due minuti (#5464).
 */

import { useCallback } from 'react';

import {
  useQuery,
  useQueryClient,
  type QueryClient,
  type UseQueryResult,
} from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { InProgressLiveSession } from '@/lib/api/schemas/in-progress-live-session.schemas';
import { invalidateLibraryHome } from '@/lib/library/library-home-cache';
import { getQueryClient } from '@/lib/queryClient';

export const inProgressLiveSessionKey = ['live-sessions', 'in-progress'] as const;

export function useInProgressLiveSession(): UseQueryResult<InProgressLiveSession | null, Error> {
  return useQuery<InProgressLiveSession | null, Error>({
    queryKey: inProgressLiveSessionKey,
    queryFn: () => api.liveSessions.getInProgress(),
    // Una partita che comincia, si ferma o finisce sull'altro telefono arriva con la rilettura di un minuto o al
    // ritorno sulla finestra; sul proprio, con l'invalidazione.
    staleTime: 30_000,
    refetchInterval: 60_000,
    refetchOnWindowFocus: true,
    retry: 1,
  });
}

/**
 * Il gesto di chi ha cambiato lo stato di una partita (avvia, pausa, riprendi, completa): la barra e la home della
 * libreria la rileggono. **L'unico punto** che invalida `inProgressLiveSessionKey`: chi ha un `QueryClient` lo passa;
 * chi non è un componente (uno store) usa quello del browser, lo stesso che `QueryProvider` monta.
 */
export function invalidateLiveSessionDependents(queryClient: QueryClient = getQueryClient()): void {
  void queryClient.invalidateQueries({ queryKey: inProgressLiveSessionKey });
  void invalidateLibraryHome(queryClient);
}

/** Il gesto di chi ha cambiato lo stato di una partita, per un componente. Stabile fra un render e l'altro. */
export function useInvalidateInProgressLiveSession(): () => void {
  const queryClient = useQueryClient();
  return useCallback(() => {
    invalidateLiveSessionDependents(queryClient);
  }, [queryClient]);
}
