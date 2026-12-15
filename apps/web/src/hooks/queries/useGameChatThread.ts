/**
 * useGameChatThread — il thread che la chat del gioco mostra all'apertura (#5367, tappa 3 di #5297, compito C11, D4).
 *
 * Quale thread lo dice l'indirizzo (`ThreadSelection`, C1):
 * - senza parametri, l'ultimo thread del gioco con messaggi visibili, dalla lista per gioco
 *   (`GET /chat-threads?gameId=`, la stessa cache di «Le tue domande» della pagina del gioco). Un thread vuoto, o coi
 *   soli messaggi cancellati, si salta: un primo invio finito in errore, in quota o con «Ferma» lo lascia nel database;
 * - `?thread=`, quel thread (`GET /chat-threads/{id}`), se è di questo gioco. Un thread di un altro gioco, che non c'è
 *   più (404) o di un altro utente (403) è `missing`: non si ritenta, e la pagina torna all'ultimo;
 * - `?new=1`, nessuno, e nessuna richiesta.
 *
 * Il thread nasce al primo invio (D4): qui non se ne crea mai uno. Le letture valgono a ogni apertura (`staleTime: 0`),
 * come «Le tue domande»: una domanda fatta altrove deve esserci. Con la cache calda, finché quella lettura non finisce
 * il thread è la copia in cache, e `isSettled` lo dice.
 */

import { useCallback } from 'react';

import { useQuery } from '@tanstack/react-query';

import { visibleMessages } from '@/components/features/game-chat/thread-view';
import { api } from '@/lib/api';
import { ForbiddenError, isNotFoundError } from '@/lib/api/core/errors';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';
import type { ThreadSelection } from '@/lib/chat/game-chat-href';

import { chatThreadKeys } from './chatThreadKeys';
import { gameChatThreadsKey } from './useGameQuestions';

export interface UseGameChatThreadResult {
  /** Il thread da mostrare; `null`: una conversazione nuova, o il thread non c'è ancora. */
  readonly thread: ChatThreadDto | null;
  /**
   * La lettura non ha ancora risposto e non c'è una copia da mostrare. Anche in pausa senza rete: allora la lettura non
   * è in corso (`isLoading` di React Query è falso), ma il thread nullo non è una conversazione nuova.
   */
  readonly isLoading: boolean;
  /** La lettura è fallita e non c'è niente da mostrare: non un 404 né un 403, che sono `missing`. */
  readonly isError: boolean;
  /** Il thread di `?thread=` è di un altro gioco, non c'è più (404) o è di un altro utente (403). */
  readonly missing: boolean;
  /** Rilegge il thread; con una conversazione nuova non fa niente. */
  readonly retry: () => void;
  /**
   * La lettura partita all'apertura è finita, con una risposta o con un errore: `thread` è ciò che il server ha detto da
   * quando la chat è aperta. Prima, a cache calda, `thread` è la copia in cache (per l'ultima, quella della pagina del
   * gioco), che può non avere una domanda fatta altrove. Una conversazione nuova non legge niente: vero.
   */
  readonly isSettled: boolean;
}

/** Da quando un thread è fermo: l'ultimo messaggio, o la creazione se il server non ne scrive uno. */
function lastActivity(thread: ChatThreadDto): number {
  return new Date(thread.lastMessageAt ?? thread.createdAt).getTime();
}

/**
 * Il thread più recente che ha almeno un messaggio visibile; `null` se nessuno ne ha. Gli istanti si confrontano come
 * numeri: il server può scrivere un offset, e stringhe con offset diversi non si ordinano per tempo. A parità vince il
 * primo, nell'ordine del server.
 */
export function latestThreadWithMessages(threads: readonly ChatThreadDto[]): ChatThreadDto | null {
  let latest: ChatThreadDto | null = null;
  for (const thread of threads) {
    if (visibleMessages(thread).length === 0) continue;
    if (latest === null || lastActivity(thread) > lastActivity(latest)) latest = thread;
  }
  return latest;
}

/**
 * La lettura partita da quando il componente è montato è finita. Si chiede all'osservatore, non alla cache: al primo
 * render la lettura non è ancora partita (parte quando l'osservatore si iscrive), ma il suo risultato dice già
 * `isFetching`, e `isFetchedAfterMount` resta falso finché non arriva una risposta o un errore.
 */
function settledSinceMount(query: { isFetchedAfterMount: boolean; isFetching: boolean }): boolean {
  return query.isFetchedAfterMount && !query.isFetching;
}

/**
 * Un 404 o un 403: la risposta dice che quel thread non è da leggere (non c'è più, o è di un altro utente), e un nuovo
 * tentativo non la cambia.
 */
export function isMissingThreadError(error: unknown): boolean {
  return isNotFoundError(error) || error instanceof ForbiddenError;
}

/**
 * Legge un thread per id. La usano la chat e il rimando di `/chat/[threadId]`, sulla stessa chiave
 * (`chatThreadKeys.detail`): arrivata nella chat, la conversazione c'è già.
 */
export async function readChatThread(threadId: string): Promise<ChatThreadDto> {
  const thread = await api.chat.getThreadById(threadId);
  // The client answers null only on a 401: that is not a new conversation, and «loading» would never end.
  if (!thread) throw new Error('Chat thread unavailable (401)');
  return thread;
}

/** A 404 or a 403 is an answer and is not asked again; a fault (a 500) is asked once more. */
export function retryChatThreadRead(failureCount: number, error: unknown): boolean {
  return !isMissingThreadError(error) && failureCount < 1;
}

/**
 * @param gameId - L'id del gioco della chat, del catalogo o privato.
 * @param selection - Quale conversazione aprire, dall'indirizzo.
 */
export function useGameChatThread(
  gameId: string,
  selection: ThreadSelection
): UseGameChatThreadResult {
  const threadId = selection.kind === 'thread' ? selection.id : null;

  const latest = useQuery<ChatThreadDto[], Error, ChatThreadDto | null>({
    queryKey: gameChatThreadsKey(gameId),
    queryFn: () => api.chat.getThreadsByGame(gameId),
    enabled: selection.kind === 'latest',
    select: latestThreadWithMessages,
    staleTime: 0,
    refetchOnMount: true,
  });

  const byId = useQuery<ChatThreadDto, Error>({
    queryKey: chatThreadKeys.detail(threadId ?? ''),
    queryFn: () => readChatThread(threadId ?? ''),
    enabled: threadId !== null,
    staleTime: 0,
    refetchOnMount: true,
    retry: retryChatThreadRead,
  });

  const { refetch: refetchLatest } = latest;
  const { refetch: refetchById } = byId;
  // Letti a ogni render, per tutte e due le letture: l'osservatore fa rifare il render solo per le proprietà lette.
  const latestSettled = settledSinceMount(latest);
  const byIdSettled = settledSinceMount(byId);
  const retry = useCallback(() => {
    if (selection.kind === 'latest') void refetchLatest();
    if (selection.kind === 'thread') void refetchById();
  }, [selection.kind, refetchLatest, refetchById]);

  if (selection.kind === 'new') {
    return {
      thread: null,
      isLoading: false,
      isError: false,
      missing: false,
      retry,
      isSettled: true,
    };
  }

  if (selection.kind === 'latest') {
    return {
      thread: latest.data ?? null,
      isLoading: latest.isPending,
      // A re-read that fails keeps what was read: the conversation stays on screen.
      isError: latest.isError && latest.data === undefined,
      missing: false,
      retry,
      isSettled: latestSettled,
    };
  }

  // The 404 and the 403 first: after a read that succeeded, they say the thread is gone, and it is not shown any more.
  const otherGame = byId.data !== undefined && byId.data.gameId !== gameId;
  if (isMissingThreadError(byId.error) || otherGame) {
    return {
      thread: null,
      isLoading: false,
      isError: false,
      missing: true,
      retry,
      isSettled: byIdSettled,
    };
  }
  return {
    thread: byId.data ?? null,
    isLoading: byId.isPending,
    isError: byId.isError && byId.data === undefined,
    missing: false,
    retry,
    isSettled: byIdSettled,
  };
}
