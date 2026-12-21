/**
 * useGameQuestions — «Le tue domande» della pagina del gioco (#5315, tappa 2 di #5297): le ultime tre domande fatte
 * dall'utente sul gioco, dalla più recente, ciascuna con il suo thread e l'istante in cui è stata fatta.
 *
 * Le ultime domande, non la prima domanda di ogni thread: la chat del gioco riapre l'ultimo thread dell'utente
 * (`useGameChatThread`), quindi i thread di un gioco sono quasi sempre uno solo, e la sua prima domanda è la più
 * vecchia mai fatta. Le domande si cercano fra tutti i thread del gioco.
 *
 * `GET /api/v1/chat-threads?gameId=` (`api.chat.getThreadsByGame`) vale per i giochi del catalogo e per quelli
 * privati, e porta già i messaggi di ogni thread: nessuna richiesta per thread. I thread dell'assistente in partita
 * hanno `gameId` null e non ci sono. Un messaggio cancellato resta nel thread con `isDeleted` vero, e non è una domanda
 * da mostrare.
 *
 * Il costo noto: per mostrare tre domande la risposta porta il testo intero di ogni messaggio, citazioni comprese, di
 * fino a 50 thread (`GetChatThreadsByGameQuery.Take`), e la pagina la rilegge a ogni apertura. La rotta non espone
 * `take`. Se pesa, serve un riepilogo dal server con le ultime domande dell'utente.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';

/** Una domanda dell'utente sul gioco, come la mostra la pagina. */
export interface GameQuestion {
  /** Il thread della domanda, per riaprire la conversazione. */
  readonly threadId: string;
  /** Il testo della domanda, senza spazi ai bordi. */
  readonly question: string;
  /** Quando è stata fatta: l'istante del messaggio, come lo scrive il server. */
  readonly askedAt: string;
}

/** Quante domande mostra la pagina. */
export const GAME_QUESTIONS_LIMIT = 3;

/** La radice delle chiavi dei thread di un gioco: prefisso di quella di ogni gioco, per invalidarle tutte insieme. */
export const gameChatThreadsKeyRoot = ['game-chat-threads'] as const;

/** La chiave dei thread di un gioco: «Le tue domande» e la riapertura della chat (`useGameChatThread`) leggono la stessa richiesta, una cache. */
export const gameChatThreadsKey = (gameId: string) => [...gameChatThreadsKeyRoot, gameId] as const;

interface AskedQuestion extends GameQuestion {
  readonly instant: number;
  /** La posizione nel thread: a parità d'istante, la domanda che viene dopo è la più recente. */
  readonly position: number;
}

function questionsOf(thread: ChatThreadDto): AskedQuestion[] {
  return thread.messages.flatMap((message, position) => {
    if (message.role !== 'user' || message.isDeleted) return [];
    const question = message.content.trim();
    if (!question) return [];
    return [
      {
        threadId: thread.id,
        question,
        askedAt: message.timestamp,
        instant: new Date(message.timestamp).getTime(),
        position,
      },
    ];
  });
}

/** Dai thread del gioco alle domande della pagina: le ultime fatte dall'utente, in tutti i thread. */
export function toGameQuestions(threads: readonly ChatThreadDto[]): GameQuestion[] {
  return (
    threads
      .flatMap(questionsOf)
      // As instants: the server may write an offset, and strings with different offsets do not sort by time.
      .sort((a, b) => b.instant - a.instant || b.position - a.position)
      .slice(0, GAME_QUESTIONS_LIMIT)
      .map(({ threadId, question, askedAt }) => ({ threadId, question, askedAt }))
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
    // The chat of the game reads this same key (`useGameChatThread`) and invalidates it after each answer. It is still
    // read again at every opening: a question asked where this cache is not invalidated (another tab, another device)
    // must show when the game page opens again.
    staleTime: 0,
    refetchOnMount: true,
  });
}
