/**
 * useMyActiveLiveSessions — le partite live che l'utente ha creato e non ha finito (`Setup`, `InProgress`, `Paused`),
 * per «Le tue partite» (`/sessions`): `GET /api/v1/live-sessions/active` (#4755).
 *
 * La pagina leggeva `GET /sessions/active`, cioè le `GameSession` compagne. Quelle esistono solo per una partita su un
 * gioco, e solo dopo l'avvio: una partita a nome libero non compariva mai, e il titolo era l'id del gioco.
 *
 * La chiave sta sotto `liveSessionKeys`, non sotto `sessionsKeys.active()`: `usePauseSession` riscrive in modo
 * ottimistico ogni query sotto quella chiave aspettandosi `{ sessions: [...] }`, e questa lista è un array.
 *
 * Con i default dell'app (cinque minuti di freschezza, niente rilettura al montaggio) una partita avviata o finita dopo
 * la prima visita non comparirebbe al ritorno sulla pagina: la lista si rilegge a ogni montaggio. Dalla pagina nessuno
 * cambia lo stato di una partita, quindi basta così; da un altro telefono arriva al ritorno sulla finestra.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { LiveSessionSummaryDto } from '@/lib/api/schemas/live-sessions.schemas';

import { liveSessionKeys } from './useLiveSession';

export const myActiveLiveSessionsKey = [...liveSessionKeys.all, 'active'] as const;

export function useMyActiveLiveSessions(): UseQueryResult<LiveSessionSummaryDto[], Error> {
  return useQuery<LiveSessionSummaryDto[], Error>({
    queryKey: myActiveLiveSessionsKey,
    queryFn: () => api.liveSessions.getActive(),
    staleTime: 30_000,
    refetchOnMount: 'always',
    refetchOnWindowFocus: true,
  });
}
