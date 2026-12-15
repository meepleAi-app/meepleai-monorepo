/**
 * `/library/[gameId]/agent` — la chat del gioco (#5367, tappa 3 di #5297, compito C20; D8). Una per gioco, uguale su
 * telefono e desktop: la pagina compone il modello del gioco dal dettaglio della libreria e monta `GameChatPage`, che
 * legge lo stato delle regole e sceglie fra lo scheletro, il cancello delle regole e la chat.
 *
 * Ci portano «Chiedi alle regole» della pagina del gioco, «Le tue conversazioni» e i rimandi di `/chat`, col vecchio
 * `?tab=aiChat` delle notifiche (la pagina del gioco lo manda qui: `LEGACY_CHAT_TAB`). Qui nessun link riporta a
 * `?tab=aiChat`, quindi nessun ciclo.
 *
 * Quale conversazione si apre lo dice l'indirizzo: `?thread=<id>` quel thread, `?new=1` una conversazione nuova, niente
 * l'ultima (`threadSelectionFromParams`). La chat lo legge all'apertura; quando non mostra più ciò che l'indirizzo
 * chiedeva (una conversazione nuova, il primo invio che crea il thread, un thread che non si apre) lo ripulisce,
 * `onAddressConsumed`, e un ricaricamento riapre l'ultima.
 *
 * Dove porta un id che non è un gioco del catalogo nella libreria lo decide `libraryGameRoute`, come per la pagina del
 * gioco: un gioco privato va alla sua chat (`/library/private/[id]/agent`) con la conversazione chiesta, uno del
 * catalogo fuori dalla libreria al catalogo. Il librogame monta la chat, come ogni gioco: non torna alla sua vista.
 */

'use client';

import type { JSX } from 'react';

import { useParams, useRouter, useSearchParams } from 'next/navigation';

import { GameChatPage } from '@/components/features/game-chat/GameChatPage';
import { GameChatSkeleton } from '@/components/features/game-chat/GameChatSkeleton';
import { gamePageModelFromLibrary } from '@/components/features/game-page/game-page-model';
import {
  LibraryGameError,
  LibraryGameNotFound,
} from '@/components/features/game-page/LibraryGameStates';
import {
  gameChatHref,
  threadSelectionFromParams,
  type GameChatHrefOptions,
  type ThreadSelection,
} from '@/lib/chat/game-chat-href';

import { useLibraryGameRoute } from '../_lib/use-library-game-route';

/** La conversazione che chiede l'indirizzo, come la vuole `gameChatHref`: serve a un gioco privato, che va alla sua chat. */
function chatOptionsOf(selection: ThreadSelection): GameChatHrefOptions | undefined {
  if (selection.kind === 'thread') return { thread: selection.id };
  if (selection.kind === 'new') return { fresh: true };
  return undefined;
}

export default function LibraryGameChatPage(): JSX.Element {
  const params = useParams<{ gameId: string }>();
  const gameId = params?.gameId ?? '';
  const router = useRouter();
  const selection = threadSelectionFromParams(useSearchParams());
  const { route, retry } = useLibraryGameRoute(gameId, {
    chat: { options: chatOptionsOf(selection) },
  });

  switch (route.kind) {
    case 'loading':
    case 'verify':
    case 'redirect':
      return <GameChatSkeleton />;
    case 'error':
      return <LibraryGameError onRetry={retry} />;
    case 'not-found':
      return <LibraryGameNotFound />;
    case 'owned':
    case 'libro':
      return (
        <GameChatPage
          model={gamePageModelFromLibrary(route.detail)}
          selection={selection}
          onAddressConsumed={() =>
            router.replace(gameChatHref({ kind: 'catalog', id: gameId }), { scroll: false })
          }
        />
      );
  }
}
