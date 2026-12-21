/**
 * useRecentCompanions — le persone con cui l'utente ha giocato di recente, per il foglio «Chi gioca?» (#5315, tappa 2
 * di #5297): un tocco le fa sedere. Con un account hanno `userId`, un ospite siede per nome.
 *
 * `GET /api/v1/live-sessions/recent-companions`: le partite live create dall'utente negli ultimi 90 giorni (non quelle
 * in cui un altro lo ha fatto sedere, decisione del 2026-12-13), dall'ultima, al massimo otto; chi ha un account col
 * nome del suo profilo. Globali, non per gioco.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { RecentCompanionDto } from '@/lib/api/schemas/live-sessions.schemas';

import { liveSessionKeys } from './useLiveSession';

/**
 * Per quanto la lista vale senza rileggerla. Cambia solo dopo una partita: aprire e chiudere il foglio non la rilegge,
 * ma riaprirlo dopo una partita sì.
 */
export const RECENT_COMPANIONS_STALE_MS = 60_000;

export const recentCompanionsKeys = {
  all: [...liveSessionKeys.all, 'recentCompanions'] as const,
};

/**
 * @param enabled - Falso mentre il foglio è chiuso.
 */
export function useRecentCompanions(
  enabled: boolean = true
): UseQueryResult<RecentCompanionDto[], Error> {
  return useQuery<RecentCompanionDto[], Error>({
    queryKey: recentCompanionsKeys.all,
    queryFn: () => api.liveSessions.getRecentCompanions(),
    enabled,
    staleTime: RECENT_COMPANIONS_STALE_MS,
    // The app's client does not read again on mount, stale or not: the sheet mounts when it opens.
    refetchOnMount: true,
  });
}
