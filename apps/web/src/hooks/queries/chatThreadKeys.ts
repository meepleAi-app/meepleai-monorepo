/**
 * Le chiavi della cache delle conversazioni (#5367, tappa 3 di #5297, K5).
 *
 * Stanno in un modulo a sé perché le leggono la chat (il thread aperto), l'elenco «Le tue conversazioni» e le due
 * mutazioni di rinomina e cancellazione, che a ogni scrittura devono dire la stessa cosa a tutti. «Le tue domande»
 * della pagina del gioco ha la sua, `gameChatThreadsKey` (`useGameQuestions.ts`).
 */

/** Un thread, per id. */
export const chatThreadKeys = {
  all: ['chat-threads'] as const,
  detail: (threadId: string) => ['chat-threads', 'detail', threadId] as const,
};

/** «Le tue conversazioni»: l'elenco dei thread dell'utente, di tutti i giochi. */
export const conversationsKeys = {
  all: ['chat-conversations'] as const,
  list: () => ['chat-conversations', 'list'] as const,
};
