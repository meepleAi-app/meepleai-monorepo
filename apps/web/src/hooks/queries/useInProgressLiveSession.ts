/**
 * useInProgressLiveSession — la partita che l'utente sta giocando, per la barra in cima a ogni pagina (#5464, tappa 4
 * di #5297): `GET /api/v1/live-sessions/in-progress`. Dato `null` se non c'è una partita iniziata e non finita, o se
 * l'utente non ha accesso.
 *
 * La barra legge il server, non uno store del client: c'è anche dopo un ricaricamento e su un altro dispositivo. Il
 * prezzo è che chi cambia lo stato di una partita (avvia, pausa, riprendi, completa) deve dirlo qui, con
 * {@link useInvalidateInProgressLiveSession}: con i default dell'app (cinque minuti di freschezza, niente rilettura al
 * montaggio) la barra altrimenti direbbe «In corso» per una partita già finita fino al giro successivo.
 */

import { useCallback } from 'react';

import { useQuery, useQueryClient, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { InProgressLiveSession } from '@/lib/api/schemas/in-progress-live-session.schemas';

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

/** Il gesto di chi ha cambiato lo stato di una partita: la barra la rilegge. Stabile fra un render e l'altro. */
export function useInvalidateInProgressLiveSession(): () => void {
  const queryClient = useQueryClient();
  return useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: inProgressLiveSessionKey });
  }, [queryClient]);
}
