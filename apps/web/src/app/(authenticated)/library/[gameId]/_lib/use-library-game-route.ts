'use client';

/**
 * #5315 (tappa 2 di #5297): dove porta `/library/[gameId]` (`libraryGameRoute`), applicato. Lo usano la pagina del
 * gioco e la sua chat (`/library/[gameId]/agent`).
 *
 * - Reindirizza con `router.replace`: l'indirizzo che manda altrove non resta nella cronologia, e il tasto indietro non
 *   ci riporta.
 * - Quando la risposta in cache manderebbe altrove (`verify`), rilegge una volta, e decide sulla risposta nuova.
 *   L'app non rilegge da sola al montaggio (`refetchOnMount: false`, `lib/queryClient.ts`).
 */

import { useCallback, useEffect } from 'react';

import { useRouter } from 'next/navigation';

import { useLibraryGameDetail } from '@/hooks/queries/useLibrary';

import {
  libraryGameRoute,
  type LibraryGameRoute,
  type LibraryGameRouteParams,
} from './library-game-route';

export interface UseLibraryGameRouteResult {
  readonly route: LibraryGameRoute;
  /** Rilegge il gioco: il «Riprova» dello stato d'errore. */
  readonly retry: () => void;
}

export function useLibraryGameRoute(
  gameId: string,
  params: LibraryGameRouteParams = {}
): UseLibraryGameRouteResult {
  const router = useRouter();
  const query = useLibraryGameDetail(gameId);
  const route = libraryGameRoute(
    gameId,
    { data: query.data, isError: query.isError, isFresh: query.isFetchedAfterMount },
    params
  );

  const { refetch, isFetching } = query;
  const verify = route.kind === 'verify';
  useEffect(() => {
    if (verify && !isFetching) void refetch();
  }, [verify, isFetching, refetch]);

  const href = route.kind === 'redirect' ? route.href : null;
  useEffect(() => {
    if (href) router.replace(href);
  }, [href, router]);

  const retry = useCallback(() => {
    void refetch();
  }, [refetch]);

  return { route, retry };
}
