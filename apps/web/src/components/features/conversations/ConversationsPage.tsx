'use client';

/**
 * «Le tue conversazioni» (#5367, tappa 3 di #5297, compito D3, D9): quello che `/chat` mostra.
 *
 * Mockup approvato: `admin-mockups/design_files/page-game-chat.html`, state-10-conversations e
 * state-11-conversations-empty. Le conversazioni vengono dai thread veri (`useMyConversations`), dalla più recente,
 * divise in Oggi, Ultimi 7 giorni e Prima. Ogni riga è una `MeepleCard` `chat` `list` (K14, «Da verificare» 10b): la
 * copertina del gioco o 🎲, il titolo (`conversationTitle`: quello dato con «Rinomina», altrimenti la prima domanda), il
 * nome del gioco e quando. Un tocco riapre la conversazione nella chat del suo gioco; il menu della riga rinomina e
 * cancella con le finestre di C2, e la cancellazione chiede conferma. Qui non si inizia una conversazione: si inizia
 * dal gioco.
 *
 * Le finestre si aprono da una voce del menu, non da un `Dialog.Trigger`, quindi chiuse non riportano il fuoco da sole:
 * lo riporta la pagina al pulsante del menu della riga, o al titolo della pagina se la riga è stata cancellata.
 *
 * «Indietro» c'è solo sotto `lg`: riporta da dove si è arrivati (di solito la chat, da «Tutte le conversazioni»), o
 * alla libreria se la pagina è la prima della scheda.
 */

import { useEffect, useId, useRef, useState, type JSX, type ReactNode } from 'react';

import Link from 'next/link';
import { useRouter } from 'next/navigation';

import { MeepleCard, MeepleCardSkeleton } from '@/components/ui/data-display/meeple-card';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from '@/components/ui/navigation/dropdown-menu';
import { Button } from '@/components/ui/primitives/button';
import { useMyConversations } from '@/hooks/queries/useMyConversations';
import type { ConversationSummary } from '@/lib/api/schemas/chat-conversations.schemas';
import { conversationWhen, groupConversations } from '@/lib/chat/conversation-groups';
import { conversationTitle } from '@/lib/chat/conversation-title';
import { gameChatHref } from '@/lib/chat/game-chat-href';

import { ConversationDeleteDialog } from './ConversationDeleteDialog';
import { ConversationRenameDialog } from './ConversationRenameDialog';

const LIBRARY_HREF = '/library';
const LOAD_ERROR = 'Non è stato possibile leggere le tue conversazioni.';
const MORE_IN_EACH_GAME =
  'Qui ci sono le più recenti: le altre restano nella chat di ciascun gioco.';
const SKELETON_ROWS = 4;

const ITEM_CLASS = 'min-h-11 gap-3 rounded-md px-3 text-base font-bold';

/** Una finestra aperta dal menu di una riga, sulla conversazione di quella riga. */
type RowDialog = {
  readonly kind: 'rename' | 'delete';
  readonly conversation: ConversationSummary;
};

/** Apre una finestra; `opener` è il pulsante del menu, dove torna il fuoco quando la finestra si chiude. */
type RowAction = (opener: HTMLElement | null) => void;

function ItemLabel({ icon, children }: { icon: string; children: ReactNode }): JSX.Element {
  return (
    <>
      <span aria-hidden="true" className="w-5 shrink-0 text-center">
        {icon}
      </span>
      <span className="flex-1">{children}</span>
    </>
  );
}

function RowMenu({
  title,
  onRename,
  onDelete,
}: {
  readonly title: string;
  readonly onRename: RowAction;
  readonly onDelete: RowAction;
}): JSX.Element {
  const triggerRef = useRef<HTMLButtonElement>(null);
  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <button
          ref={triggerRef}
          type="button"
          aria-label={`Menu di «${title}»`}
          className="inline-flex h-11 w-11 shrink-0 items-center justify-center rounded-full text-xl font-extrabold text-muted-foreground outline-none hover:bg-muted focus-visible:ring-2 focus-visible:ring-ring data-[state=open]:bg-muted"
        >
          <span aria-hidden="true">⋯</span>
        </button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-52 max-w-[calc(100vw-1rem)]">
        <DropdownMenuItem className={ITEM_CLASS} onSelect={() => onRename(triggerRef.current)}>
          <ItemLabel icon="✎">Rinomina</ItemLabel>
        </DropdownMenuItem>
        <DropdownMenuItem className={ITEM_CLASS} onSelect={() => onDelete(triggerRef.current)}>
          <ItemLabel icon="🗑">Cancella</ItemLabel>
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

function ConversationRow({
  conversation,
  now,
  onRename,
  onDelete,
}: {
  readonly conversation: ConversationSummary;
  readonly now: Date;
  readonly onRename: RowAction;
  readonly onDelete: RowAction;
}): JSX.Element {
  const { game } = conversation;
  const title = conversationTitle(conversation);
  const subtitle = `${game.title} · ${conversationWhen(conversation.lastMessageAt, now)}`;
  return (
    <MeepleCard
      entity="chat"
      variant="list"
      title={title}
      subtitle={subtitle}
      imageUrl={game.coverUrl ?? undefined}
      coverEmoji="🎲"
      href={gameChatHref(game, { thread: conversation.id })}
      actionsSlot={<RowMenu title={title} onRename={onRename} onDelete={onDelete} />}
    />
  );
}

function ConversationsLoading(): JSX.Element {
  return (
    <>
      <p role="status" className="sr-only">
        Caricamento delle conversazioni…
      </p>
      <ul aria-busy="true" className="flex flex-col gap-2 px-4 pt-4">
        {Array.from({ length: SKELETON_ROWS }, (_, index) => (
          <li key={index}>
            <MeepleCardSkeleton variant="list" />
          </li>
        ))}
      </ul>
    </>
  );
}

function ConversationsLoadError({ onRetry }: { readonly onRetry: () => void }): JSX.Element {
  return (
    <div className="mx-4 mt-4 flex items-start gap-2 rounded-lg border border-border-strong bg-muted p-3 text-base text-foreground">
      <span aria-hidden="true">⚠️</span>
      <div className="min-w-0">
        <p role="alert">{LOAD_ERROR}</p>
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
  );
}

function ConversationsEmpty(): JSX.Element {
  return (
    <div className="flex flex-col items-center gap-2 px-5 py-16 text-center">
      <div
        aria-hidden="true"
        className="mb-2 flex h-[72px] w-[72px] items-center justify-center rounded-full bg-muted text-[32px]"
      >
        💬
      </div>
      <h2 className="text-lg font-extrabold">Nessuna conversazione, per ora</h2>
      <p className="mb-3 max-w-[300px] text-base text-muted-foreground">
        Apri un gioco della tua libreria e tocca «Chiedi alle regole»: le domande che fai finiscono
        qui.
      </p>
      <Link
        href={LIBRARY_HREF}
        className="inline-flex min-h-12 w-full max-w-[260px] items-center justify-center rounded-xl bg-foreground px-5 text-base font-extrabold text-background no-underline outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2"
      >
        Vai alla libreria
      </Link>
    </div>
  );
}

export function ConversationsPage(): JSX.Element {
  const router = useRouter();
  const conversations = useMyConversations();
  const groupIdPrefix = useId();
  const [dialog, setDialog] = useState<RowDialog | null>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const returnFocusRef = useRef<HTMLElement | null>(null);

  const goBack = (): void => {
    if (window.history.length > 1) router.back();
    else router.push(LIBRARY_HREF);
  };

  const openDialog =
    (kind: RowDialog['kind'], conversation: ConversationSummary): RowAction =>
    opener => {
      returnFocusRef.current = opener;
      setDialog({ kind, conversation });
    };

  const closeDialog = (open: boolean): void => {
    if (!open) setDialog(null);
  };

  // Chiusa una finestra, il fuoco va al pulsante del menu che l'ha aperta, o al titolo dopo una cancellazione, se
  // quell'elemento c'è ancora.
  useEffect(() => {
    if (dialog !== null) return;
    const target = returnFocusRef.current;
    returnFocusRef.current = null;
    if (target?.isConnected) target.focus();
  }, [dialog]);

  const list = conversations.data;
  const now = new Date();

  let body: JSX.Element;
  if (list) {
    const groups = groupConversations(list.items, now);
    body =
      groups.length === 0 ? (
        <ConversationsEmpty />
      ) : (
        <>
          {groups.map(group => {
            const labelId = `${groupIdPrefix}-${group.id}`;
            return (
              <section key={group.id} aria-labelledby={labelId}>
                <h2
                  id={labelId}
                  className="px-4 pb-1 pt-4 text-sm font-extrabold uppercase tracking-[.05em] text-muted-foreground"
                >
                  {group.label}
                </h2>
                <ul className="flex flex-col gap-2 px-4">
                  {group.items.map(conversation => (
                    <li key={conversation.id}>
                      <ConversationRow
                        conversation={conversation}
                        now={now}
                        onRename={openDialog('rename', conversation)}
                        onDelete={openDialog('delete', conversation)}
                      />
                    </li>
                  ))}
                </ul>
              </section>
            );
          })}
          {list.totalCount > list.items.length ? (
            <p className="px-4 pt-4 text-sm text-muted-foreground">{MORE_IN_EACH_GAME}</p>
          ) : null}
        </>
      );
  } else if (conversations.isError) {
    body = <ConversationsLoadError onRetry={() => void conversations.refetch()} />;
  } else {
    body = <ConversationsLoading />;
  }

  return (
    <div className="mx-auto w-full max-w-[760px] pb-6">
      <div className="flex items-center px-1.5 pt-1.5 lg:hidden">
        <button
          type="button"
          aria-label="Indietro"
          onClick={goBack}
          className="inline-flex h-11 w-11 items-center justify-center rounded-full pb-1 text-[32px] font-extrabold leading-none outline-none hover:bg-muted focus-visible:ring-2 focus-visible:ring-ring"
        >
          <span aria-hidden="true">‹</span>
        </button>
      </div>
      <div className="px-4 pb-1 lg:pt-5">
        {/* Focusable from code only: after a deletion its row is gone, and the focus comes here. */}
        <h1 ref={headingRef} tabIndex={-1} className="text-2xl font-extrabold outline-none">
          Le tue conversazioni
        </h1>
        <p className="mt-1 text-sm text-muted-foreground">
          Le domande sulle regole, gioco per gioco.
        </p>
      </div>

      {body}

      {dialog?.kind === 'rename' ? (
        <ConversationRenameDialog
          open
          onOpenChange={closeDialog}
          threadId={dialog.conversation.id}
          currentTitle={conversationTitle(dialog.conversation)}
          firstQuestion={dialog.conversation.firstQuestion}
          tint={dialog.conversation.game.tint}
        />
      ) : null}
      {dialog?.kind === 'delete' ? (
        <ConversationDeleteDialog
          open
          onOpenChange={closeDialog}
          threadId={dialog.conversation.id}
          title={conversationTitle(dialog.conversation)}
          gameName={dialog.conversation.game.title}
          // The row goes away with its menu: the focus goes to the page title.
          onDeleted={() => {
            returnFocusRef.current = headingRef.current;
          }}
        />
      ) : null}
    </div>
  );
}
