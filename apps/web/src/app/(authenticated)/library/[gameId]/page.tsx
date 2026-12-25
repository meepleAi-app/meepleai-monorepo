/**
 * `/library/[gameId]` — la pagina del gioco (#5315, tappa 2 di #5297, decisioni 10, 11 e 12 del piano).
 *
 * Per un gioco del catalogo nella libreria (anche nella lista dei desideri) monta `GamePage`, in un solo montaggio a ogni
 * larghezza. Le altre strade le decide `libraryGameRoute`, su una risposta letta con la pagina montata:
 * - un gioco del catalogo che non è nella libreria → `/games/[id]`; un gioco privato → `/library/private/[id]`, con
 *   `?play=1`; un id che non c'è → «non trovato»;
 * - `?tab=aiChat`, il link delle notifiche (`NotificationRoutes.cs`, `notification-routes.ts`) → la chat del gioco,
 *   `/library/[gameId]/agent`. Gli altri valori di `?tab=` della vecchia pagina a schede si ignorano.
 * - `?play=1` (dove porta `/sessions/new?gameId=`) apre il foglio «Chi gioca?» all'arrivo; poi `play` esce
 *   dall'indirizzo, così un ricaricamento o il tasto indietro non lo riaprono.
 *
 * Il librogame (`isLibroGame`) resta sulla sua vista, `LibroGameDetailView`, con i suoi libri. Lì `?play=1` non apre
 * niente (le sue partite partono dalla campagna) ed esce comunque dall'indirizzo.
 */

'use client';

import { useEffect, type JSX } from 'react';

import { useParams, useSearchParams } from 'next/navigation';

import { gamePageModelFromLibrary } from '@/components/features/game-page/game-page-model';
import { GamePage } from '@/components/features/game-page/GamePage';
import { GamePageSkeleton } from '@/components/features/game-page/GamePageSkeleton';
import {
  LibraryGameError,
  LibraryGameNotFound,
} from '@/components/features/game-page/LibraryGameStates';
import { LibroGameDetailView } from '@/components/features/gamebook/LibroGameDetailView';
import { useGameBooks } from '@/hooks/useGameBooks';
import { GameRefKind } from '@/lib/api/gamebook';

import { useLibraryGameRoute } from './_lib/use-library-game-route';

export default function LibraryGameDetailPage(): JSX.Element {
  const params = useParams<{ gameId: string }>();
  const gameId = params?.gameId ?? '';
  const searchParams = useSearchParams();
  const play = searchParams?.get('play') === '1';

  const { route, retry } = useLibraryGameRoute(gameId, { tab: searchParams?.get('tab'), play });

  // SI-6 (#2637): the game's 1..N GameBooks, for the libro-game view. The seeded community books live on the
  // SharedGame; the endpoint returns [] for games without books.
  const { data: gameBooks, isLoading: gameBooksLoading } = useGameBooks(
    gameId ? { id: gameId, kind: GameRefKind.Shared } : null
  );

  // `?play=1` opened the sheet (GamePage reads it once, at mount): it leaves the address now. The libro-game view has
  // no sheet (its games start from the campaign), so there `play` only leaves. Only the address: the page is already
  // on screen, and `router.replace` would change it only once the server had sent the page again, seconds under load
  // (#5573). Next carries `history.replaceState` into `useSearchParams`.
  const shown = route.kind === 'owned' || route.kind === 'libro';
  const query = searchParams?.toString() ?? '';
  useEffect(() => {
    if (!shown || !play) return;
    const next = new URLSearchParams(query);
    next.delete('play');
    const rest = next.toString();
    window.history.replaceState(null, '', `/library/${gameId}${rest ? `?${rest}` : ''}`);
  }, [shown, play, query, gameId]);

  switch (route.kind) {
    case 'loading':
    case 'verify':
    case 'redirect':
      return <GamePageSkeleton />;
    case 'error':
      return <LibraryGameError onRetry={retry} />;
    case 'not-found':
      return <LibraryGameNotFound />;
    case 'libro':
      return (
        <LibroGameDetailView
          gameDetail={route.detail}
          books={gameBooks ?? []}
          booksLoading={gameBooksLoading}
        />
      );
    case 'owned':
      return <GamePage model={gamePageModelFromLibrary(route.detail)} sheetOpenOnMount={play} />;
  }
}
