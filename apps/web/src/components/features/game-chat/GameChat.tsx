'use client';

/**
 * GameChat — la chat del gioco, composta (#5367, tappa 3 di #5297, compito C19; D1, D4, D6, D7, D14, D15). Mockup
 * approvato: `admin-mockups/design_files/page-game-chat.html`.
 *
 * Una chat per gioco, uguale su telefono e desktop: la testata nella tinta del gioco col menu «⋯», la conversazione e il
 * campo della domanda in una colonna larga al più 740 px, e, aperta da un riferimento, la pagina del manuale (accanto da
 * 1024 px, a tutto schermo sotto).
 *
 * Quale conversazione la dice la selezione, che parte dall'indirizzo (`initialSelection`) e poi è della chat:
 * - l'ultima conversazione con messaggi si tiene per id (`{ kind: 'thread' }`, col dettaglio in cache dalla lista)
 *   quando la chat sa qual è: finita la lettura della lista partita all'apertura, o appena ci si fa una domanda. Prima,
 *   a cache calda, la lista è la copia della pagina del gioco, che può non avere l'ultima (una domanda fatta altrove):
 *   si mostra, ma non si tiene. La conversazione su cui si chiede invece resta, anche se intanto la lista ne dice
 *   un'altra. Tenuta, la chat legge e scrive un solo posto, il dettaglio del thread: la rilettura dopo una risposta, la
 *   rinomina e lo stile lo aggiornano, e quello che si vede cambia con loro. Lasciata sulla lista, la chat aspetterebbe
 *   che la lista si rilegga, e intanto la risposta appena tolta dal turno sparirebbe;
 * - il thread creato dal primo invio (D4) la porta allo stesso modo sul suo id;
 * - «Nuova conversazione» e la cancellazione la portano a una conversazione nuova, senza richieste. La cancellazione lo
 *   fa nello stesso aggiornamento in cui la finestra si chiude: il dettaglio, tolto dalla cache, non si rilegge (404);
 * - un `?thread=` di un altro gioco, che non c'è più o che non è dell'utente torna all'ultima.
 * Quando la chat non mostra più ciò che l'indirizzo chiedeva, l'indirizzo si consuma (`onAddressConsumed`), una volta.
 *
 * Domanda, risposta e riferimenti li salva il server (D1); la chat rilegge il thread a stream chiuso (`reloadThread`).
 * «Ferma» toglie il turno e rimette la domanda nel campo (D6); nel campo torna anche una domanda troppo corta, che il
 * server rifiuta così com'è. Lo stile di una conversazione nuova va nella creazione
 * del thread; in una esistente si cambia col PATCH, e se fallisce torna quello di prima. Valutazione e follow-up vivono
 * nella sessione: riaprendo non ci sono (decisione dell'utente del 2026-12-14).
 *
 * L'unico testid, `game-chat`, lo leggono i test delle rotte.
 */

import { useCallback, useEffect, useEffectEvent, useMemo, useRef, useState, type JSX } from 'react';

import { useQueryClient } from '@tanstack/react-query';

import { ConversationDeleteDialog } from '@/components/features/conversations/ConversationDeleteDialog';
import { ConversationRenameDialog } from '@/components/features/conversations/ConversationRenameDialog';
import type { GamePageModel } from '@/components/features/game-page/game-page-model';
import { Skeleton } from '@/components/ui/feedback/skeleton';
import { GameTintScope } from '@/components/ui/game-tint';
import { Button } from '@/components/ui/primitives/button';
import { chatThreadKeys, conversationsKeys } from '@/hooks/queries/chatThreadKeys';
import { useDocumentsByGame } from '@/hooks/queries/useDocumentsByGame';
import { useGameChatThread } from '@/hooks/queries/useGameChatThread';
import { gameChatThreadsKey } from '@/hooks/queries/useGameQuestions';
import { useSwitchChatThreadStyle } from '@/hooks/queries/useSwitchChatThreadStyle';
import { useGameChatStream, type UseGameChatStreamResult } from '@/hooks/useGameChatStream';
import { api } from '@/lib/api';
import type { ChatThreadDto, ManualReference } from '@/lib/api/schemas/chat.schemas';
import { intentOf, type AnswerIntent } from '@/lib/chat/answer-intent';
import type { ThreadSelection } from '@/lib/chat/game-chat-href';
import { localTimeOf } from '@/lib/tier-limit';
import { cn } from '@/lib/utils';

import { ChatComposer, type ComposerState } from './ChatComposer';
import { ChatTopBar } from './ChatTopBar';
import { ChatTranscript } from './ChatTranscript';
import { isAnswering } from './game-chat-turn';
import { GAME_CHAT_PAGE } from './GameChatSkeleton';
import { ManualPagePanel } from './ManualPagePanel';
import { noResultsQuestions, startingQuestions } from './starting-questions';
import { referenceNames, threadHeaderTitle, visibleMessages } from './thread-view';
import { ThreadMenu, type ThreadMenuActions } from './ThreadMenu';

import type { ManualPageTarget } from './ManualPageViewer';

export interface GameChatProps {
  readonly game: GamePageModel;
  /** La conversazione che chiede l'indirizzo (`threadSelectionFromParams`): conta all'apertura. */
  readonly initialSelection: ThreadSelection;
  /** L'indirizzo non dice più la conversazione aperta: chi ospita la chat lo ripulisce. */
  readonly onAddressConsumed: () => void;
  /** Un rifiuto dice che l'accesso alle regole è cambiato: chi ospita la chat le rilegge. */
  readonly onAccessChanged: () => void;
}

/** La pagina del manuale aperta, col riferimento che l'ha aperta: a lui torna il fuoco quando si chiude. */
interface OpenManualPage {
  readonly target: ManualPageTarget;
  readonly opener: HTMLButtonElement;
}

type ConversationDialog = 'rename' | 'delete' | null;

/** La colonna della conversazione e del campo: al più 740 px, al centro (mockup, `.dchat`). */
const COLUMN = 'mx-auto w-full max-w-[740px]';

const LOAD_ERROR = 'Non riesco a caricare la conversazione.';

/** Un thread per id, come lo legge `useGameChatThread`: il client dà `null` solo sul 401, che non è un thread vuoto. */
async function readThread(threadId: string): Promise<ChatThreadDto> {
  const thread = await api.chat.getThreadById(threadId);
  if (!thread) throw new Error('Chat thread unavailable (401)');
  return thread;
}

function composerStateOf(
  unavailable: boolean,
  stream: Pick<UseGameChatStreamResult, 'turn' | 'busy' | 'quotaUntil'>
): ComposerState {
  if (unavailable) return 'unavailable';
  if (stream.quotaUntil !== null) return 'quota';
  if (isAnswering(stream.turn)) return 'answering';
  // Dopo il Complete lo stream porta ancora il seguito, e poi il thread si rilegge.
  if (stream.busy) return 'finishing';
  return 'ready';
}

function ThreadLoading(): JSX.Element {
  return (
    <div aria-busy="true" className="flex flex-col gap-3">
      <p role="status" className="sr-only">
        Caricamento della conversazione…
      </p>
      <Skeleton className="h-12 w-2/3 self-end" />
      <Skeleton className="h-20 w-5/6" />
    </div>
  );
}

function ThreadLoadError({ onRetry }: { readonly onRetry: () => void }): JSX.Element {
  return (
    <div className="flex items-start gap-2 rounded-lg border border-border-strong bg-muted p-3 text-base text-foreground">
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

export function GameChat({
  game,
  initialSelection,
  onAddressConsumed,
  onAccessChanged,
}: GameChatProps): JSX.Element {
  const queryClient = useQueryClient();
  // Il titolo è quello che il modello della pagina ha già deciso (`GamePageModel.title`), non un nome grezzo del DTO.
  const { title: gameTitle } = game;
  const [selection, setSelection] = useState<ThreadSelection>(initialSelection);
  const [draft, setDraft] = useState('');
  /** Lo stile di una conversazione nuova: va nella creazione del thread. */
  const [newIntent, setNewIntent] = useState<AnswerIntent>('auto');
  const [openPage, setOpenPage] = useState<OpenManualPage | null>(null);
  const [dialog, setDialog] = useState<ConversationDialog>(null);
  /** L'indirizzo chiede ancora la conversazione aperta (`?thread=` o `?new=1`). */
  const addressPendingRef = useRef(initialSelection.kind !== 'latest');
  /** Dove torna il fuoco quando si chiude ciò che lo teneva: la pagina del manuale, una finestra. */
  const returnFocusRef = useRef<HTMLElement | null>(null);
  /** Il posto del menu «⋯» nella testata: le finestre si aprono dalle sue voci. */
  const menuSlotRef = useRef<HTMLSpanElement>(null);
  const scrollRef = useRef<HTMLDivElement>(null);
  /** I tocchi sui riferimenti: ognuno è un'apertura nuova, anche dello stesso riferimento (`ManualPageTarget.tap`). */
  const referenceTapsRef = useRef(0);

  const chatThread = useGameChatThread(game.id, selection);
  const { thread } = chatThread;
  const documents = useDocumentsByGame({ gameId: game.id });
  const names = useMemo(() => referenceNames(documents.data), [documents.data]);
  const switchStyle = useSwitchChatThreadStyle();

  const consumeAddress = (): void => {
    if (!addressPendingRef.current) return;
    addressPendingRef.current = false;
    onAddressConsumed();
  };

  const reloadThread = useCallback(
    async (threadId: string): Promise<ChatThreadDto> => {
      try {
        return await queryClient.fetchQuery({
          queryKey: chatThreadKeys.detail(threadId),
          queryFn: () => readThread(threadId),
          // Il thread appena salvato dal server, non quello in cache; una rilettura fallita lascia il turno (K1).
          staleTime: 0,
          retry: false,
        });
      } finally {
        // L'elenco del gioco e «Le tue conversazioni» si rileggono quando qualcuno li mostra.
        void queryClient.invalidateQueries({ queryKey: gameChatThreadsKey(game.id) });
        void queryClient.invalidateQueries({ queryKey: conversationsKeys.all });
      }
    },
    [queryClient, game.id]
  );

  const stream = useGameChatStream({
    gameId: game.id,
    thread,
    intent: newIntent,
    onThreadCreated: created => {
      queryClient.setQueryData(chatThreadKeys.detail(created.id), created);
      setSelection({ kind: 'thread', id: created.id });
      consumeAddress();
    },
    reloadThread,
    onAccessChanged,
    // Una domanda troppo corta torna nel campo, come quella fermata con «Ferma».
    onQuestionReturned: setDraft,
  });

  // L'ultima conversazione si tiene per id (vedi sopra) quando la lista l'ha riletta il server da quando la chat è aperta,
  // non prima, o appena ci si fa una domanda.
  const latestToHold =
    selection.kind === 'latest' && (chatThread.isSettled || stream.busy) ? thread : null;
  useEffect(() => {
    if (latestToHold === null) return;
    queryClient.setQueryData(chatThreadKeys.detail(latestToHold.id), latestToHold);
    setSelection({ kind: 'thread', id: latestToHold.id });
  }, [latestToHold, queryClient]);

  // Il thread aperto non si apre più (chiesto dall'indirizzo, o cancellato altrove): si torna all'ultima, e l'indirizzo
  // non dice più cosa si vede. Lo stream lascia quel thread, anche quello creato dal primo invio: la domanda dopo non
  // deve finire in un thread che non c'è.
  const leaveMissingThread = useEffectEvent(() => {
    stream.reset();
    setSelection({ kind: 'latest' });
    consumeAddress();
  });
  const { missing } = chatThread;
  useEffect(() => {
    if (missing) leaveMissingThread();
  }, [missing]);

  /** Una conversazione nuova: niente richieste, lo stile di sempre, il turno e la pagina del manuale chiusi. */
  const openNewConversation = (): void => {
    stream.reset();
    setSelection({ kind: 'new' });
    setNewIntent('auto');
    setOpenPage(null);
    consumeAddress();
  };

  const pendingStyle =
    switchStyle.isPending && thread !== null && switchStyle.variables.threadId === thread.id
      ? switchStyle.variables.intent
      : null;
  const intent = thread === null ? newIntent : (pendingStyle ?? intentOf(thread.agentType));
  const changeIntent = (next: AnswerIntent): void => {
    if (thread === null) setNewIntent(next);
    else switchStyle.mutate({ threadId: thread.id, gameId: game.id, intent: next });
  };

  const openReference: ManualReference | null = openPage
    ? { pdfId: openPage.target.pdfId, page: openPage.target.page }
    : null;
  const handleOpenReference = useCallback((target: ManualPageTarget, opener: HTMLButtonElement) => {
    referenceTapsRef.current += 1;
    setOpenPage({ target: { ...target, tap: referenceTapsRef.current }, opener });
  }, []);
  const opener = openPage?.opener ?? null;
  const closePage = useCallback(() => {
    returnFocusRef.current = opener;
    setOpenPage(null);
  }, [opener]);

  /**
   * Chiusa una finestra, il fuoco torna al menu «⋯»: la voce che l'ha aperta non c'è più, e la finestra, senza un
   * `Dialog.Trigger`, non lo riporta da sé. Vale anche dopo una cancellazione: il menu resta, la conversazione no.
   */
  const changeDialog = (next: ConversationDialog): void => {
    if (next === null)
      returnFocusRef.current = menuSlotRef.current?.querySelector('button') ?? null;
    setDialog(next);
  };

  // Chiusa la pagina del manuale o una finestra, il fuoco torna dov'era, se quell'elemento c'è ancora.
  useEffect(() => {
    if (openPage !== null || dialog !== null) return;
    const target = returnFocusRef.current;
    returnFocusRef.current = null;
    if (target?.isConnected) target.focus();
  }, [openPage, dialog]);

  const loading = chatThread.isLoading || missing;
  const unavailable = loading || chatThread.isError;
  const messages = visibleMessages(thread);
  const firstQuestion = messages.find(message => message.role === 'user')?.content ?? null;
  const pendingQuestion = stream.turn?.kind === 'question' ? stream.turn.question : null;
  const title = threadHeaderTitle(thread, pendingQuestion);

  // La conversazione si apre in fondo, e ci torna a ogni messaggio e a ogni passo del turno; mentre la risposta scrive
  // non la si insegue, così si legge dall'inizio.
  const turnStep = stream.turn
    ? `${stream.turn.kind}:${stream.turn.question}:${stream.turn.phase}`
    : null;
  useEffect(() => {
    const scroller = scrollRef.current;
    if (scroller) scroller.scrollTop = scroller.scrollHeight;
  }, [thread?.id, messages.length, turnStep, stream.followUps.length]);

  const starting = useMemo(() => startingQuestions(gameTitle), [gameTitle]);
  const afterNoResults = useMemo(() => noResultsQuestions(gameTitle), [gameTitle]);

  const menuActions: ThreadMenuActions = {
    onNew: openNewConversation,
    onRename: () => changeDialog('rename'),
    onDelete: () => changeDialog('delete'),
    canEditThread: thread !== null,
    disabled: stream.busy,
  };

  let body: JSX.Element;
  if (loading) {
    body = <ThreadLoading />;
  } else if (chatThread.isError) {
    body = <ThreadLoadError onRetry={chatThread.retry} />;
  } else {
    body = (
      <ChatTranscript
        game={game}
        thread={thread}
        stream={stream}
        startingQuestions={starting}
        noResultsQuestions={afterNoResults}
        referenceNames={names}
        openReference={openReference}
        onOpenReference={handleOpenReference}
        onAsk={stream.send}
      />
    );
  }

  return (
    <GameTintScope tint={game.tint} data-testid="game-chat" className={GAME_CHAT_PAGE}>
      <ChatTopBar
        game={game}
        subtitle={unavailable ? '' : title}
        menu={
          <span ref={menuSlotRef} className="contents">
            <ThreadMenu actions={menuActions} />
          </span>
        }
      />

      <div
        className={cn(
          'flex min-h-0 flex-1 flex-col',
          openPage !== null && 'lg:grid lg:grid-cols-[minmax(0,1fr)_500px]'
        )}
      >
        <div className="flex min-h-0 flex-1 flex-col">
          <div ref={scrollRef} className="min-h-0 flex-1 overflow-y-auto">
            <div className={cn(COLUMN, 'p-3 lg:px-6 lg:py-5')}>{body}</div>
          </div>
          {/* La striscia del campo è larga quanto la pagina; il campo sta nella colonna. Il suo bordo superiore si
              sovrappone a quello della striscia: una riga sola. */}
          <div className="border-t border-border bg-card">
            <div className={cn(COLUMN, '-mt-px')}>
              <ChatComposer
                value={draft}
                onChange={setDraft}
                onSend={question => {
                  stream.send(question);
                  setDraft('');
                }}
                onStop={() => {
                  const stopped = stream.stop();
                  if (stopped !== null) setDraft(stopped);
                }}
                state={composerStateOf(unavailable, stream)}
                quotaResetsAt={stream.quotaUntil ? localTimeOf(stream.quotaUntil) : null}
                intent={intent}
                onIntentChange={changeIntent}
                intentPending={switchStyle.isPending}
              />
            </div>
          </div>
        </div>

        <ManualPagePanel
          target={openPage?.target ?? null}
          gameTitle={gameTitle}
          onClose={closePage}
        />
      </div>

      {thread !== null ? (
        <>
          <ConversationRenameDialog
            open={dialog === 'rename'}
            onOpenChange={open => changeDialog(open ? 'rename' : null)}
            threadId={thread.id}
            currentTitle={title}
            firstQuestion={firstQuestion}
            tint={game.tint}
          />
          <ConversationDeleteDialog
            open={dialog === 'delete'}
            onOpenChange={open => changeDialog(open ? 'delete' : null)}
            threadId={thread.id}
            title={title}
            gameName={gameTitle}
            onDeleted={openNewConversation}
          />
        </>
      ) : null}
    </GameTintScope>
  );
}
