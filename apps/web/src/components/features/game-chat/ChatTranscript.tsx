'use client';

/**
 * #5367 (tappa 3 di #5297, compito C16; D3, D10, D14, D15): la conversazione della chat del gioco. Mockup approvato:
 * `admin-mockups/design_files/page-game-chat.html` (state-01, state-02, state-04, state-07, state-08, state-09).
 *
 * Le bolle salvate vengono dal thread (`visibleMessages`), coi riferimenti solo sulle risposte. Il turno in corso (C12)
 * si accoda; una continuazione prende il posto della risposta che prolunga. Il turno che il thread riletto contiene già
 * (il suo `answerMessageId`, K1) non si vede due volte: lo mostra il thread.
 *
 * Cosa si vede del turno, per fase:
 * - in corso: la bolla dice «Cerco nel manuale…», poi scrive; riferimenti e valutazione vengono col Complete (D3);
 * - interrotto: il testo arrivato e «Risposta incompleta», con «Riprova»;
 * - fallito senza testo: la frase e «Riprova». Una domanda troppo corta (`INVALID_QUERY`) no: rifatta uguale verrebbe
 *   rifiutata di nuovo, e torna nel campo (`onQuestionReturned` dello stream);
 * - NO_RESULTS: la frase col nome del gioco, tratteggiata, poi «Prova a chiedere» con le prime domande d'avvio;
 * - quota: la domanda resta, e sotto l'avviso, senza rimandi ai piani (#5286).
 * Un «Continua» che non finisce lascia la risposta salvata com'è, coi suoi riferimenti e la sua valutazione: il testo
 * arrivato non resta, perché il server non l'ha salvato (come dopo «Ferma»). Sotto, l'avviso:
 * - non partito, o rifiutato dal gateway prima del primo token: la frase, e «Continua» resta;
 * - ogni altra fine (interrotto, senza passi nel manuale, fermato dalla quota, il gettone rifiutato con «La risposta
 *   resta tagliata», un altro errore del server): il gettone è speso e «Continua» non torna, quindi l'avviso dice cosa
 *   è successo e «Riprova» rifà la domanda che precede la risposta nel thread.
 * Il turno sta in una regione viva, occupata mentre la risposta scrive: la risposta si legge intera quando è finita.
 *
 * Con zero messaggi e nessun turno, la chat vuota: il benvenuto e le domande d'avvio (C10). Dopo l'ultima risposta, a
 * stream chiuso, «Puoi anche chiedere» coi follow-up. Valutazione e follow-up vivono nella sessione: riaprendo, i
 * pollici ci sono e nessuno è premuto, e i follow-up non ci sono (decisione dell'utente del 2026-12-14).
 *
 * Le valutazioni le tiene la trascrizione, per id del messaggio (`useAnswerRatings`), non la bolla: la bolla del turno
 * si rimonta quando il thread riletto la sostituisce e quando «Continua» parte, la trascrizione no. Chi la monta non la
 * rimonta a ogni rilettura del thread.
 *
 * Nessuna frase del server e nessun testo del manuale: le frasi d'errore le dà il turno (`qaStreamErrors`), dei
 * riferimenti si sanno solo PDF e pagina.
 */

import { Fragment, useId, type JSX, type ReactNode } from 'react';

import {
  CONTINUATION_INVALID,
  INVALID_QUERY,
  NO_RESULTS_HINT,
  noResultsLead,
  QA_GENERIC_FAILURE_MESSAGE,
} from '@/components/chat-unified/qaStreamErrors';
import { TierLimitNotice } from '@/components/chat-unified/TierLimitNotice';
import type { GamePageModel } from '@/components/features/game-page/game-page-model';
import { SafeImg } from '@/components/ui/data-display/safe-img';
import { Button } from '@/components/ui/primitives/button';
import type { UseGameChatStreamResult } from '@/hooks/useGameChatStream';
import type {
  ChatThreadDto,
  ChatThreadMessageDto,
  ManualReference,
} from '@/lib/api/schemas/chat.schemas';
import type { TierLimit } from '@/lib/tier-limit';
import { cn } from '@/lib/utils';

import { ANSWER_BOX, AnswerBubble, type AnswerBubbleProps } from './AnswerBubble';
import { useAnswerRatings } from './AnswerRating';
import { CONTINUATION_INVALID_MESSAGE, isAnswering, type ChatTurn } from './game-chat-turn';
import { questionBefore, visibleMessages } from './thread-view';

import type { ManualPageTarget } from './ManualPageViewer';

export interface ChatTranscriptProps {
  readonly game: Pick<GamePageModel, 'kind' | 'id' | 'title' | 'coverUrl'>;
  /** Il thread aperto; `null` per una conversazione nuova. */
  readonly thread: ChatThreadDto | null;
  readonly stream: Pick<
    UseGameChatStreamResult,
    'turn' | 'followUps' | 'continuable' | 'busy' | 'retry' | 'continueAnswer' | 'quotaUntil'
  >;
  /** Le domande della chat vuota (`startingQuestions`, C10). */
  readonly startingQuestions: readonly string[];
  /** Le domande di «Prova a chiedere» dopo NO_RESULTS (`noResultsQuestions`, C10). */
  readonly noResultsQuestions: readonly string[];
  readonly referenceNames: ReadonlyMap<string, string>;
  readonly openReference: ManualReference | null;
  readonly onOpenReference: (target: ManualPageTarget, opener: HTMLButtonElement) => void;
  /** Una domanda suggerita, toccata: si invia così com'è. */
  readonly onAsk: (question: string) => void;
}

const CATALOG_INTRO = 'Rispondo leggendo il manuale, e ti dico in che pagina guardare.';
const PRIVATE_INTRO = 'Rispondo leggendo il PDF che hai caricato, e ti dico dove guardare.';

/**
 * La quota senza i numeri: l'avviso dice comunque cosa è successo e quando riparte. `upgradeUrl` resta perché il tipo
 * `TierLimit` lo chiede (lo manda il backend, e `readTierLimit` lo riempie sempre), ma nessun avviso lo mostra (#5286).
 */
const QUOTA_WITHOUT_COUNTS: TierLimit = { upgradeUrl: '/pricing' };

/** Il titolo di una risposta tagliata che «Continua» non prolunga più (mockup, state-08). */
const CUT_STAYS = 'La risposta resta tagliata';

const WARN_NOTICE = 'border-[hsl(var(--c-warning)/0.5)] bg-[hsl(var(--c-warning)/0.12)]';

const CHIP =
  'inline-flex min-h-11 items-center rounded-full border border-border-strong bg-card px-3 text-left text-sm font-bold text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2 disabled:cursor-not-allowed disabled:opacity-50';

/** Il turno che il thread riletto contiene già: la sua risposta salvata è fra i messaggi (K1). */
function isInThread(turn: ChatTurn, messages: readonly ChatThreadMessageDto[]): boolean {
  return (
    turn.kind === 'question' &&
    turn.answerMessageId !== null &&
    messages.some(message => message.backendMessageId === turn.answerMessageId)
  );
}

/** La frase dell'errore che ha chiuso il turno: sempre una di `qaStreamErrors`, che il turno ha già scelto (C9). */
function phraseOf(turn: ChatTurn): string {
  return turn.errorMessage ?? QA_GENERIC_FAILURE_MESSAGE;
}

/** Lo stream del turno è ancora aperto: la risposta scrive, o dopo il Complete porta ancora il seguito. */
function isStreamOpen(turn: ChatTurn | null): boolean {
  return turn !== null && (isAnswering(turn) || turn.phase === 'finishing');
}

function Question({ text }: { readonly text: string }): JSX.Element {
  return (
    <article
      aria-label="Domanda"
      data-role="user"
      className="max-w-[86%] self-end whitespace-pre-wrap break-words rounded-[16px_16px_4px_16px] bg-muted px-3 py-2 text-base leading-snug text-foreground"
    >
      {text}
    </article>
  );
}

interface TurnNoticeProps {
  readonly icon: string;
  readonly title: string | null;
  readonly message: string;
  readonly tone: 'plain' | 'warn';
  readonly action?: ReactNode;
}

/** Un avviso sul turno: non un errore rosso, una frase nostra e, se c'è, cosa si può fare. */
function TurnNotice({ icon, title, message, tone, action }: TurnNoticeProps): JSX.Element {
  return (
    <div
      className={cn(
        'flex items-start gap-2 rounded-lg border p-3 text-base leading-normal text-foreground',
        tone === 'warn' ? WARN_NOTICE : 'border-border-strong bg-muted'
      )}
    >
      <span aria-hidden="true">{icon}</span>
      <div className="min-w-0">
        {title !== null ? <p className="font-bold">{title}</p> : null}
        <p>{message}</p>
        {action}
      </div>
    </div>
  );
}

/** La risposta che non c'è: nessun passo del manuale risponde. */
function MissedAnswer({ gameTitle }: { readonly gameTitle: string }): JSX.Element {
  return (
    <article aria-label="Risposta" data-role="agent" data-grounded="false" className="group">
      <div className={cn(ANSWER_BOX, 'flex items-start gap-2')}>
        <span aria-hidden="true">🔍</span>
        <p>
          <b>{noResultsLead(gameTitle)}</b> {NO_RESULTS_HINT}
        </p>
      </div>
    </article>
  );
}

interface QuestionChipsProps {
  readonly label: string;
  readonly questions: readonly string[];
  readonly disabled: boolean;
  readonly onAsk: (question: string) => void;
}

/** Domande da toccare, sotto una risposta: i follow-up, o «Prova a chiedere» dopo NO_RESULTS. */
function QuestionChips({ label, questions, disabled, onAsk }: QuestionChipsProps): JSX.Element {
  const labelId = useId();
  return (
    <div className="flex flex-col gap-1.5">
      <p id={labelId} className="text-sm font-extrabold text-muted-foreground">
        {label}
      </p>
      <div role="group" aria-labelledby={labelId} className="flex flex-wrap gap-1.5">
        {questions.map(question => (
          <button
            key={question}
            type="button"
            disabled={disabled}
            onClick={() => onAsk(question)}
            className={CHIP}
          >
            {question}
          </button>
        ))}
      </div>
    </div>
  );
}

interface WelcomeProps {
  readonly game: ChatTranscriptProps['game'];
  readonly questions: readonly string[];
  readonly disabled: boolean;
  readonly onAsk: (question: string) => void;
}

/** La chat vuota (state-02, state-09): la copertina o il dado, la domanda, e le domande d'avvio. */
function Welcome({ game, questions, disabled, onAsk }: WelcomeProps): JSX.Element {
  const labelId = useId();
  // Il titolo del modello della pagina, lo stesso della testata: la pagina l'ha già scelto.
  const { title, kind, coverUrl } = game;
  const placeholder = <span aria-hidden="true">🎲</span>;
  return (
    <div className="flex flex-col gap-3">
      <div className="px-2 pb-1 pt-2 text-center lg:pt-8">
        <div className="mx-auto mb-3 flex h-15 w-15 items-center justify-center overflow-hidden rounded-xl border border-border-strong bg-muted text-[28px]">
          <SafeImg
            src={coverUrl}
            alt=""
            className="h-full w-full object-cover"
            fallback={placeholder}
          />
        </div>
        <h2 className="text-lg font-extrabold leading-tight text-foreground">
          Cosa vuoi sapere su {title}?
        </h2>
        <p className="mt-1 text-base text-muted-foreground">
          {kind === 'private' ? PRIVATE_INTRO : CATALOG_INTRO}
        </p>
      </div>
      <p id={labelId} className="text-sm font-extrabold text-muted-foreground">
        Prova a chiedere
      </p>
      <div
        role="group"
        aria-labelledby={labelId}
        className="flex flex-col gap-1.5 lg:grid lg:grid-cols-2 lg:gap-2"
      >
        {questions.map(question => (
          <button
            key={question}
            type="button"
            disabled={disabled}
            onClick={() => onAsk(question)}
            className="flex min-h-11 w-full items-center gap-2 rounded-lg border border-border bg-card px-3 py-2 text-left text-base font-bold leading-snug text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <span className="flex-1">{question}</span>
            <span aria-hidden="true" className="font-extrabold text-muted-foreground">
              ›
            </span>
          </button>
        ))}
      </div>
    </div>
  );
}

export function ChatTranscript({
  game,
  thread,
  stream,
  startingQuestions,
  noResultsQuestions,
  referenceNames,
  openReference,
  onOpenReference,
  onAsk,
}: ChatTranscriptProps): JSX.Element {
  const { turn, followUps, continuable, busy, retry, continueAnswer, quotaUntil } = stream;
  const { id: gameId, title: gameTitle } = game;
  const ratings = useAnswerRatings(gameId);
  const messages = visibleMessages(thread);
  /** Le domande da toccare e «Riprova» mandano una domanda: spenti mentre la chat è occupata e con la quota. */
  const askingOff = busy || quotaUntil !== null;
  const shownTurn = turn !== null && isInThread(turn, messages) ? null : turn;

  if (messages.length === 0 && shownTurn === null) {
    return <Welcome game={game} questions={startingQuestions} disabled={askingOff} onAsk={onAsk} />;
  }

  const threadId = thread?.id ?? null;

  /** La valutazione di una risposta salvata nel thread; senza thread o senza id, nessuna. */
  const ratingOf = (messageId: string | null | undefined): AnswerBubbleProps['rating'] => {
    if (threadId === null || !messageId) return null;
    const answer = { threadId, messageId };
    return {
      rated: ratings.ratedOf(messageId),
      onRate: outcome => ratings.rate(answer, outcome),
    };
  };

  const continuationOf = (messageId: string | null | undefined) =>
    continuable !== null && messageId === continuable.messageId
      ? { onContinue: continueAnswer, disabled: busy }
      : null;

  const retryButton = (
    <Button
      type="button"
      variant="outline"
      className="mt-2 border-border-strong font-extrabold"
      disabled={askingOff}
      onClick={retry}
    >
      <span aria-hidden="true">↻</span> Riprova
    </Button>
  );

  const savedAnswer = (message: ChatThreadMessageDto, notice: ReactNode): JSX.Element => (
    <AnswerBubble
      content={message.content}
      references={message.references}
      rating={ratingOf(message.backendMessageId)}
      referenceNames={referenceNames}
      openReference={openReference}
      onOpenReference={onOpenReference}
      writing={false}
      finished
      continuation={continuationOf(message.backendMessageId)}
      notice={notice}
    />
  );

  /** La risposta finita prima del Complete dopo del testo (mockup, state-08 «risposta interrotta»). */
  const interruptedNotice = (current: ChatTurn, action: ReactNode): JSX.Element => (
    <TurnNotice
      icon="⚠️"
      title="Risposta incompleta"
      message={phraseOf(current)}
      tone="warn"
      action={action}
    />
  );

  /** La bolla del turno: finita se il server l'ha salvata o se lo stream si è chiuso (C-7). */
  const turnAnswer = (current: ChatTurn): JSX.Element => (
    <AnswerBubble
      content={current.answer}
      references={current.references}
      rating={ratingOf(current.answerMessageId)}
      referenceNames={referenceNames}
      openReference={openReference}
      onOpenReference={onOpenReference}
      writing={isAnswering(current)}
      finished={current.phase === 'done' || current.answerMessageId !== null}
      continuation={continuationOf(current.answerMessageId)}
      notice={current.phase === 'interrupted' ? interruptedNotice(current, retryButton) : null}
    />
  );

  /** L'avviso sotto la risposta salvata, per un «Continua» chiuso prima del Complete. */
  const continuationNotice = (current: ChatTurn): JSX.Element => {
    // Il gettone è speso: si rifà la domanda di quella risposta, se il thread ne ha una prima di lei.
    const retryQuestion =
      questionBefore(thread, current.baseMessageId) !== null ? retryButton : null;
    switch (current.phase) {
      case 'interrupted':
        return interruptedNotice(current, retryQuestion);
      case 'no-results':
        return (
          <TurnNotice
            icon="✂️"
            title={CUT_STAYS}
            message={CONTINUATION_INVALID_MESSAGE}
            tone="plain"
            action={retryQuestion}
          />
        );
      case 'quota':
        return (
          <div>
            <TierLimitNotice limit={current.tierLimit ?? QUOTA_WITHOUT_COUNTS} />
            {retryQuestion}
          </div>
        );
      default: {
        // `failed`: il gettone rifiutato ha il suo titolo. Se lo stream ha tenuto il gettone (la richiesta non è
        // partita, o il gateway l'ha rifiutata prima del primo token), «Continua» resta e basta la frase. Ogni altro
        // errore del server l'ha speso: come sopra, «Riprova».
        const refused = current.errorCode === CONTINUATION_INVALID;
        const stillContinuable = continuable?.messageId === current.baseMessageId;
        return (
          <TurnNotice
            icon={refused ? '✂️' : '⚠️'}
            title={refused ? CUT_STAYS : null}
            message={phraseOf(current)}
            tone="plain"
            action={stillContinuable ? null : retryQuestion}
          />
        );
      }
    }
  };

  /**
   * «Continua» in corso o finito: la bolla del turno. Chiuso prima del Complete: la risposta salvata com'è, coi suoi
   * riferimenti e la sua valutazione, con l'avviso; il testo arrivato non resta, perché il server non l'ha salvato.
   */
  const continuationPart = (current: ChatTurn, base: ChatThreadMessageDto | null): ReactNode => {
    if (isStreamOpen(current) || current.phase === 'done') return turnAnswer(current);
    const notice = continuationNotice(current);
    return base !== null ? savedAnswer(base, notice) : notice;
  };

  const questionPart = (current: ChatTurn): ReactNode => {
    switch (current.phase) {
      case 'no-results':
        return <MissedAnswer gameTitle={gameTitle} />;
      case 'quota':
        return <TierLimitNotice limit={current.tierLimit ?? QUOTA_WITHOUT_COUNTS} />;
      case 'failed':
        return (
          <TurnNotice
            icon="⚠️"
            title={null}
            message={phraseOf(current)}
            tone="warn"
            // Rifatta uguale, una domanda troppo corta verrebbe rifiutata di nuovo: è già tornata nel campo.
            action={current.errorCode === INVALID_QUERY ? null : retryButton}
          />
        );
      default:
        return turnAnswer(current);
    }
  };

  /** Il turno in una regione viva, occupata finché la risposta scrive. */
  const turnRegion = (current: ChatTurn, content: ReactNode): JSX.Element => (
    <div
      key="turn"
      aria-live="polite"
      aria-busy={isAnswering(current)}
      className="flex flex-col gap-3"
    >
      {content}
    </div>
  );

  const items: ReactNode[] = [];
  let turnShown = false;
  messages.forEach((message, index) => {
    const key = message.backendMessageId ?? `message-${index}`;
    if (message.role === 'user') {
      items.push(<Question key={key} text={message.content} />);
    } else if (message.role === 'assistant') {
      if (
        shownTurn?.kind === 'continuation' &&
        shownTurn.baseMessageId === message.backendMessageId
      ) {
        items.push(turnRegion(shownTurn, continuationPart(shownTurn, message)));
        turnShown = true;
      } else {
        items.push(<Fragment key={key}>{savedAnswer(message, null)}</Fragment>);
      }
    }
  });

  if (shownTurn !== null && !turnShown) {
    if (shownTurn.kind === 'question') {
      items.push(<Question key="turn-question" text={shownTurn.question} />);
      items.push(turnRegion(shownTurn, questionPart(shownTurn)));
      if (shownTurn.phase === 'no-results') {
        items.push(
          <QuestionChips
            key="no-results-questions"
            label="Prova a chiedere"
            questions={noResultsQuestions}
            disabled={askingOff}
            onAsk={onAsk}
          />
        );
      }
    } else {
      // La risposta che la continuazione prolunga non è nel thread (rilettura fallita): il turno resta in coda.
      items.push(turnRegion(shownTurn, continuationPart(shownTurn, null)));
    }
  }

  if (followUps.length > 0 && !isStreamOpen(turn)) {
    items.push(
      <QuestionChips
        key="follow-ups"
        label="Puoi anche chiedere"
        questions={followUps}
        disabled={askingOff}
        onAsk={onAsk}
      />
    );
  }

  return <div className="flex flex-col gap-3">{items}</div>;
}
