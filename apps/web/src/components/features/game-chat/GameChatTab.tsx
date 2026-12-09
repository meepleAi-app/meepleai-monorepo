/**
 * GameChatTab — orchestrator del chat-in-game.
 *
 * Compone gli 11 sotto-componenti del barrel game-chat. Wraps useGameChat.
 * Renderizza FSM in base ai campi della response:
 *   - isLowQuality === true → LowConfidenceDisclaimer (banner giallo)
 *   - outOfContext === true → OutOfContextActions («Cambia gioco», «Resta qui»)
 *   - sempre: ConfidenceBadge (3-tier color) e CitationChip[] per ogni citation
 *
 * Hybrid C citation behavior (Q4): tap chip → CitationModal preview.
 * Footer "Apri nella KB" attualmente NASCOSTO (onOpenInKb=undefined).
 * Quando G4 atterra: passa onOpenInKb={() => router.push(`/kb/${gameId}#page-${pageNumber}`)}.
 *
 * Spec: docs/superpowers/specs/2026-05-09-game-chat-tab-v1-g5-design.md §3.1 §4
 */
'use client';

import { useEffect, useRef, useState, type ReactElement, type ReactNode } from 'react';

import { AssistantMarkdown } from '@/components/chat/shared/AssistantMarkdown';
import { TierLimitNotice } from '@/components/chat-unified/TierLimitNotice';
import { ChatBubble } from '@/components/features/game-chat/ChatBubble';
import { ChatBubbleSkeleton } from '@/components/features/game-chat/ChatBubbleSkeleton';
import { ChatHistoryBanner } from '@/components/features/game-chat/ChatHistoryBanner';
import { ChatInputBar } from '@/components/features/game-chat/ChatInputBar';
import { CitationChip } from '@/components/features/game-chat/CitationChip';
import { CitationModal } from '@/components/features/game-chat/CitationModal';
import { ConfidenceBadge } from '@/components/features/game-chat/ConfidenceBadge';
import { GameChatHeader } from '@/components/features/game-chat/GameChatHeader';
import { GameChatSidebar } from '@/components/features/game-chat/GameChatSidebar';
import {
  LowConfidenceDisclaimer,
  type DisclaimerAlternative,
} from '@/components/features/game-chat/LowConfidenceDisclaimer';
import {
  OutOfContextActions,
  type OutOfContextAction,
} from '@/components/features/game-chat/OutOfContextActions';
import {
  SuggestedPrompts,
  type SuggestedPrompt,
} from '@/components/features/game-chat/SuggestedPrompts';
import { TypingIndicator } from '@/components/features/game-chat/TypingIndicator';
import { useGameChat, type ChatMessage } from '@/hooks/queries/useGameChat';
import type { Citation } from '@/types';

export interface GameChatTabProps {
  readonly gameId: string;
  readonly gameTitle?: string;
  readonly gameIcon?: string;
}

/** Un avviso nella lista dei messaggi: la risposta non c'è, e qui il perché. */
function AnswerNotice({
  testId,
  children,
}: {
  readonly testId: string;
  readonly children: ReactNode;
}): ReactElement {
  return (
    <div
      data-testid={testId}
      className="rounded-md bg-destructive/10 border border-destructive/30 border-l-4 border-l-destructive p-3 text-sm text-foreground"
    >
      {children}
    </div>
  );
}

/**
 * #4999: un nome solo per chi risponde, che non dipende dall'intento. «Tutor» è un id d'intento
 * (ADR-098 §5), e l'agente è uno (ADR-094): chiamarlo come l'intento faceva dire «Tutor» anche
 * a una risposta secca. L'avatar resta quello predefinito della bolla.
 */
const ASSISTANT_NAME = 'Assistente';

const SUGGESTED_DEFAULT: ReadonlyArray<Omit<SuggestedPrompt, 'onClick'>> = [
  { category: 'A', text: 'Posso ripetere questa azione nel turno?' },
  { category: 'C', text: 'Setup per N giocatori?' },
  { category: 'E', text: 'Come si calcola il punteggio?' },
  { category: 'F', text: 'Edge case raro' },
];

export function GameChatTab({
  gameId,
  gameTitle = 'Gioco',
  gameIcon = '🎲',
}: GameChatTabProps): ReactElement {
  const chat = useGameChat(gameId);
  const [inputValue, setInputValue] = useState('');
  const [selectedCitation, setSelectedCitation] = useState<Citation | null>(null);
  // Le risposte fuori contesto di cui l'utente ha chiuso i pulsanti con «Resta qui».
  const [dismissedOoc, setDismissedOoc] = useState<ReadonlySet<string>>(() => new Set());
  const messagesEndRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);

  // G2: auto-scroll to bottom on hydrate complete + new message
  useEffect(() => {
    if (chat.isHydrating) return;
    messagesEndRef.current?.scrollIntoView({ behavior: 'instant' as ScrollBehavior, block: 'end' });
  }, [chat.isHydrating, chat.messages.length, chat.errorMessage]);

  // #4332: per un errore vero `ask` rifiuta (è il contratto dell'hook), e il guasto è già in
  // `chat.isError` / `chat.errorMessage`, che la lista mostra: il catch toglie la promise
  // rifiutata non gestita, non nasconde niente.
  const send = (question: string) => {
    setInputValue('');
    chat.ask(question).catch(() => undefined);
  };

  const handleSubmit = (q: string) => send(q);

  const handleSuggestedClick = (text: string) => send(text);

  const renderAgentExtras = (msg: ChatMessage): ReactNode => {
    const showOoc = msg.outOfContext === true;
    // #5300: il gioco si cambia dalla libreria; «Resta qui» chiude i pulsanti di questa risposta.
    const oocActions: OutOfContextAction[] =
      showOoc && !dismissedOoc.has(msg.id)
        ? [
            { kind: 'switch-game', label: 'Cambia gioco', href: '/library' },
            {
              kind: 'stay',
              label: 'Resta qui',
              // Il pulsante sparisce: il focus torna nel campo, non sul body.
              onClick: () => {
                setDismissedOoc(prev => new Set(prev).add(msg.id));
                inputRef.current?.focus();
              },
            },
          ]
        : [];

    const lowConfAlts: DisclaimerAlternative[] =
      msg.isLowQuality && !showOoc
        ? [
            { label: 'Verifica nel manuale', kind: 'kb' },
            {
              label: 'Cerca online',
              kind: 'external',
              url: `https://www.google.com/search?q=${encodeURIComponent(`${gameTitle} regole`)}`,
            },
          ]
        : [];

    return (
      <>
        {msg.citations && msg.citations.length > 0 && (
          <div className="mt-3 flex flex-wrap gap-2 border-t border-dashed border-[hsl(var(--c-agent)/0.25)] pt-3">
            {msg.citations.map((c, i) => {
              // Citation type (domain.ts:134) ha pageNumber + snippet ma NO sectionTitle.
              // Usiamo il primo segmento dello snippet (max 60 char) come "section title".
              const previewTitle = c.snippet
                ? c.snippet.length > 60
                  ? c.snippet.slice(0, 57) + '…'
                  : c.snippet
                : `Documento ${i + 1}`;
              return (
                <CitationChip
                  key={`${c.documentId}-${c.pageNumber}-${i}`}
                  pageNumber={c.pageNumber}
                  sectionTitle={previewTitle}
                  snippet={c.snippet}
                  onClick={() => setSelectedCitation(c)}
                />
              );
            })}
          </div>
        )}
        {msg.isLowQuality && !showOoc && (
          // Il disclaimer prefissa già "⚠️ Non sono certo." nel suo <strong>,
          // quindi rimuoviamo un eventuale prefisso "non sono certo[, .]" dal
          // content per evitare duplicazione testuale (e collisioni getByText).
          <LowConfidenceDisclaimer
            summary={msg.content.replace(/^\s*non sono certo[\s,.\-—]*/i, '')}
            alternatives={lowConfAlts}
          />
        )}
        {showOoc && <OutOfContextActions actions={oocActions} />}
        {msg.overallConfidence !== undefined && (
          <div className="mt-2 flex items-center justify-between gap-2 flex-wrap">
            <ConfidenceBadge score={msg.overallConfidence} />
          </div>
        )}
      </>
    );
  };

  const suggested: SuggestedPrompt[] = SUGGESTED_DEFAULT.map(p => ({
    ...p,
    onClick: () => handleSuggestedClick(p.text),
  }));

  return (
    <div className="flex h-full flex-col">
      <GameChatHeader gameTitle={gameTitle} gameIcon={gameIcon} intent={chat.intent} />

      <div className="flex flex-1 overflow-hidden">
        {/* Desktop sidebar — hidden under lg */}
        <div className="hidden lg:block">
          <GameChatSidebar
            gameTitle={gameTitle}
            gameIcon={gameIcon}
            history={[]}
            onHistorySelect={() => {}}
          />
        </div>

        <div className="flex flex-1 flex-col overflow-hidden">
          <div
            role="log"
            aria-live="polite"
            className="flex flex-1 flex-col gap-4 overflow-y-auto p-4"
          >
            {chat.isHydrating ? (
              <ChatBubbleSkeleton count={3} />
            ) : (
              <>
                {chat.hasHistoricalMessages && chat.messages.some(m => !m.isHistorical) && (
                  <ChatHistoryBanner />
                )}
                {chat.messages.map(msg =>
                  msg.role === 'user' ? (
                    <ChatBubble
                      key={msg.id}
                      role="user"
                      content={msg.content}
                      isHistorical={msg.isHistorical}
                    />
                  ) : (
                    <ChatBubble
                      key={msg.id}
                      role="agent"
                      // Quando isLowQuality === true, il content della risposta è
                      // mostrato dentro il LowConfidenceDisclaimer come summary —
                      // sopprimiamo qui per evitare duplicazione UX.
                      // #4988: l'assistente risponde in Markdown (grassetto, elenchi); senza rendering
                      // si vedevano gli asterischi e l'elenco schiacciato in un paragrafo. Il testo
                      // dell'utente resta testo semplice. Le cautele sull'output del modello e gli
                      // stili degli elenchi stanno in AssistantMarkdown, condiviso con la chat (#4202).
                      // #5300: solo quando il disclaimer c'è davvero. Una risposta fuori contesto è
                      // anche a bassa qualità, ma il disclaimer lì non si mostra: sopprimere il testo
                      // lasciava una bolla senza parole, con i soli pulsanti.
                      content={
                        msg.isLowQuality && msg.outOfContext !== true ? (
                          ''
                        ) : (
                          <AssistantMarkdown
                            content={msg.content}
                            className="text-base leading-relaxed"
                          />
                        )
                      }
                      agentName={ASSISTANT_NAME}
                      isHistorical={msg.isHistorical}
                    >
                      {renderAgentExtras(msg)}
                    </ChatBubble>
                  )
                )}
                {chat.isLoading && (
                  <ChatBubble role="agent" content="" agentName={ASSISTANT_NAME}>
                    <TypingIndicator hint="Cerco nella KB" />
                  </ChatBubble>
                )}
                {/* #4168 (5g-b): la domanda fermata dalla quota del piano. Sta nella lista dei
                    messaggi, che è già una regione viva (role="log"): chi usa uno screen reader
                    lo sente arrivare come un messaggio. Una regione viva sua, annidata, lo farebbe
                    annunciare due volte. */}
                {chat.tierLimit && <TierLimitNotice limit={chat.tierLimit} />}
                {/* #4388: due risposte già aperte, la terza è rifiutata (429). Come l'avviso della quota,
                    sta nella lista dei messaggi, che è già una regione viva: niente role="alert" annidato. */}
                {chat.refusal && (
                  <AnswerNotice testId="answer-refusal">{chat.refusal}</AnswerNotice>
                )}
                {/* #4332: un errore vero dello stream. Stessa posizione e stesso motivo di sopra: la
                    lista è già una regione viva. La domanda resta, e l'invio è di nuovo libero. */}
                {chat.errorMessage && (
                  <AnswerNotice testId="answer-error">{chat.errorMessage}</AnswerNotice>
                )}
                <div ref={messagesEndRef} aria-hidden="true" />
              </>
            )}
          </div>
          <SuggestedPrompts prompts={suggested} groupLabel="Domande comuni" />
          <ChatInputBar
            value={inputValue}
            onChange={setInputValue}
            onSubmit={handleSubmit}
            disabled={chat.isLoading}
            placeholder="Scrivi una domanda all'assistente…"
            inputRef={inputRef}
          />
        </div>
      </div>

      <CitationModal
        citation={selectedCitation}
        open={selectedCitation !== null}
        onClose={() => setSelectedCitation(null)}
        gameId={gameId}
      />
    </div>
  );
}
