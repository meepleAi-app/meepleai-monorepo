/**
 * ChatThreadView - Split view layout for active chat (Issue #4364)
 *
 * Composes the split layout:
 * - Header with title, agent, actions
 * - Left: Chat messages + input (60-65%)
 * - Right: ChatInfoPanel (35-40%)
 *
 * Responsive:
 * - Desktop (lg+): Full split view
 * - Tablet/Mobile: Chat full width, info as drawer
 */

'use client';

import React, { useState, useEffect, useCallback, useMemo, useRef } from 'react';

import { Wifi, WifiOff } from 'lucide-react';
import Link from 'next/link';
import { useRouter } from 'next/navigation';

import { AgentSelector, type AgentType, AGENT_NAMES } from '@/components/agent/AgentSelector';
import { useAuth } from '@/components/auth/AuthProvider';
import {
  collectCitations,
  getSuggestedQuestions,
  useChatScroll,
  usePendingFirstMessage,
  useThreadMessages,
} from '@/components/chat/shared';
import { PageViewerPanel } from '@/components/chat/viewer/PageViewerPanel';
import { buildWelcomeMessage, getWelcomeFollowUpQuestions } from '@/config/agent-welcome';
import { useAgentChatStream } from '@/hooks/useAgentChatStream';
import { useVoiceInput } from '@/hooks/useVoiceInput';
import { useVoiceOutput } from '@/hooks/useVoiceOutput';
import { api } from '@/lib/api';
import { qaStream, QA_EVENT_TYPES, type ContinuationData } from '@/lib/api/clients/chatClient';
import type { OwnershipResult } from '@/lib/api/schemas/ownership.schemas';
import { intentOf } from '@/lib/chat/answer-intent';
import { cn } from '@/lib/utils';
import { useVoicePreferencesStore } from '@/stores/voice/store';
import { isAdminOrAbove, isEditorOrAbove } from '@/types/auth';

import { ChatInfoPanel } from './ChatInfoPanel';
import { ChatInputArea } from './ChatInputArea';
import { ChatMessageList, type ChatMessageItem } from './ChatMessageList';
import { ChatThreadHeader } from './ChatThreadHeader';
import { withoutReplacedLine } from './continuationReplace';
import { DebugStepCard } from './DebugStepCard';
import { DebugSummaryBar } from './DebugSummaryBar';
import {
  CONTINUATION_NOT_SAVED_MESSAGE,
  persistAssistantAnswer,
  persistContinuedAnswer,
} from './persistAssistantAnswer';
import {
  CONTINUATION_INVALID,
  QA_CONTINUATION_FAILED_MESSAGE,
  isQaRequestCancelled,
  qaRequestFailureMessage,
  qaStreamErrorMessage,
} from './qaStreamErrors';
import { RAG_OWNERSHIP_REQUIRED, RagOwnershipRequiredNotice } from './RagOwnershipRequiredNotice';
import {
  TIER_LIMIT_EXCEEDED,
  TierLimitRegion,
  readTierLimit,
  type TierLimit,
} from './TierLimitNotice';
import { VoiceTranscriptOverlay } from './VoiceTranscriptOverlay';

// ============================================================================
// Types
// ============================================================================

interface ThreadData {
  id: string;
  title: string;
  gameId?: string | null;
  agentId?: string | null;
  agentTypology?: string | null;
  status: string;
  messages: ChatMessageItem[];
}

export interface ChatThreadViewProps {
  /** Thread ID from URL params */
  threadId: string;
}

// ============================================================================
// Component
// ============================================================================

export function ChatThreadView({ threadId }: ChatThreadViewProps) {
  const router = useRouter();
  const { user } = useAuth();
  const isAdmin = isAdminOrAbove(user);
  const isEditor = isEditorOrAbove(user);

  // State
  const [thread, setThread] = useState<ThreadData | null>(null);

  // Phase 1 Strangler Fig (Task 7 flip) — useThreadMessages is now the sole
  // source of truth for the message list + AbortController lifecycle.
  // Plan: docs/superpowers/plans/2026-04-24-chat-thread-state-hook.md
  const {
    messages,
    replaceMessages: replaceMessagesInHook,
    appendMessage,
    patchMessageById,
    removeMessageById,
    abortCurrent,
    beginAbort,
  } = useThreadMessages();
  const [inputValue, setInputValue] = useState('');
  const [isLoading, setIsLoading] = useState(true);
  const [isSending, setIsSending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [activeTab, setActiveTab] = useState<'chat' | 'debug'>('chat');

  // Derived state for info panel
  const [game, setGame] = useState<{ id: string; title: string } | null>(null);

  // #4155: il pannello del diniego del cancello RAG, che offre la dichiarazione di possesso;
  // e l'avviso per un gioco posseduto ma senza manuale caricato.
  const [ownershipDenied, setOwnershipDenied] = useState(false);
  const [noManualNotice, setNoManualNotice] = useState(false);
  // #4168 (5g-b): la domanda fermata dalla quota del piano.
  const [tierLimit, setTierLimit] = useState<TierLimit | null>(null);
  // La domanda da rinviare la legge un ref, non la closure del callback: se l'utente manda
  // un'altra domanda mentre la dichiarazione è in volo, il nuovo invio la azzera e la
  // dichiarazione, quando arriva, non rimanda quella vecchia sopra la nuova.
  const deniedQuestionRef = useRef<string | null>(null);

  // Page viewer panel state (Task 9: Side Panel Citation Viewer)
  const [viewerState, setViewerState] = useState<{ pdfId: string; pageNumber: number } | null>(
    null
  );

  // Voice input/output
  const voicePrefs = useVoicePreferencesStore();
  const lastMessageWasVoiceRef = useRef(false);
  const handleSendRef = useRef<((content?: string) => void) | undefined>(undefined);
  // #5001: a change of intent in flight. The selector waits for it, so two choices never race on the server.
  const [isSwitchingIntent, setIsSwitchingIntent] = useState(false);
  // The thread on screen, for a change that answers after the user moved to another thread: the page does not
  // remount the view.
  const shownThreadIdRef = useRef(threadId);
  useEffect(() => {
    shownThreadIdRef.current = threadId;
  }, [threadId]);

  const {
    state: voiceState,
    interimText,
    finalText,
    startListening,
    stopListening,
    cancelListening,
    isSupported: isVoiceSupported,
  } = useVoiceInput({
    language: voicePrefs.language,
    autoSend: voicePrefs.autoSend,
    onTranscript: text => {
      if (voicePrefs.autoSend && text.trim()) {
        lastMessageWasVoiceRef.current = true;
        handleSendRef.current?.(text);
      }
    },
  });

  const {
    speak,
    stop: stopSpeaking,
    isSpeaking,
    isSupported: isTtsSupported,
    availableVoices,
  } = useVoiceOutput({
    language: voicePrefs.language,
    preferredVoiceURI: voicePrefs.voiceURI ?? undefined,
    rate: voicePrefs.rate,
    autoDetectLanguage: true,
  });

  const handleVoiceTap = useCallback(() => {
    if (voiceState === 'listening') {
      stopListening();
    } else if (voiceState === 'idle' || voiceState === 'error') {
      if (isSpeaking) stopSpeaking();
      startListening();
    }
  }, [voiceState, isSpeaking, stopListening, startListening, stopSpeaking]);

  // SSE Streaming (Issue #4364)
  // Issue #4139: `sendMessage` is no longer destructured from this hook. Its only
  // caller here was the branch that posted to /api/v1/agents/{agentId}/chat, a
  // route the backend never mounted; this surface's working path streams through
  // `qaStream` in chatClient instead. `state` is still read for rendering, so the
  // two implementations are duplicate streaming to consolidate - not a change to
  // make inside a fix whose subject is the dead URL.
  const { state: streamState } = useAgentChatStream({
    onComplete: (answer, metadata) => {
      const assistantMessage: ChatMessageItem = {
        id: `assistant-${Date.now()}`,
        role: 'assistant',
        content: answer,
        timestamp: new Date().toISOString(),
        followUpQuestions: metadata.followUpQuestions,
      };
      appendMessage(assistantMessage);
      // TTS: auto-speak response when last message was voice-initiated
      if (voicePrefs.ttsEnabled && lastMessageWasVoiceRef.current) {
        speak(answer);
        lastMessageWasVoiceRef.current = false;
      }
      setIsSending(false);
    },
    onError: errorMsg => {
      setError(errorMsg);
      setIsSending(false);
    },
  });

  // Extract citations from all assistant messages
  const allCitations = useMemo(() => collectCitations(messages), [messages]);

  // Extract last suggested questions
  const suggestedQuestions = useMemo(() => getSuggestedQuestions(messages), [messages]);

  // Auto-scroll to bottom (extracted to chat/shared/useChatScroll — Phase 0 Task 3)
  const { anchorRef: messagesEndRef } = useChatScroll<HTMLDivElement>([
    messages,
    streamState.currentAnswer,
  ]);

  // Load thread data
  // NOTE: useThreadMessages owns the unmount cleanup for the in-flight stream.
  // When threadId changes we ALSO abort synchronously at the top of the effect
  // so switching threads never leaks a partial stream onto the new thread
  // (invariant: tests/ChatThreadView.invariants.test.tsx).
  useEffect(() => {
    abortCurrent();
    // La pagina non rimonta la vista cambiando thread: gli avvisi nati da una domanda del
    // thread di prima non devono restare su questo. Quello del possesso offrirebbe la
    // dichiarazione per il gioco di QUESTO thread, che nessuno ha negato.
    deniedQuestionRef.current = null;
    setOwnershipDenied(false);
    setNoManualNotice(false);
    setTierLimit(null);
    // #4740: un caricamento superato (cambio di thread, o il doppio montaggio di StrictMode in sviluppo) non
    // deve scrivere dopo quello che l'ha sostituito. Prima non contava: nessuno spediva nulla appena
    // caricato; con la domanda di un Quick Start sì, e un caricamento tardivo cancellava bolle già a schermo.
    let cancelled = false;
    async function loadThread() {
      setIsLoading(true);
      setError(null);
      try {
        const threadData = await api.chat.getThreadById(threadId);
        if (cancelled) return;
        if (!threadData) {
          setError('Thread non trovato');
          return;
        }

        const mappedMessages: ChatMessageItem[] = (threadData.messages ?? []).map(m => ({
          id: m.backendMessageId ?? `msg-${Date.now()}-${Math.random()}`,
          role: m.role as 'user' | 'assistant',
          content: m.content,
          timestamp: m.timestamp,
        }));

        const agentId = threadData.agentId ?? null;
        const agentTypology = threadData.agentType ?? null;

        setThread({
          id: threadData.id,
          title: threadData.title ?? 'Chat',
          gameId: threadData.gameId,
          agentId,
          agentTypology,
          status: 'Active',
          messages: mappedMessages,
        });

        // Load game info if available
        let gameName: string | null = null;
        if (threadData.gameId) {
          try {
            // #4158: by id, not by scanning a list — the list is one page of the catalog.
            // #4244: a private game is not in the catalog, and `/games/{id}` answers 404 for it.
            const found = threadData.privateGameId
              ? await api.library.getPrivateGame(threadData.privateGameId)
              : await api.games.getById(threadData.gameId);
            if (found && !cancelled) {
              gameName = found.title;
              setGame({
                id: found.id,
                title: found.title,
              });
            }
          } catch {
            // Non-critical: game info not found
          }
        }
        if (cancelled) return;

        // Issue #4780: Inject welcome message when thread is new (empty) and has an agent
        if (mappedMessages.length === 0 && agentId && gameName) {
          // #5001: one welcome for every intent — the intent shapes the answer, not what the chat is for.
          const welcomeContent = buildWelcomeMessage(gameName);
          const followUps = getWelcomeFollowUpQuestions(gameName);
          const welcomeMessage: ChatMessageItem = {
            id: 'welcome-message',
            role: 'assistant',
            content: welcomeContent,
            timestamp: new Date().toISOString(),
            followUpQuestions: followUps,
          };
          replaceMessagesInHook([welcomeMessage]);
        } else {
          replaceMessagesInHook(mappedMessages);
        }
      } catch {
        if (!cancelled) setError('Errore nel caricamento della conversazione');
      } finally {
        if (!cancelled) setIsLoading(false);
      }
    }

    void loadThread();
    return () => {
      cancelled = true;
    };
  }, [threadId, replaceMessagesInHook, abortCurrent]);

  // Handle continuation — append more content to the answer that carries the token
  const handleContinue = useCallback(
    (continuationToken: string) => {
      void (async () => {
        setIsSending(true);
        // #4389: come per una domanda, l'esito della continuazione di prima non resta a schermo.
        // L'avviso del piano invece resta: una continuazione non consuma la quota né la ripristina,
        // quindi l'avviso di una domanda oltre quota è ancora vero.
        setError(null);
        const abortController = beginAbort();
        try {
          // #4389: la risposta da continuare è quella che porta il gettone, non l'ultima. «Continua»
          // compare su ogni risposta che ne ha ancora uno, e una domanda nuova non toglie quelli di
          // prima: prendendo l'ultima, il seguito finiva in coda alla risposta sbagliata e il gettone
          // tolto (anche quello rifiutato) era il suo.
          const target = messages.find(
            m => m.role === 'assistant' && m.continuationToken === continuationToken
          );
          if (!target || !thread?.gameId) return;
          let appendedContent = target.content;
          // #5231: the text the bubble shows, which is what gets saved. A line replaced by #5247 leaves the
          // bubble only with the token that follows it, so `appendedContent` alone can be ahead of the screen.
          let shown = target.content;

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
                patchMessageById(target.id, {
                  content: appendedContent,
                  continuationToken: undefined,
                });
              }
            } else if (event.type === QA_EVENT_TYPES.CONTINUATION_REPLACE) {
              // #5247: the model wrote the unfinished last line again; the tokens that follow start with it.
              // The line goes only if the bubble ends with it, so nothing already read is lost.
              appendedContent = withoutReplacedLine(appendedContent, event.data);
            } else if (event.type === QA_EVENT_TYPES.ERROR) {
              // #4389: il backend chiude la continuazione senza darla. Il motivo va dove va quello di
              // una domanda; il testo già arrivato resta nella bolla com'è.
              const data = event.data as {
                errorMessage?: string;
                errorCode?: string;
                message?: string;
              };
              if (data?.errorCode === TIER_LIMIT_EXCEEDED) {
                setTierLimit(readTierLimit(data));
              } else {
                setError(
                  qaStreamErrorMessage(data?.errorCode, data?.errorMessage ?? data?.message)
                );
              }
              if (data?.errorCode === CONTINUATION_INVALID) {
                // Il gettone non tornerà valido: «Continua» porterebbe solo allo stesso rifiuto.
                // Per gli altri codici resta, perché il gateway che rifiuta prima del primo token
                // lo lascia valido.
                patchMessageById(target.id, { continuationToken: undefined });
              }
              abortController.abort();
              return;
            }
          }
          // #5247: a continuation that ended has spent its token, even without a token of text: the server
          // holds what only repeats the line on screen. «Continua» would only be refused.
          patchMessageById(target.id, { continuationToken: undefined });
          // #5231: the thread gets the whole answer on screen, in the same message. Only a continuation that
          // ended is saved, as for the answer itself: one the server interrupted left above, and one the user
          // stopped throws out of the loop. If the thread does not take it, the text stays and the banner says so.
          if (shown !== target.content) {
            const saved = await persistContinuedAnswer(threadId, target.id, shown);
            // The page does not remount the view: a save still retrying after the user moved to another
            // thread must not put its notice there.
            if (!saved && shownThreadIdRef.current === threadId)
              setError(CONTINUATION_NOT_SAVED_MESSAGE);
          }
        } catch (err) {
          // #4388: «Continua» apre una seconda risposta sulla stessa rotta: con due già aperte il
          // backend la rifiuta con 429, e la chat dice di aspettare. #4389: ogni altro fallimento
          // della richiesta si dice anch'esso; un annullamento no.
          if (!isQaRequestCancelled(err, abortController.signal)) {
            setError(qaRequestFailureMessage(err, QA_CONTINUATION_FAILED_MESSAGE));
          }
        } finally {
          setIsSending(false);
        }
      })();
    },
    [messages, thread?.gameId, threadId, beginAbort, patchMessageById]
  );

  // QA stream path (#415): a question on the thread's game, answered via RAG QA streaming.
  // Priority: gameId check FIRST because POST /agents/{id}/chat does not exist
  // in the backend — the correct SSE endpoint is POST /agents/qa/stream which
  // takes gameId+query and internally selects the right agent/strategy.
  // #4155: `persistUserMessage` is false when resending a question after an ownership
  // declaration — that question is already in the thread.
  const runQaStream = useCallback(
    async (question: string, persistUserMessage: boolean) => {
      if (!thread?.gameId) return;

      const assistantMsgId = `assistant-${Date.now()}`;
      const assistantMessage: ChatMessageItem = {
        id: assistantMsgId,
        role: 'assistant',
        content: '',
        timestamp: new Date().toISOString(),
      };
      appendMessage(assistantMessage);

      const abortController = beginAbort();
      let finalAnswer = '';
      let citations: unknown[] = [];
      let followUpQuestions: string[] = [];
      // #4168: la versione del profilo e la lingua della risposta, salvate col messaggio
      let profileVersionId: string | null = null;
      let answerLanguage: string | null = null;

      try {
        // Save user message via REST first
        if (persistUserMessage) {
          await api.chat.addMessage(threadId, {
            content: question,
            role: 'user',
          });
        }

        // Stream AI response via QA endpoint
        for await (const event of qaStream(
          {
            gameId: thread.gameId,
            query: question,
            chatId: threadId,
            responseStyle: 'concise',
          },
          abortController.signal
        )) {
          switch (event.type) {
            case QA_EVENT_TYPES.CONTINUATION_AVAILABLE: {
              const data = event.data as ContinuationData;
              if (data.continuationToken) {
                patchMessageById(assistantMsgId, {
                  continuationToken: data.continuationToken,
                });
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
                patchMessageById(assistantMsgId, { snippets: data.citations });
              }
              break;
            }
            case 7: {
              // Token
              const token =
                typeof event.data === 'string'
                  ? event.data
                  : ((event.data as { token?: string })?.token ?? '');
              if (token) {
                finalAnswer += token;
                patchMessageById(assistantMsgId, { content: finalAnswer });
              }
              break;
            }
            case 4: {
              // Complete
              const data = event.data as {
                answer?: string;
                snippets?: unknown[];
                totalTokens?: number;
                followUpQuestions?: string[];
                profileVersionId?: string | null;
                language?: string | null;
              };
              if (data.answer) finalAnswer = data.answer;
              citations = data.snippets ?? [];
              followUpQuestions = data.followUpQuestions ?? [];
              profileVersionId = data.profileVersionId ?? null;
              answerLanguage = data.language ?? null;
              break;
            }
            case 5: {
              // Error — BE sends `{ errorMessage, errorCode }` (StreamingErrorEvent).
              // Read both names defensively. #1814.
              const data = event.data as {
                errorMessage?: string;
                errorCode?: string;
                message?: string;
              };
              if (data?.errorCode === RAG_OWNERSHIP_REQUIRED) {
                // #4155: not a failure — the RAG gate wants an ownership declaration.
                // The empty assistant bubble goes; the question stays, to be resent.
                removeMessageById(assistantMsgId);
                deniedQuestionRef.current = question;
                setOwnershipDenied(true);
              } else if (data?.errorCode === TIER_LIMIT_EXCEEDED) {
                // #4168 (5g-b): nemmeno questo è un guasto — per oggi le domande del piano sono
                // finite. La bolla vuota dell'assistente se ne va; la domanda resta nel thread.
                removeMessageById(assistantMsgId);
                setTierLimit(readTierLimit(data));
              } else {
                // #4168: i codici del gateway e della pipeline in italiano. Su un'interruzione il
                // testo parziale resta nella bolla ma non viene salvato: si esce prima di addMessage.
                setError(
                  qaStreamErrorMessage(data?.errorCode, data?.errorMessage ?? data?.message)
                );
              }
              abortController.abort();
              return;
            }
            case 0: // StateUpdate — ignore for now
            default:
              break;
          }
        }

        // Update assistant message with final data (citations + followUpQuestions)
        patchMessageById(assistantMsgId, {
          content: finalAnswer,
          citations: citations as import('@/types').Citation[],
          followUpQuestions,
        });

        // Persist assistant message to backend
        if (finalAnswer) {
          const savedId = await persistAssistantAnswer(threadId, {
            content: finalAnswer,
            profileVersionId,
            language: answerLanguage,
          });
          // #4168: la bolla prende l'id che il backend ha dato alla risposta. Il feedback parte con
          // quello: con l'id provvisorio il backend non trova la risposta da valutare.
          if (savedId) {
            patchMessageById(assistantMsgId, { id: savedId });
          }
        }

        // TTS: auto-speak response when last message was voice-initiated
        if (voicePrefs.ttsEnabled && lastMessageWasVoiceRef.current && finalAnswer) {
          speak(finalAnswer);
          lastMessageWasVoiceRef.current = false;
        }
      } catch (err) {
        if ((err as Error).name !== 'AbortError') {
          // #4388: due risposte già aperte, la terza è rifiutata con 429: la chat dice di aspettare.
          setError(qaRequestFailureMessage(err, "Errore nell'invio del messaggio"));
          // Remove optimistic assistant message on error
          removeMessageById(assistantMsgId);
        }
      } finally {
        setIsSending(false);
      }
    },
    [
      threadId,
      thread?.gameId,
      voicePrefs.ttsEnabled,
      speak,
      appendMessage,
      patchMessageById,
      removeMessageById,
      beginAbort,
    ]
  );

  // Send message - QA stream when the thread has a game, REST fallback otherwise
  const handleSendMessage = useCallback(
    async (content?: string) => {
      const messageContent = content || inputValue.trim();
      if (!messageContent || isSending) return;

      setIsSending(true);
      setInputValue('');
      setError(null);
      deniedQuestionRef.current = null;
      setOwnershipDenied(false);
      setNoManualNotice(false);
      setTierLimit(null);

      // Optimistic UI: add user message
      const userMessage: ChatMessageItem = {
        id: `user-${Date.now()}`,
        role: 'user',
        content: messageContent,
        timestamp: new Date().toISOString(),
      };
      appendMessage(userMessage);

      if (thread?.gameId) {
        await runQaStream(messageContent, true);
        return;
      }

      // Issue #4139: a branch stood here for "future per-agent chat endpoints
      // (POST /agents/{id}/chat)", kept as a fallback "for when it's implemented" —
      // so the dead route was known and left in place. It was reached only when a
      // thread had an agentId and NO gameId, and in that state it could only 404:
      // with no game there is nothing to scope retrieval by, so /agents/qa/stream
      // cannot serve it either. A thread without a game now falls through to the
      // REST fallback below, which is the honest behaviour.

      // REST fallback: no game context and no agent — just save message
      try {
        const response = await api.chat.addMessage(threadId, {
          content: messageContent,
          role: 'user',
        });

        if (response?.messages) {
          const mapped: ChatMessageItem[] = response.messages.map((m): ChatMessageItem => ({
            id: m.backendMessageId ?? `msg-${Date.now()}-${Math.random()}`,
            role: m.role as 'user' | 'assistant',
            content: m.content,
            timestamp: m.timestamp,
          }));
          replaceMessagesInHook(mapped);
        }
      } catch {
        setError("Errore nell'invio del messaggio");
        // Remove optimistic message on error
        removeMessageById(userMessage.id);
      } finally {
        setIsSending(false);
      }
    },
    [
      inputValue,
      isSending,
      threadId,
      thread?.gameId,
      runQaStream,
      replaceMessagesInHook,
      appendMessage,
      removeMessageById,
    ]
  );

  // #4155: ownership declared from the denial notice. With a manual indexed, the denied
  // question goes out again; without one there is nothing to cite, so the chat says so
  // instead of resending a question that cannot get a sourced answer.
  const handleOwnershipDeclared = useCallback(
    (result: OwnershipResult) => {
      const deniedQuestion = deniedQuestionRef.current;
      deniedQuestionRef.current = null;
      setOwnershipDenied(false);
      if (result.kbCardCount === 0) {
        setNoManualNotice(true);
        return;
      }
      if (!deniedQuestion) return;
      setIsSending(true);
      setError(null);
      void runQaStream(deniedQuestion, false);
    },
    [runQaStream]
  );

  // Keep ref in sync for voice onTranscript callback
  handleSendRef.current = handleSendMessage;

  // #4740: the question of a Quick Start, left by the start page, goes out once the thread is open.
  usePendingFirstMessage({
    threadId,
    view: 'desktop',
    ready: !isLoading && thread?.id === threadId && !!thread.gameId && thread.messages.length === 0,
    send: message => void handleSendMessage(message),
  });

  // Title change
  const handleTitleChange = useCallback(
    async (newTitle: string) => {
      try {
        await api.chat.updateThreadTitle(threadId, newTitle);
        setThread(prev => (prev ? { ...prev, title: newTitle } : prev));
      } catch {
        // Silent fail
      }
    },
    [threadId]
  );

  // Delete thread
  const handleDelete = useCallback(async () => {
    try {
      await api.chat.deleteThread(threadId);
      router.push('/chat/new');
    } catch {
      setError("Errore nell'eliminazione della conversazione");
    }
  }, [threadId, router]);

  // #5001 (ADR-098 §5): choosing an intent tells the server at once. Changing it costs nothing and keeps the
  // history, so the confirmation banner of #4465 — a leftover of the «distinct agents» model — is gone. On a failure
  // the selector stays on the stored intent, because the thread is updated only after the server accepts. One change
  // at a time, and its answer only touches the thread it was sent for.
  const handleAgentChange = useCallback(
    async (newAgent: AgentType) => {
      if (!thread || isSwitchingIntent || newAgent === intentOf(thread.agentTypology)) return;
      const switchedId = thread.id;
      setIsSwitchingIntent(true);
      setError(null);
      try {
        await api.chat.switchThreadAgent(switchedId, newAgent);
        setThread(prev => (prev?.id === switchedId ? { ...prev, agentTypology: newAgent } : prev));
      } catch {
        if (shownThreadIdRef.current === switchedId) {
          setError('Errore nel cambio del tipo di risposta');
        }
      } finally {
        setIsSwitchingIntent(false);
      }
    },
    [thread, isSwitchingIntent]
  );

  // Handle question click
  const handleQuestionClick = useCallback(
    (question: string) => {
      void handleSendMessage(question);
    },
    [handleSendMessage]
  );

  // Handle key press in input
  const handleKeyDown = useCallback(
    (e: React.KeyboardEvent) => {
      if (e.key === 'Enter' && (!e.shiftKey || e.ctrlKey || e.metaKey)) {
        e.preventDefault();
        void handleSendMessage();
      }
      if (e.key === 'Escape') {
        const target = e.target as HTMLTextAreaElement;
        if (target.value) {
          e.preventDefault();
          target.value = '';
          target.dispatchEvent(new Event('input', { bubbles: true }));
          setInputValue('');
        }
      }
    },
    [handleSendMessage, setInputValue]
  );

  // Loading state
  if (isLoading) {
    return (
      <div className="flex h-dvh items-center justify-center" data-testid="chat-loading">
        <div className="text-center">
          <div className="animate-spin rounded-full h-10 w-10 border-b-2 border-amber-500 mx-auto mb-3" />
          <p className="text-muted-foreground font-nunito text-sm">Caricamento chat...</p>
        </div>
      </div>
    );
  }

  // Error state
  if (error && !thread) {
    return (
      <div className="flex h-dvh items-center justify-center" data-testid="chat-error">
        <div className="text-center max-w-md">
          <p className="text-red-600 dark:text-red-400 mb-3">{error}</p>
          <Link href="/chat/new" className="text-amber-600 hover:text-amber-700 underline text-sm">
            Torna alla selezione
          </Link>
        </div>
      </div>
    );
  }

  return (
    <div className="flex flex-col h-dvh bg-background" data-testid="chat-thread-view">
      {/* Header */}
      <ChatThreadHeader
        title={thread?.title ?? 'Chat'}
        gameName={game?.title}
        agentName={thread?.agentTypology ? AGENT_NAMES[intentOf(thread.agentTypology)] : undefined}
        onTitleChange={handleTitleChange}
        onDelete={handleDelete}
      />

      {/* Agent Selector + Connection Status */}
      <div className="flex items-center gap-2 px-4 py-2 border-b border-border/30 bg-background/80">
        <AgentSelector
          value={intentOf(thread?.agentTypology)}
          onChange={newAgent => void handleAgentChange(newAgent)}
          disabled={isSending || streamState.isStreaming || isSwitchingIntent}
          className="flex-1"
        />
        {streamState.connectionStatus !== 'idle' && (
          <div
            role="status"
            aria-live="polite"
            className={cn(
              'inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-[10px] font-medium transition-opacity',
              streamState.connectionStatus === 'connected' &&
                'border-emerald-200 bg-emerald-50 text-emerald-700 dark:border-emerald-800 dark:bg-emerald-950 dark:text-emerald-300',
              streamState.connectionStatus === 'connecting' &&
                'border-amber-200 bg-amber-50 text-amber-700 dark:border-amber-800 dark:bg-amber-950 dark:text-amber-300',
              streamState.connectionStatus === 'reconnecting' &&
                'border-amber-200 bg-amber-50 text-amber-700 dark:border-amber-800 dark:bg-amber-950 dark:text-amber-300',
              streamState.connectionStatus === 'disconnected' &&
                'border-gray-200 bg-gray-50 text-gray-500 dark:border-gray-700 dark:bg-gray-900 dark:text-gray-400',
              streamState.connectionStatus === 'error' &&
                'border-red-200 bg-red-50 text-red-700 dark:border-red-800 dark:bg-red-950 dark:text-red-300'
            )}
          >
            {streamState.connectionStatus === 'error' ||
            streamState.connectionStatus === 'disconnected' ? (
              <WifiOff className="h-2.5 w-2.5" />
            ) : (
              <Wifi
                className={cn(
                  'h-2.5 w-2.5',
                  (streamState.connectionStatus === 'connecting' ||
                    streamState.connectionStatus === 'reconnecting') &&
                    'animate-pulse'
                )}
              />
            )}
            <span>
              {streamState.connectionStatus === 'connected' && 'Connesso'}
              {streamState.connectionStatus === 'connecting' && 'Connessione...'}
              {streamState.connectionStatus === 'reconnecting' && 'Riconnessione...'}
              {streamState.connectionStatus === 'disconnected' && 'Offline'}
              {streamState.connectionStatus === 'error' && 'Errore connessione'}
            </span>
          </div>
        )}
      </div>

      {/* Error banner */}
      {error && (
        <div
          role="alert"
          className="mx-4 mt-2 p-2 bg-red-50 dark:bg-red-500/10 text-red-700 dark:text-red-400 rounded-lg text-xs border border-red-200 dark:border-red-500/20"
        >
          {error}
        </div>
      )}

      {/* #4155: denial by the RAG gate — explain it and offer the ownership declaration */}
      {ownershipDenied && thread?.gameId && (
        <RagOwnershipRequiredNotice
          gameId={thread.gameId}
          gameName={game?.title}
          onOwnershipDeclared={handleOwnershipDeclared}
        />
      )}
      {/* #4168 (5g-b): la quota del piano — quante domande, quando riparte, dove sono i piani */}
      <TierLimitRegion limit={tierLimit} className="mx-4 mt-2" />
      {noManualNotice && (
        <div
          data-testid="rag-no-manual"
          className="mx-4 mt-2 rounded-lg border border-border bg-muted p-3 text-sm text-muted-foreground"
        >
          {`Possesso dichiarato, ma per ${game?.title ?? 'questo gioco'} non c'è ancora un manuale caricato: finché non ne viene caricato uno, le risposte non potranno citare il regolamento.`}
        </div>
      )}
      {/* Without a game there is nothing to scope retrieval by, so nothing answers (#4139): say it, instead of
          letting the user's message sit there with no reply and no error. */}
      {!thread?.gameId && (
        <div
          data-testid="chat-no-game-notice"
          role="note"
          className="mx-4 mt-2 rounded-lg border border-border bg-muted p-3 text-sm text-muted-foreground"
        >
          Questa conversazione non ha un gioco: i messaggi vengono salvati ma non ricevono risposta.
          Per fare domande sulle regole, avvia una nuova chat scegliendo un gioco.
        </div>
      )}

      {/* Split view */}
      <div className="flex flex-1 min-h-0 relative">
        {/* Chat Area (left) */}
        <div className="flex-1 flex flex-col min-w-0">
          {/* Chat / Debug tab bar (Issue #4916) */}
          <div
            role="tablist"
            aria-label="Chat panels"
            className="flex items-center gap-1 px-4 pt-2 pb-0 border-b border-border/30"
          >
            <button
              type="button"
              role="tab"
              aria-selected={activeTab === 'chat'}
              aria-controls="panel-chat"
              onClick={() => setActiveTab('chat')}
              className={cn(
                'px-3 py-1.5 text-xs font-medium rounded-t-md transition-colors',
                activeTab === 'chat'
                  ? 'bg-background border border-b-background border-border/50 text-foreground -mb-px z-10'
                  : 'text-muted-foreground hover:text-foreground'
              )}
              data-testid="tab-chat"
            >
              Chat
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={activeTab === 'debug'}
              aria-controls="panel-debug"
              onClick={() => setActiveTab('debug')}
              className={cn(
                'px-3 py-1.5 text-xs font-medium rounded-t-md transition-colors',
                activeTab === 'debug'
                  ? 'bg-background border border-b-background border-border/50 text-foreground -mb-px z-10'
                  : 'text-muted-foreground hover:text-foreground'
              )}
              data-testid="tab-debug"
            >
              Debug
              {streamState.debugSteps.length > 0 && (
                <span className="ml-1 text-[10px] bg-amber-500/20 text-amber-700 dark:text-amber-400 px-1 rounded">
                  {streamState.debugSteps.length}
                </span>
              )}
            </button>
          </div>

          {/* Debug panel (Issue #4916) */}
          {activeTab === 'debug' && (
            <div
              id="panel-debug"
              role="tabpanel"
              className="flex-1 overflow-y-auto px-4 py-4 space-y-3"
              data-testid="debug-panel"
            >
              {streamState.debugSteps.length === 0 ? (
                <div className="flex items-center justify-center h-32">
                  <p className="text-sm text-muted-foreground font-nunito">
                    Invia un messaggio per visualizzare il debug del pipeline RAG.
                  </p>
                </div>
              ) : (
                <>
                  <DebugSummaryBar steps={streamState.debugSteps} />
                  <div className="space-y-2">
                    {streamState.debugSteps.map((step, i) => (
                      <DebugStepCard
                        key={`${step.type}-${i}`}
                        step={step}
                        index={i}
                        showSystemPrompt={isAdmin}
                      />
                    ))}
                  </div>
                </>
              )}
            </div>
          )}

          {/* Messages (only when chat tab is active) */}
          {activeTab === 'chat' && (
            <div
              id="panel-chat"
              role="tabpanel"
              className="flex-1 overflow-y-auto px-4 py-4 space-y-4"
              data-testid="messages-area"
            >
              <ChatMessageList
                messages={messages}
                streamState={streamState}
                isEditor={isEditor}
                isAdmin={isAdmin}
                gameTitle={game?.title}
                gameId={thread?.gameId}
                threadId={threadId}
                isTtsSupported={isTtsSupported}
                ttsEnabled={voicePrefs.ttsEnabled}
                isSpeaking={isSpeaking}
                onSpeak={speak}
                onStopSpeaking={stopSpeaking}
                onContinue={handleContinue}
                isSending={isSending}
                messagesEndRef={messagesEndRef}
              />
            </div>
          )}

          {/* Voice transcript overlay */}
          {voiceState !== 'idle' && (
            <VoiceTranscriptOverlay
              interimText={interimText}
              finalText={finalText}
              state={voiceState}
              onEdit={text => setInputValue(text)}
              onSend={() => {
                lastMessageWasVoiceRef.current = true;
                handleSendMessage(finalText);
              }}
              onCancel={cancelListening}
              autoSend={voicePrefs.autoSend}
            />
          )}

          {/* Input */}
          <ChatInputArea
            inputValue={inputValue}
            onInputChange={setInputValue}
            onSend={() => void handleSendMessage()}
            onKeyDown={handleKeyDown}
            isSending={isSending}
            isStreaming={streamState.isStreaming}
            voiceState={voiceState}
            onVoiceTap={handleVoiceTap}
            isVoiceSupported={isVoiceSupported}
            voicePrefs={voicePrefs}
            availableVoices={availableVoices}
          />
        </div>

        {/* Issue #4138: an Agent Settings Drawer stood here. It wrote model/temperature onto the
            system agent, i.e. for every user; configuring the agent is admin-only (ADR-094). */}

        {/* Page Viewer Panel (right side, conditionally shown) */}
        {viewerState && (
          <PageViewerPanel
            pdfId={viewerState.pdfId}
            pageNumber={viewerState.pageNumber}
            isOpen={!!viewerState}
            onClose={() => setViewerState(null)}
          />
        )}

        {/* Info Panel (right) - Hidden on mobile */}
        <ChatInfoPanel
          game={game}
          citations={allCitations}
          suggestedQuestions={suggestedQuestions}
          onQuestionClick={handleQuestionClick}
          agent={
            thread?.agentTypology
              ? {
                  name: AGENT_NAMES[intentOf(thread.agentTypology)],
                  typology: intentOf(thread.agentTypology),
                }
              : undefined
          }
        />
      </div>
    </div>
  );
}
