/**
 * ChatMobile - Full mobile chat view with SSE streaming
 *
 * Props: threadId
 * Loads thread via api.chat.getThreadById, renders messages,
 * and streams responses via useAgentChatStream.
 */

'use client';

import React, { useState, useEffect, useCallback, useMemo, useRef } from 'react';

import { Send } from 'lucide-react';
import { useRouter } from 'next/navigation';

import { usePendingFirstMessage } from '@/components/chat/shared';
import { AssistantMarkdown } from '@/components/chat/shared/AssistantMarkdown';
import { MobileHeader } from '@/components/ui/navigation/MobileHeader';
import { useAgentChatStream } from '@/hooks/useAgentChatStream';
import { api } from '@/lib/api';
import { qaStream, QA_EVENT_TYPES, type ContinuationData } from '@/lib/api/clients/chatClient';
import type { ChatThreadDto, ChatThreadMessageDto } from '@/lib/api/schemas/chat.schemas';
import { ANSWER_INTENT_LABELS, intentOf } from '@/lib/chat/answer-intent';
import { cn } from '@/lib/utils';

import { CitationBlock } from './CitationBlock';
import { withoutReplacedLine } from './continuationReplace';
import { ContinueButton } from './ContinueButton';
import {
  CONTINUATION_NOT_SAVED_MESSAGE,
  persistAssistantAnswer,
  persistContinuedAnswer,
} from './persistAssistantAnswer';
import {
  CONTINUATION_INVALID,
  QA_CONTINUATION_FAILED_MESSAGE,
  QaTooManyRequestsError,
  isQaRequestCancelled,
  qaRequestFailureMessage,
  qaStreamErrorMessage,
} from './qaStreamErrors';
import { QuickPromptChips } from './QuickPromptChips';
import {
  TIER_LIMIT_EXCEEDED,
  TierLimitRegion,
  readTierLimit,
  type TierLimit,
} from './TierLimitNotice';

// ─── Types ──────────────────────────────────────────────────────────────────

interface LocalMessage {
  id: string;
  role: 'user' | 'assistant';
  content: string;
  timestamp: string;
  citations?: CitationItem[];
  followUpQuestions?: string[];
  snippets?: Array<{ text: string; source: string; page: number; line: number; score: number }>;
  continuationToken?: string;
  /** True when this assistant message was set from an SSE Error event (#1814). */
  isError?: boolean;
}

interface CitationItem {
  title: string;
  source?: string;
}

export interface ChatMobileProps {
  threadId: string;
}

// ─── Citation Chip ──────────────────────────────────────────────────────────

function CitationChip({ citation }: { citation: CitationItem }) {
  return (
    <span className="inline-flex items-center gap-1 px-2 py-0.5 rounded-full bg-amber-500/20 text-amber-300 text-[10px] font-nunito">
      {citation.title}
    </span>
  );
}

// ─── Message Bubble ─────────────────────────────────────────────────────────

function MessageBubble({
  message,
  onContinue,
  isSending,
}: {
  message: LocalMessage;
  onContinue?: (token: string) => void;
  isSending?: boolean;
}) {
  const isUser = message.role === 'user';

  return (
    <div
      data-testid={`message-${message.role}`}
      className={cn('flex', isUser ? 'justify-end' : 'justify-start')}
    >
      <div
        className={cn(
          'max-w-[85%] rounded-2xl px-4 py-2.5 text-sm font-nunito',
          isUser
            ? 'bg-[var(--bg-card)] text-[var(--text)] rounded-br-md'
            : message.isError
              ? 'bg-red-500/10 border border-red-500/30 text-red-400 rounded-bl-md'
              : 'bg-[var(--glass-bg)] backdrop-blur-sm border border-[var(--glass-border)] text-[var(--text)] rounded-bl-md'
        )}
      >
        {/* #4202: the answer is Markdown, rendered as on desktop; the user's text stays literal. */}
        {isUser ? (
          <p className="whitespace-pre-wrap break-words">{message.content}</p>
        ) : (
          <AssistantMarkdown content={message.content} className="break-words" />
        )}
        {/* Legacy citation chips */}
        {message.citations && message.citations.length > 0 && (
          <div className="flex flex-wrap gap-1 mt-2">
            {message.citations.map((c, i) => (
              <CitationChip key={i} citation={c} />
            ))}
          </div>
        )}
        {/* #4202 (D1): the sources of the answer, all of them, as chips — none inside its text. */}
        {!isUser && message.snippets && message.snippets.length > 0 && (
          <CitationBlock snippets={message.snippets} />
        )}
        {/* Continue button — bind the token to a const so the closure captures
            a non-null value (TypeScript can't preserve the narrow into the
            arrow function body). */}
        {!isUser &&
          message.continuationToken &&
          onContinue &&
          (() => {
            const token = message.continuationToken;
            return (
              <ContinueButton onContinue={() => onContinue(token)} isLoading={isSending ?? false} />
            );
          })()}
      </div>
    </div>
  );
}

// ─── Streaming Bubble ───────────────────────────────────────────────────────

function StreamingBubble({ content }: { content: string }) {
  return (
    <div className="flex justify-start">
      <div
        className={cn(
          'max-w-[85%] rounded-2xl rounded-bl-md px-4 py-2.5 text-sm font-nunito',
          'bg-[var(--glass-bg)] backdrop-blur-sm border border-[var(--glass-border)] text-[var(--text)]'
        )}
      >
        <p className="whitespace-pre-wrap break-words">{content}</p>
        <span className="inline-block w-2 h-4 ml-0.5 bg-amber-500 animate-pulse rounded-sm" />
      </div>
    </div>
  );
}

// ─── Streaming Loading Dots ─────────────────────────────────────────────────

function StreamingLoadingDots({ message }: { message: string }) {
  return (
    <div className="flex justify-start">
      <div className="max-w-[85%] rounded-2xl rounded-bl-md px-4 py-3 bg-[var(--glass-bg)] border border-[var(--glass-border)]">
        <div className="flex items-center gap-2">
          <div className="flex gap-1">
            <span className="h-1.5 w-1.5 rounded-full bg-amber-500 animate-bounce" />
            <span className="h-1.5 w-1.5 rounded-full bg-amber-500 animate-bounce [animation-delay:0.15s]" />
            <span className="h-1.5 w-1.5 rounded-full bg-amber-500 animate-bounce [animation-delay:0.3s]" />
          </div>
          <span className="text-xs text-[var(--text-sec)] font-nunito">{message}</span>
        </div>
      </div>
    </div>
  );
}

// ─── Main Component ─────────────────────────────────────────────────────────

/** #4838: la coda della bolla quando la risposta è arrivata ma il thread non l'ha accettata. */
export const ANSWER_NOT_SAVED_MESSAGE =
  'Risposta non salvata nella conversazione: ricaricando la pagina non ci sarà. Riprova a fare la domanda.';

export function ChatMobile({ threadId }: ChatMobileProps) {
  const router = useRouter();
  const messagesEndRef = useRef<HTMLDivElement>(null);

  // State
  const [thread, setThread] = useState<ChatThreadDto | null>(null);
  const [messages, setMessages] = useState<LocalMessage[]>([]);
  const [inputValue, setInputValue] = useState('');
  const [isLoading, setIsLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [isSending, setIsSending] = useState(false);
  // #4168 (5g-b): la domanda fermata dalla quota del piano.
  const [tierLimit, setTierLimit] = useState<TierLimit | null>(null);
  // #4389: perché l'ultimo «Continua» non ha dato il seguito. Gli errori di una domanda stanno nella
  // bolla; questi no, perché la bolla tiene il testo già arrivato.
  const [continuationError, setContinuationError] = useState<string | null>(null);
  const qaAbortRef = useRef<AbortController | null>(null);

  // SSE Streaming
  // Issue #4139: `sendMessage` is no longer destructured from this hook. Its only
  // caller here was the branch that posted to /api/v1/agents/{agentId}/chat, a
  // route the backend never mounted; this surface's working path streams through
  // `qaStream` in chatClient instead. `state` is still read for rendering, so the
  // two implementations are duplicate streaming to consolidate - not a change to
  // make inside a fix whose subject is the dead URL.
  const { state: streamState } = useAgentChatStream({
    onComplete: (answer, metadata) => {
      const assistantMessage: LocalMessage = {
        id: `assistant-${Date.now()}`,
        role: 'assistant',
        content: answer,
        timestamp: new Date().toISOString(),
        followUpQuestions: metadata.followUpQuestions,
      };
      setMessages(prev => [...prev, assistantMessage]);
    },
    onError: () => {
      // Error state handled via streamState.error
    },
  });

  // Follow-up questions from the last assistant message
  const followUpQuestions = useMemo(() => {
    const lastAssistant = [...messages].reverse().find(m => m.role === 'assistant');
    return lastAssistant?.followUpQuestions ?? [];
  }, [messages]);

  // Also include streaming follow-ups
  const activeFollowUps = useMemo(() => {
    if (streamState.followUpQuestions.length > 0) return streamState.followUpQuestions;
    return followUpQuestions;
  }, [streamState.followUpQuestions, followUpQuestions]);

  // Auto-scroll
  const scrollToBottom = useCallback(() => {
    messagesEndRef.current?.scrollIntoView({ behavior: 'smooth' });
  }, []);

  useEffect(() => {
    scrollToBottom();
  }, [messages, streamState.currentAnswer, scrollToBottom]);

  // Abort QA stream on unmount
  useEffect(() => {
    return () => {
      qaAbortRef.current?.abort();
    };
  }, []);

  // Load thread
  useEffect(() => {
    // L'avviso di un thread non deve restare sull'altro: la pagina non rimonta la vista.
    setTierLimit(null);
    setContinuationError(null);
    // #4740: un caricamento superato (cambio di thread, o il doppio montaggio di StrictMode in sviluppo) non
    // deve scrivere dopo quello che l'ha sostituito: con la domanda di un Quick Start appena spedita, un
    // caricamento tardivo cancellerebbe le bolle già a schermo.
    let cancelled = false;
    async function loadThread() {
      setIsLoading(true);
      setLoadError(null);
      try {
        const threadData = await api.chat.getThreadById(threadId);
        if (cancelled) return;
        if (!threadData) {
          setLoadError('Thread non trovato');
          return;
        }

        setThread(threadData);

        const mapped: LocalMessage[] = (threadData.messages ?? []).map(
          (m: ChatThreadMessageDto) => ({
            id: m.backendMessageId ?? `msg-${Date.now()}-${Math.random()}`,
            role: m.role as 'user' | 'assistant',
            content: m.content,
            timestamp: m.timestamp,
          })
        );
        setMessages(mapped);
      } catch {
        if (!cancelled) setLoadError('Errore nel caricamento della conversazione');
      } finally {
        if (!cancelled) setIsLoading(false);
      }
    }

    void loadThread();
    return () => {
      cancelled = true;
    };
  }, [threadId]);

  // Handle continuation — append more content to the answer that carries the token
  const handleContinue = useCallback(
    (continuationToken: string) => {
      void (async () => {
        setIsSending(true);
        // #4389: come per una domanda, l'esito della continuazione di prima non resta a schermo.
        // L'avviso del piano invece resta: una continuazione non consuma la quota né la ripristina,
        // quindi l'avviso di una domanda oltre quota è ancora vero.
        setContinuationError(null);
        const abortController = new AbortController();
        qaAbortRef.current = abortController;
        try {
          // #4389: la risposta da continuare è quella che porta il gettone, non l'ultima. «Continua»
          // compare su ogni risposta che ne ha ancora uno, e una domanda nuova non toglie quelli di
          // prima: prendendo l'ultima, il seguito finiva in coda alla risposta sbagliata e il gettone
          // tolto (anche quello rifiutato) era il suo.
          const target = messages.find(
            m => m.role === 'assistant' && m.continuationToken === continuationToken
          );
          if (!target || !thread?.gameId) return;
          // #5247: on an answer that could not be saved the notice follows the answer. The continuation goes
          // into the answer, before the notice: appended after it, it read as part of the notice, and the
          // unfinished line was no longer at the end of the bubble to be replaced.
          const notSaved = `\n\n${ANSWER_NOT_SAVED_MESSAGE}`;
          const notice = target.content.endsWith(notSaved) ? notSaved : '';
          let appendedContent = target.content.slice(0, target.content.length - notice.length);
          // #5231: the answer the bubble shows, without the notice, which is what gets saved. A line replaced by
          // #5247 leaves the bubble only with the token that follows it, so `appendedContent` can be ahead of it.
          const before = appendedContent;
          let shown = appendedContent;

          for await (const event of qaStream(
            // #4998: the server reads the thread's intent and history from chatId, as for a question.
            { gameId: thread.gameId, query: '', continuationToken, chatId: threadId },
            abortController.signal
          )) {
            if (event.type === QA_EVENT_TYPES.TOKEN) {
              const token =
                typeof event.data === 'string'
                  ? event.data
                  : ((event.data as { token?: string })?.token ?? '');
              if (token) {
                appendedContent += token;
                shown = appendedContent;
                const content = appendedContent + notice;
                setMessages(prev =>
                  prev.map(m =>
                    m.id === target.id ? { ...m, content, continuationToken: undefined } : m
                  )
                );
              }
            } else if (event.type === QA_EVENT_TYPES.CONTINUATION_REPLACE) {
              // #5247: the model wrote the unfinished last line again; the tokens that follow start with it.
              // The line goes only if the bubble ends with it, so nothing already read is lost.
              appendedContent = withoutReplacedLine(appendedContent, event.data);
            } else if (event.type === QA_EVENT_TYPES.ERROR) {
              // #4389: il backend chiude la continuazione senza darla. Non è il ramo Error dell'invio,
              // che toglie la bolla o ne sostituisce il testo: qui la bolla tiene il testo già
              // arrivato, e un «Continua» successivo appenderebbe i token dopo un messaggio d'errore.
              const errData = event.data as {
                errorMessage?: string;
                errorCode?: string;
                message?: string;
              };
              if (errData?.errorCode === TIER_LIMIT_EXCEEDED) {
                setTierLimit(readTierLimit(errData));
              } else {
                setContinuationError(
                  qaStreamErrorMessage(
                    errData?.errorCode,
                    errData?.errorMessage ?? errData?.message
                  )
                );
              }
              if (errData?.errorCode === CONTINUATION_INVALID) {
                // Il gettone non tornerà valido: «Continua» porterebbe solo allo stesso rifiuto.
                // Per gli altri codici resta, perché il gateway che rifiuta prima del primo token
                // lo lascia valido.
                setMessages(prev =>
                  prev.map(m => (m.id === target.id ? { ...m, continuationToken: undefined } : m))
                );
              }
              abortController.abort();
              return;
            }
          }
          // #5247: a continuation that ended has spent its token, even without a token of text: the server
          // holds what only repeats the line on screen. «Continua» would only be refused.
          setMessages(prev =>
            prev.map(m => (m.id === target.id ? { ...m, continuationToken: undefined } : m))
          );
          // #5231: the thread gets the whole answer on screen, in the same message. Only a continuation that
          // ended is saved, as for the answer itself: one the server interrupted left above, and one the user
          // stopped did not end. An answer the thread never took (its notice is there) has nothing to update,
          // and its notice already says that reloading loses it.
          if (!notice && shown !== before && !abortController.signal.aborted) {
            const saved = await persistContinuedAnswer(threadId, target.id, shown);
            if (!saved) {
              // As for the answer itself (#4838): the text stays readable, and the bubble says that the
              // continuation is not in the thread.
              const content = `${shown}\n\n${CONTINUATION_NOT_SAVED_MESSAGE}`;
              setMessages(prev =>
                prev.map(m => (m.id === target.id ? { ...m, content, isError: true } : m))
              );
            }
          }
        } catch (err) {
          // #4388: con due risposte già aperte il backend rifiuta «Continua» con 429. #4389: prima
          // questo catch inghiottiva tutto, 429 compreso, e il pulsante non faceva niente di visibile.
          // Ora ogni fallimento della richiesta si dice nell'avviso; un annullamento no.
          if (!isQaRequestCancelled(err, abortController.signal)) {
            setContinuationError(qaRequestFailureMessage(err, QA_CONTINUATION_FAILED_MESSAGE));
          }
        } finally {
          setIsSending(false);
          qaAbortRef.current = null;
        }
      })();
    },
    [messages, thread?.gameId, threadId]
  );

  // Send message — SSE streaming when a game context is available, REST fallback otherwise
  const handleSend = useCallback(
    (content?: string) => {
      const text = (content || inputValue).trim();
      if (!text || streamState.isStreaming || isSending) return;

      setInputValue('');
      setTierLimit(null);
      setContinuationError(null);

      // Optimistic: add user message
      const userMessage: LocalMessage = {
        id: `user-${Date.now()}`,
        role: 'user',
        content: text,
        timestamp: new Date().toISOString(),
      };
      setMessages(prev => [...prev, userMessage]);

      // Issue #4139: an `if (agentId)` branch stood here, BEFORE the game path, and
      // sent to /api/v1/agents/{agentId}/chat — a route the backend never mounted. So
      // a thread carrying both an agentId and a gameId took the dead path and never
      // reached the working one. The game path is now the only SSE path.

      // QA stream path: game context available → use RAG QA streaming
      if (thread?.gameId) {
        // Capture gameId in a const so the async closure below preserves the
        // narrow (TypeScript can't keep the `thread?.gameId` narrow alive
        // across the async IIFE boundary).
        const gameId = thread.gameId;
        setIsSending(true);
        const assistantMsgId = `assistant-${Date.now()}`;
        setMessages(prev => [
          ...prev,
          {
            id: assistantMsgId,
            role: 'assistant',
            content: '',
            timestamp: new Date().toISOString(),
          },
        ]);

        const abortController = new AbortController();
        qaAbortRef.current = abortController;

        void (async () => {
          let finalAnswer = '';
          let followUps: string[] = [];
          // #4838: la versione del profilo e la lingua della risposta, salvate col messaggio come sul desktop
          let profileVersionId: string | null = null;
          let answerLanguage: string | null = null;
          try {
            await api.chat.addMessage(threadId, { content: text, role: 'user' });

            for await (const event of qaStream(
              { gameId, query: text, chatId: threadId, responseStyle: 'concise' },
              abortController.signal
            )) {
              switch (event.type) {
                case QA_EVENT_TYPES.CONTINUATION_AVAILABLE: {
                  const data = event.data as ContinuationData;
                  if (data.continuationToken) {
                    setMessages(prev =>
                      prev.map(m =>
                        m.id === assistantMsgId
                          ? { ...m, continuationToken: data.continuationToken }
                          : m
                      )
                    );
                  }
                  break;
                }
                case QA_EVENT_TYPES.CITATIONS: {
                  const data = event.data as {
                    citations?: Array<{
                      text: string;
                      source: string;
                      page: number;
                      line: number;
                      score: number;
                    }>;
                  };
                  if (data.citations) {
                    setMessages(prev =>
                      prev.map(m =>
                        m.id === assistantMsgId ? { ...m, snippets: data.citations } : m
                      )
                    );
                  }
                  break;
                }
                case 7: {
                  const token =
                    typeof event.data === 'string'
                      ? event.data
                      : ((event.data as { token?: string })?.token ?? '');
                  if (token) {
                    finalAnswer += token;
                    const currentContent = finalAnswer;
                    setMessages(prev =>
                      prev.map(m =>
                        m.id === assistantMsgId ? { ...m, content: currentContent } : m
                      )
                    );
                  }
                  break;
                }
                case 4: {
                  const data = event.data as {
                    answer?: string;
                    followUpQuestions?: string[];
                    profileVersionId?: string | null;
                    language?: string | null;
                  };
                  if (data.answer) finalAnswer = data.answer;
                  if (data.followUpQuestions) followUps = data.followUpQuestions;
                  // Come gli altri campi: un frame di coda senza non azzera ciò che il primo ha dato.
                  if (data.profileVersionId) profileVersionId = data.profileVersionId;
                  if (data.language) answerLanguage = data.language;
                  break;
                }
                case 6: {
                  const citations = (event.data as { snippets?: CitationItem[] })?.snippets;
                  if (citations) {
                    setMessages(prev =>
                      prev.map(m => (m.id === assistantMsgId ? { ...m, citations } : m))
                    );
                  }
                  break;
                }
                case QA_EVENT_TYPES.ERROR: {
                  // BE sends `{ errorMessage, errorCode }` (Models/Contracts.cs StreamingErrorEvent).
                  // Read both names defensively in case future emitters use the shorter `message`.
                  // #1814: previously fell through to the post-loop finalize block which overwrote
                  // `content` with the empty `finalAnswer`, hiding the error from the user.
                  const errData = event.data as {
                    errorMessage?: string;
                    errorCode?: string;
                    message?: string;
                  };
                  if (errData?.errorCode === TIER_LIMIT_EXCEEDED) {
                    // #4168 (5g-b): non è un guasto — per oggi le domande del piano sono finite.
                    // Come sul desktop: la bolla vuota se ne va e compare l'avviso, col link ai piani.
                    setMessages(prev => prev.filter(m => m.id !== assistantMsgId));
                    setTierLimit(readTierLimit(errData));
                    abortController.abort();
                    return;
                  }
                  const errorMsg =
                    errData?.errorMessage ?? errData?.message ?? 'Errore nella risposta';
                  setMessages(prev =>
                    prev.map(m =>
                      m.id === assistantMsgId ? { ...m, content: errorMsg, isError: true } : m
                    )
                  );
                  abortController.abort();
                  return;
                }
              }
            }

            // Finalize
            setMessages(prev =>
              prev.map(m =>
                m.id === assistantMsgId
                  ? {
                      ...m,
                      content: finalAnswer,
                      followUpQuestions: followUps.length > 0 ? followUps : undefined,
                    }
                  : m
              )
            );

            // #4838: la risposta si salva nel thread, come fa il desktop. Prima non si salvava: su telefono
            // si vedeva mentre arrivava e ricaricando il thread restava solo la domanda. Si arriva qui solo
            // a stream concluso: su un errore del backend si è usciti prima, e il testo parziale non diventa
            // un messaggio del thread.
            if (finalAnswer) {
              try {
                const savedId = await persistAssistantAnswer(threadId, {
                  content: finalAnswer,
                  profileVersionId,
                  language: answerLanguage,
                });
                // #5231: la bolla prende l'id che il backend ha dato alla risposta, come sul desktop. Il seguito
                // di «Continua» si salva in quel messaggio: con l'id provvisorio non si sa quale aggiornare.
                if (savedId) {
                  setMessages(prev =>
                    prev.map(m => (m.id === assistantMsgId ? { ...m, id: savedId } : m))
                  );
                }
              } catch {
                // Un salvataggio rifiutato (rete, sessione scaduta, 5xx) non deve lasciare la bolla
                // identica a un successo: sarebbe il sintomo di #4838 su un'altra causa. La risposta
                // resta leggibile — buttarla su telefono sarebbe peggio — ma la bolla dice che nel
                // thread non c'è.
                setMessages(prev =>
                  prev.map(m =>
                    m.id === assistantMsgId
                      ? {
                          ...m,
                          content: `${finalAnswer}\n\n${ANSWER_NOT_SAVED_MESSAGE}`,
                          isError: true,
                        }
                      : m
                  )
                );
              }
            }
          } catch (err) {
            if (!abortController.signal.aborted) {
              // #4388: due risposte già aperte, la terza è rifiutata con 429: la bolla dice di aspettare.
              const refused = err instanceof QaTooManyRequestsError;
              setMessages(prev =>
                prev.map(m =>
                  m.id === assistantMsgId
                    ? {
                        ...m,
                        content:
                          finalAnswer ||
                          qaRequestFailureMessage(err, 'Errore nella generazione della risposta'),
                        ...(refused ? { isError: true } : {}),
                      }
                    : m
                )
              );
            }
          } finally {
            setIsSending(false);
            qaAbortRef.current = null;
          }
        })();
        return;
      }

      // REST fallback (no game, no agent)
      void (async () => {
        try {
          const response = await api.chat.addMessage(threadId, {
            content: text,
            role: 'user',
          });
          if (response?.messages) {
            setMessages(
              response.messages.map(m => ({
                id: m.backendMessageId ?? `msg-${Date.now()}-${Math.random()}`,
                role: m.role as 'user' | 'assistant',
                content: m.content,
                timestamp: m.timestamp,
              }))
            );
          }
        } catch {
          setMessages(prev => prev.filter(m => m.id !== userMessage.id));
        }
      })();
    },
    [inputValue, streamState.isStreaming, isSending, thread?.gameId, threadId]
  );

  // Key handler
  const handleKeyDown = useCallback(
    (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
      if (e.key === 'Enter' && !e.shiftKey) {
        e.preventDefault();
        handleSend();
      }
    },
    [handleSend]
  );

  // #4740: the question of a Quick Start, left by the start page, goes out once the thread is open.
  usePendingFirstMessage({
    threadId,
    view: 'mobile',
    ready:
      !isLoading &&
      thread?.id === threadId &&
      !!thread.gameId &&
      (thread.messages ?? []).length === 0,
    send: handleSend,
  });

  // Header title
  const headerTitle = thread?.title ?? 'Chat';

  // Loading
  if (isLoading) {
    return (
      <div className="flex flex-col h-dvh bg-[var(--bg)]">
        <MobileHeader title="Caricamento..." onBack={() => router.push('/chat')} />
        <div className="flex-1 flex items-center justify-center">
          <div className="animate-spin rounded-full h-10 w-10 border-b-2 border-amber-500" />
        </div>
      </div>
    );
  }

  // Load error
  if (loadError) {
    return (
      <div className="flex flex-col h-dvh bg-[var(--bg)]">
        <MobileHeader title="Errore" onBack={() => router.push('/chat')} />
        <div className="flex-1 flex items-center justify-center px-6">
          <div className="text-center">
            <p className="text-red-500 font-nunito mb-3">{loadError}</p>
            <button
              onClick={() => router.push('/chat')}
              className="text-amber-600 hover:text-amber-700 underline text-sm font-nunito"
            >
              Torna alla lista chat
            </button>
          </div>
        </div>
      </div>
    );
  }

  return (
    <div className="flex flex-col h-dvh bg-[var(--bg)]">
      {/* Header */}
      {/* #4999 (ADR-098 §5): l'intento del thread, in sola lettura. Sul telefono non si sceglie (decisione
          del committente del 2026-11-12): si legge, perché è quello con cui il server risponde. */}
      <MobileHeader
        title={headerTitle}
        onBack={() => router.push('/chat')}
        rightActions={
          <span
            data-testid="thread-intent"
            className="rounded-full bg-muted px-2 py-0.5 text-[11px] font-semibold text-foreground"
          >
            <span className="sr-only">Intento della risposta: </span>
            {ANSWER_INTENT_LABELS[intentOf(thread?.agentType)]}
          </span>
        }
      />

      {/* Messages area */}
      <div className="flex-1 overflow-y-auto px-3 py-4 space-y-3">
        {messages.length === 0 && !streamState.isStreaming && (
          <div className="text-center py-12 text-[var(--text-sec)] font-nunito">
            <p className="text-sm">Inizia la conversazione inviando un messaggio.</p>
          </div>
        )}

        {messages.map(msg => (
          <MessageBubble
            key={msg.id}
            message={msg}
            onContinue={handleContinue}
            isSending={isSending}
          />
        ))}

        {/* Streaming states */}
        {streamState.isStreaming && streamState.currentAnswer && (
          <StreamingBubble content={streamState.currentAnswer} />
        )}

        {streamState.isStreaming && !streamState.currentAnswer && streamState.statusMessage && (
          <StreamingLoadingDots message={streamState.statusMessage} />
        )}

        {/* Stream error */}
        {streamState.error && (
          <div className="mx-2 p-2 bg-red-500/10 text-red-400 rounded-lg text-xs font-nunito border border-red-500/20">
            {streamState.error}
          </div>
        )}

        {/* #4168 (5g-b): la quota del piano */}
        <TierLimitRegion limit={tierLimit} className="mx-2" />
        {/* #4389: perché «Continua» non ha dato il seguito. Come la regione della quota c'è da subito,
            vuota: una regione viva montata già piena non viene annunciata da tutti gli screen reader. */}
        <div
          role="alert"
          className={
            continuationError
              ? 'mx-2 rounded-lg border border-destructive/30 bg-destructive/10 p-2 text-xs font-nunito text-destructive-text'
              : undefined
          }
        >
          {continuationError}
        </div>

        <div ref={messagesEndRef} />
      </div>

      {/* Quick prompts (hidden while streaming) */}
      {!streamState.isStreaming && activeFollowUps.length > 0 && (
        <QuickPromptChips
          prompts={activeFollowUps}
          onSelect={q => handleSend(q)}
          className="px-4 py-2"
        />
      )}

      {/* Input area */}
      <div className="border-t border-[var(--glass-border)] px-3 py-3 bg-[var(--bg-card)] backdrop-blur-sm">
        <div className="flex items-end gap-2">
          <textarea
            value={inputValue}
            onChange={e => setInputValue(e.target.value)}
            onKeyDown={handleKeyDown}
            placeholder="Scrivi un messaggio..."
            rows={1}
            className={cn(
              'flex-1 resize-none rounded-xl border border-[var(--glass-border)] px-4 py-2.5',
              'bg-[var(--glass-bg)] text-sm font-nunito',
              'placeholder:text-[var(--text-sec)] focus:outline-none focus:ring-2 focus:ring-amber-500/40',
              'max-h-24'
            )}
            disabled={streamState.isStreaming}
            data-testid="message-input"
          />
          <button
            onClick={() => handleSend()}
            disabled={!inputValue.trim() || streamState.isStreaming}
            className={cn(
              'p-2.5 rounded-xl transition-all duration-200 shrink-0',
              inputValue.trim() && !streamState.isStreaming
                ? 'bg-amber-500 hover:bg-amber-600 text-white'
                : 'bg-[var(--glass-bg)] text-[var(--text-sec)]'
            )}
            aria-label="Invia messaggio"
            data-testid="send-btn"
          >
            {streamState.isStreaming ? (
              <div className="h-5 w-5 border-2 border-border border-t-white rounded-full animate-spin" />
            ) : (
              <Send className="h-5 w-5" />
            )}
          </button>
        </div>
      </div>
    </div>
  );
}
