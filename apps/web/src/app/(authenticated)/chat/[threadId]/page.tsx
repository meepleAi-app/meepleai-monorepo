/**
 * `/chat/[threadId]` — un indirizzo vecchio (#5367, tappa 3 di #5297, compito D5; D8, D-2 del piano).
 *
 * Era la pagina di un thread. Ora una conversazione si legge nella chat del suo gioco, quindi questo indirizzo, che
 * usano i link di oggi (le notifiche, i segnalibri), legge il thread e porta lì con `?thread=` (`threadChatHref`): alla
 * chat del catalogo o a quella privata. Un thread senza gioco va a «Le tue conversazioni».
 *
 * Il thread di un gioco del catalogo uscito dalla libreria va alla stessa chat, che lo manda al catalogo
 * (`/games/[id]`) senza la conversazione (#5400): è la regola di `libraryGameRoute`, e «Le tue conversazioni» per
 * questo non lo elenca. Il thread resta: rimesso il gioco nella libreria, il link riapre la conversazione.
 *
 * Il rimando è sul client perché il gioco lo dice solo il thread. La lettura è quella della chat, sulla stessa chiave
 * (`chatThreadKeys.detail`) e con la stessa regola: un 404 (non c'è più) e un 403 (è di un altro utente) sono una
 * risposta, e la pagina lo dice senza ritentare e senza portare altrove; un guasto si richiede una volta, poi offre
 * «Riprova». Mentre legge mostra la forma della chat, dove di solito porta.
 *
 * In ogni stato la pagina ha un h1: «Questa conversazione non c’è più» quando non c'è, altrimenti, solo per chi legge
 * col lettore di schermo, «Apertura della conversazione».
 */

'use client';

import { use, useEffect, type JSX } from 'react';

import { useQuery } from '@tanstack/react-query';
import Link from 'next/link';
import { useRouter } from 'next/navigation';

import { GameChatSkeleton } from '@/components/features/game-chat/GameChatSkeleton';
import { InlineErrorBanner } from '@/components/ui/feedback/inline-error-banner';
import { chatThreadKeys } from '@/hooks/queries/chatThreadKeys';
import {
  isMissingThreadError,
  readChatThread,
  retryChatThreadRead,
} from '@/hooks/queries/useGameChatThread';
import { useDocumentTitle } from '@/hooks/useDocumentTitle';
import { threadChatHref } from '@/lib/chat/game-chat-href';

const CONVERSATIONS_HREF = '/chat';

interface ChatThreadRedirectPageProps {
  readonly params: Promise<{ threadId: string }>;
}

/** Il thread non c'è più, o non è dell'utente: nessun «Riprova», che darebbe la stessa risposta. */
function ConversationGone(): JSX.Element {
  return (
    <div className="mx-auto flex w-full max-w-[760px] flex-col items-center gap-2 px-5 py-16 text-center">
      <div
        aria-hidden="true"
        className="mb-2 flex h-[72px] w-[72px] items-center justify-center rounded-full bg-muted text-[32px]"
      >
        💬
      </div>
      <h1 className="mb-3 text-lg font-extrabold">Questa conversazione non c’è più</h1>
      <Link
        href={CONVERSATIONS_HREF}
        className="inline-flex min-h-12 w-full max-w-[260px] items-center justify-center rounded-xl bg-foreground px-5 text-base font-extrabold text-background no-underline outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2"
      >
        Le tue conversazioni
      </Link>
    </div>
  );
}

/** Il titolo della pagina mentre legge e dopo un guasto: la pagina non ha altro da dire che cosa sta facendo. */
function OpeningHeading(): JSX.Element {
  return <h1 className="sr-only">Apertura della conversazione</h1>;
}

function ConversationOpenError({ onRetry }: { readonly onRetry: () => void }): JSX.Element {
  return (
    <div className="mx-auto w-full max-w-[760px] pt-4">
      <OpeningHeading />
      <InlineErrorBanner
        message="Non è stato possibile aprire la conversazione."
        onRetry={onRetry}
        className="mx-4"
      />
    </div>
  );
}

export default function ChatThreadRedirectPage({
  params,
}: ChatThreadRedirectPageProps): JSX.Element {
  useDocumentTitle('Conversazione · MeepleAI');
  const { threadId } = use(params);
  const router = useRouter();
  const thread = useQuery({
    queryKey: chatThreadKeys.detail(threadId),
    queryFn: () => readChatThread(threadId),
    retry: retryChatThreadRead,
  });

  const target = thread.data ? (threadChatHref(thread.data) ?? CONVERSATIONS_HREF) : null;
  useEffect(() => {
    if (target) router.replace(target);
  }, [router, target]);

  if (isMissingThreadError(thread.error)) return <ConversationGone />;
  if (thread.isError) return <ConversationOpenError onRetry={() => void thread.refetch()} />;
  // Reading, or on the way to the chat.
  return (
    <>
      <OpeningHeading />
      <GameChatSkeleton />
    </>
  );
}
