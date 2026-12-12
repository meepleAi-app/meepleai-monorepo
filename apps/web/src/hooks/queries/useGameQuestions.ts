/**
 * useGameQuestions — «Le tue domande» della pagina del gioco (#5315, tappa 2 di #5297): le ultime tre conversazioni
 * dell'utente sul gioco, ciascuna con la sua prima domanda e la data dell'ultimo messaggio.
 *
 * `GET /api/v1/chat-threads?gameId=` (`api.chat.getThreadsByGame`) vale per i giochi del catalogo e per quelli
 * privati, e porta già i messaggi di ogni thread: nessuna richiesta per thread. I thread dell'assistente in partita
 * hanno `gameId` null e non ci sono.
 *
 * Il costo noto: per mostrare tre domande la risposta porta il testo intero di ogni messaggio, citazioni comprese, di
 * fino a 50 thread (`GetChatThreadsByGameQuery.Take`), e la pagina la rilegge a ogni apertura. La rotta non espone
 * `take`, e `take=3` non basterebbe comunque: un thread senza una domanda dell'utente lascia il posto al successivo.
 * Se pesa, serve un riepilogo dal server con la prima domanda di ogni thread.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';

/** Una conversazione sul gioco come la mostra la pagina. */
export interface GameQuestion {
  readonly threadId: string;
  /** La prima domanda dell'utente nel thread. */
  readonly question: string;
  /** L'ultimo messaggio del thread (la creazione, se il server non lo dice). */
  readonly lastMessageAt: string;
}

/** Quante conversazioni mostra la pagina. */
export const GAME_QUESTIONS_LIMIT = 3;

/** La stessa chiave del pannello delle conversazioni del gioco (`ChatDrawerSheet`): stessa richiesta, una cache. */
export const gameChatThreadsKey = (gameId: string) => ['game-chat-threads', gameId] as const;

function firstQuestion(thread: ChatThreadDto): string | null {
  for (const message of thread.messages) {
    if (message.role !== 'user') continue;
    const question = message.content.trim();
    if (question) return question;
  }
  return null;
}

/** Dai thread del gioco alle domande della pagina: senza una domanda dell'utente un thread non c'è. */
export function toGameQuestions(threads: readonly ChatThreadDto[]): GameQuestion[] {
  return (
    threads
      .map(thread => ({
        threadId: thread.id,
        question: firstQuestion(thread),
        lastMessageAt: thread.lastMessageAt ?? thread.createdAt,
      }))
      .filter((entry): entry is GameQuestion => entry.question !== null)
      // As instants: the server may write an offset, and strings with different offsets do not sort by time.
      .sort((a, b) => new Date(b.lastMessageAt).getTime() - new Date(a.lastMessageAt).getTime())
      .slice(0, GAME_QUESTIONS_LIMIT)
  );
}

/**
 * @param gameId - L'id del gioco, del catalogo o privato; `null` o vuoto: nessuna lettura.
 */
export function useGameQuestions(
  gameId: string | null | undefined
): UseQueryResult<GameQuestion[], Error> {
  return useQuery<ChatThreadDto[], Error, GameQuestion[]>({
    queryKey: gameChatThreadsKey(gameId ?? ''),
    queryFn: () => api.chat.getThreadsByGame(gameId ?? ''),
    enabled: !!gameId,
    select: toGameQuestions,
    // The chat page does not go through this cache: a question asked there must show when the game page opens again.
    staleTime: 0,
    refetchOnMount: true,
  });
}
