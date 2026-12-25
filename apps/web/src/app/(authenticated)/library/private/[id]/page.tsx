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
 * - Il titolo del documento dice ciò che dice la pagina, con le parole di `/library/[gameId]` (WCAG 2.4.2: lo legge
 *   l'annunciatore di rotta), e torna quello di prima quando la pagina se ne va. Qui e non in un layout: sotto c'è
 *   `/toolkit/configure`, che ha il suo.
 * - Il librogame (`isLibroGame`) non monta la pagina del gioco: va alla sua vista su `/library/[gameId]`, come da
 *   `/games/[id]` (C5). Non è un ciclo: `/library/[gameId]` tiene il librogame da qualunque fonte.
 * - «Non trovato», «non si è caricato» e la rottura della pagina tornano all'elenco dei giochi privati, non all'hub di
 *   `/library`, che non li elenca.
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
  PRIVATE_GAMES_BACK,
} from '@/components/features/game-page/LibraryGameStates';
import { usePrivateGame } from '@/hooks/queries/useLibrary';
import { useDocumentTitle } from '@/hooks/useDocumentTitle';
import { useTranslation } from '@/hooks/useTranslation';
import { isLibroGame } from '@/lib/games/is-libro-game';

const DOCUMENT_TITLE = 'pages.library.gameDetail.documentTitle';

/** What the page says while it does not show the game: each is also the key of its document title. */
type NoGame = 'loading' | 'error' | 'notFound';

function noGame(read: {
  readonly game: unknown;
  readonly isError: boolean;
  readonly isFetchedAfterMount: boolean;
}): NoGame {
  if (!read.isFetchedAfterMount) return 'loading';
  // A fault comes before «not found»: a `null` left in the cache stays the data when its rereading fails.
  if (read.isError) return 'error';
  return read.game === null ? 'notFound' : 'loading';
}

export default function PrivateGamePage(): JSX.Element {
  const params = useParams<{ id: string }>();
  const id = params?.id ?? '';
  const router = useRouter();
  const searchParams = useSearchParams();
  const play = searchParams?.get('play') === '1';
  const { t } = useTranslation();

  const { data: game, isError, isFetchedAfterMount, isFetching, refetch } = usePrivateGame(id);

  // A «not found» from the cache of an earlier visit (the app does not read again on mount) is read again first.
  const verify = game === null && !isFetchedAfterMount;
  useEffect(() => {
    if (verify && !isFetching) void refetch();
  }, [verify, isFetching, refetch]);

  // A gamebook keeps its own view on /library/[gameId], from any source (`libraryGameRoute`), as /games/[id] already
  // sends it there: the game page is not mounted for it. No cycle: /library/[gameId] never sends a gamebook here.
  const libro = game ? isLibroGame({ gameTitle: game.title }) : false;
  useEffect(() => {
    if (libro) router.replace(`/library/${id}`);
  }, [libro, id, router]);

  // `?play=1` opened the sheet (GamePage reads it once, at mount): it leaves the address now. Only the address: the
  // page is already on screen, and `router.replace` would change it only once the server had sent the page again,
  // seconds under load (#5573). Next carries `history.replaceState` into `useSearchParams`.
  const shown = Boolean(game) && !libro;
  const query = searchParams?.toString() ?? '';
  useEffect(() => {
    if (!shown || !play) return;
    const next = new URLSearchParams(query);
    next.delete('play');
    const rest = next.toString();
    window.history.replaceState(null, '', `/library/private/${id}${rest ? `?${rest}` : ''}`);
  }, [shown, play, query, id]);

  const state = game ? null : noGame({ game, isError, isFetchedAfterMount });

  const documentTitle = game
    ? t(`${DOCUMENT_TITLE}.format`, { gameName: game.title })
    : t(`${DOCUMENT_TITLE}.${state}`);
  // #5315: kept over the `<title>` Next mounts again after a client navigation, and gone with the page.
  useDocumentTitle(documentTitle);

  if (libro) return <GamePageSkeleton />;
  if (game) return <GamePage model={gamePageModelFromPrivate(game)} sheetOpenOnMount={play} />;
  if (state === 'error') {
    return <LibraryGameError onRetry={() => void refetch()} back={PRIVATE_GAMES_BACK} />;
  }
  if (state === 'notFound') return <LibraryGameNotFound back={PRIVATE_GAMES_BACK} />;
  return <GamePageSkeleton />;
}
