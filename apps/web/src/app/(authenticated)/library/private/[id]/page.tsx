/**
 * `/library/private/[id]` — la pagina di un gioco privato (#5315, tappa 2 di #5297, task C4 del piano).
 *
 * La stessa pagina del gioco del catalogo (`GamePage`, decisione 12), costruita dal gioco privato con
 * `gamePageModelFromPrivate`, in un solo montaggio a ogni larghezza: la fascia nella tinta del gioco (Terracotta per un
 * gioco senza copertina), «Gioca adesso» anche senza regole, il caricamento del PDF nella sezione «Regole e documenti»,
 * «Strumenti» verso la configurazione del toolkit privato. Niente regole della casa.
 *
 * - Un id che non è un gioco privato dell'utente (404, o 403 per il gioco di un altro: `usePrivateGame` dà `null`) →
 *   «non trovato». Un guasto o la rete → «Riprova». L'uno e l'altro si dicono solo su una risposta letta con la pagina
 *   montata: un «non trovato» rimasto in cache da una visita di prima si rilegge, come in `/library/[gameId]`. Un gioco
 *   già mostrato resta quando una rilettura fallisce (React Query tiene l'ultima risposta).
 * - `?play=1` apre il foglio «Chi gioca?» all'arrivo (ci portano `/library/[gameId]` per un id privato e
 *   `/sessions/new?gameId=`); poi `play` esce dall'indirizzo, così un ricaricamento o il tasto indietro non lo riaprono.
 */

'use client';

import { useEffect, type JSX } from 'react';

import { useParams, useRouter, useSearchParams } from 'next/navigation';

import { gamePageModelFromPrivate } from '@/components/features/game-page/game-page-model';
import { GamePage } from '@/components/features/game-page/GamePage';
import { GamePageSkeleton } from '@/components/features/game-page/GamePageSkeleton';
import {
  LibraryGameError,
  LibraryGameNotFound,
} from '@/components/features/game-page/LibraryGameStates';
import { usePrivateGame } from '@/hooks/queries/useLibrary';

export default function PrivateGamePage(): JSX.Element {
  const params = useParams<{ id: string }>();
  const id = params?.id ?? '';
  const router = useRouter();
  const searchParams = useSearchParams();
  const play = searchParams?.get('play') === '1';

  const { data: game, isError, isFetchedAfterMount, isFetching, refetch } = usePrivateGame(id);

  // A «not found» from the cache of an earlier visit (the app does not read again on mount) is read again first.
  const verify = game === null && !isFetchedAfterMount;
  useEffect(() => {
    if (verify && !isFetching) void refetch();
  }, [verify, isFetching, refetch]);

  // `?play=1` opened the sheet (GamePage reads it once, at mount): it leaves the address now.
  const shown = Boolean(game);
  const query = searchParams?.toString() ?? '';
  useEffect(() => {
    if (!shown || !play) return;
    const next = new URLSearchParams(query);
    next.delete('play');
    const rest = next.toString();
    router.replace(`/library/private/${id}${rest ? `?${rest}` : ''}`, { scroll: false });
  }, [shown, play, query, id, router]);

  if (game) {
    return <GamePage model={gamePageModelFromPrivate(game)} sheetOpenOnMount={play} />;
  }
  if (!isFetchedAfterMount) return <GamePageSkeleton />;
  if (isError) return <LibraryGameError onRetry={() => void refetch()} />;
  if (game === null) return <LibraryGameNotFound />;
  return <GamePageSkeleton />;
}
