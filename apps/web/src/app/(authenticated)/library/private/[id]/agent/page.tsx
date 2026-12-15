/**
 * `/library/private/[id]/agent` — la chat di un gioco privato (#5367, tappa 3 di #5297, compito C20; D8). La stessa chat
 * del gioco del catalogo (`GameChatPage`), costruita dal gioco privato con `gamePageModelFromPrivate`: la testata nella
 * tinta del gioco (Terracotta senza copertina) e il suo titolo.
 *
 * Quale conversazione si apre lo dice l'indirizzo, come per il catalogo: `?thread=<id>` quel thread, `?new=1` una
 * conversazione nuova, niente l'ultima. Quando la chat non mostra più ciò che l'indirizzo chiedeva lo ripulisce.
 *
 * La lettura e la verifica della cache sono quelle di `/library/private/[id]`:
 * - un id che non è un gioco privato dell'utente (404, o 403 per il gioco di un altro: `usePrivateGame` dà `null`) →
 *   «non trovato». Un guasto o la rete → «Riprova». L'uno e l'altro si dicono solo su una risposta letta con la pagina
 *   montata: un «non trovato» rimasto in cache da una visita di prima si rilegge. Un gioco già mostrato resta quando una
 *   rilettura fallisce (React Query tiene l'ultima risposta);
 * - «non trovato» e «non si è caricato» tornano all'elenco dei giochi privati, non all'hub di `/library`, che non li
 *   elenca.
 *
 * Il librogame privato monta la chat come ogni gioco: non va alla sua vista, che è della pagina del gioco.
 */

'use client';

import { useEffect, type JSX } from 'react';

import { useParams, useRouter, useSearchParams } from 'next/navigation';

import { GameChatPage } from '@/components/features/game-chat/GameChatPage';
import { GameChatSkeleton } from '@/components/features/game-chat/GameChatSkeleton';
import { gamePageModelFromPrivate } from '@/components/features/game-page/game-page-model';
import {
  LibraryGameError,
  LibraryGameNotFound,
  PRIVATE_GAMES_BACK,
} from '@/components/features/game-page/LibraryGameStates';
import { usePrivateGame } from '@/hooks/queries/useLibrary';
import { gameChatHref, threadSelectionFromParams } from '@/lib/chat/game-chat-href';

export default function PrivateGameChatPage(): JSX.Element {
  const params = useParams<{ id: string }>();
  const id = params?.id ?? '';
  const router = useRouter();
  const selection = threadSelectionFromParams(useSearchParams());

  const { data: game, isError, isFetchedAfterMount, isFetching, refetch } = usePrivateGame(id);

  // A «not found» from the cache of an earlier visit (the app does not read again on mount) is read again first.
  const verify = game === null && !isFetchedAfterMount;
  useEffect(() => {
    if (verify && !isFetching) void refetch();
  }, [verify, isFetching, refetch]);

  if (game) {
    return (
      <GameChatPage
        model={gamePageModelFromPrivate(game)}
        selection={selection}
        onAddressConsumed={() =>
          router.replace(gameChatHref({ kind: 'private', id }), { scroll: false })
        }
      />
    );
  }
  // A fault comes before «not found»: a `null` left in the cache stays the data when its rereading fails.
  if (isFetchedAfterMount && isError) {
    return <LibraryGameError onRetry={() => void refetch()} back={PRIVATE_GAMES_BACK} />;
  }
  if (isFetchedAfterMount && game === null)
    return <LibraryGameNotFound back={PRIVATE_GAMES_BACK} />;
  return <GameChatSkeleton />;
}
