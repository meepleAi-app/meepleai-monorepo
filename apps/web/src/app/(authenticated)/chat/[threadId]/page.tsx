/**
 * `/chat/[threadId]` — un indirizzo vecchio (#5367, tappa 3 di #5297, compito D5; D8, D-2 del piano).
 *
 * Era la pagina di un thread. Ora una conversazione si legge nella chat del suo gioco, quindi questo indirizzo, che
 * usano i link di oggi (le notifiche, i segnalibri), legge il thread e porta lì con `?thread=` (`threadChatHref`): alla
 * chat del catalogo o a quella privata. Un thread senza gioco va a «Le tue conversazioni».
 *
 * Il rimando è sul client perché il gioco lo dice solo il thread. La lettura è quella della chat, sulla stessa chiave
 * (`chatThreadKeys.detail`) e con la stessa regola: un 404 (non c'è più) e un 403 (è di un altro utente) sono una
 * risposta, e la pagina lo dice senza ritentare e senza portare altrove; un guasto si richiede una volta, poi offre
 * «Riprova». Mentre legge mostra la forma della chat, dove di solito porta.
 */

'use client';

import { use, useEffect, type JSX } from 'react';

import { useQuery } from '@tanstack/react-query';
import Link from 'next/link';
import { useRouter } from 'next/navigation';

import { GameChatSkeleton } from '@/components/features/game-chat/GameChatSkeleton';
import { Button } from '@/components/ui/primitives/button';
import { chatThreadKeys } from '@/hooks/queries/chatThreadKeys';
import {
  isMissingThreadError,
  readChatThread,
  retryChatThreadRead,
} from '@/hooks/queries/useGameChatThread';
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

function ConversationOpenError({ onRetry }: { readonly onRetry: () => void }): JSX.Element {
  return (
    <div className="mx-auto w-full max-w-[760px] pt-4">
      <div className="mx-4 flex items-start gap-2 rounded-lg border border-border-strong bg-muted p-3 text-base text-foreground">
        <span aria-hidden="true">⚠️</span>
        <div className="min-w-0">
          <p role="alert">Non è stato possibile aprire la conversazione.</p>
          <Button
            type="button"
            variant="outline"
            className="mt-2 border-border-strong font-extrabold"
            onClick={onRetry}
          >
            <span aria-hidden="true">↻</span> Riprova
          </Button>
        </div>
      </div>
    </div>
  );
}

export default function ChatThreadRedirectPage({
  params,
}: ChatThreadRedirectPageProps): JSX.Element {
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
  return <GameChatSkeleton />;
}
