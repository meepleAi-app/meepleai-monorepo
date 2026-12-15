/**
 * useSwitchChatThreadStyle — lo stile delle risposte di una conversazione (#5367, tappa 3 di #5297, compito C11, D14).
 *
 * Il thread nasce al primo invio con lo stile scelto (D4); dopo, lo stile si cambia con la PATCH dell'intento
 * (`PATCH /chat-threads/{id}/agent`), che risponde col thread aggiornato. Il dettaglio si scrive subito; «Le tue domande»
 * del gioco (la stessa lista da cui la chat riapre l'ultimo thread) e «Le tue conversazioni» si rileggono quando
 * qualcuno le mostra.
 */

import { useMutation, useQueryClient, type UseMutationResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';
import type { AnswerIntent } from '@/lib/chat/answer-intent';

import { chatThreadKeys, conversationsKeys } from './chatThreadKeys';
import { gameChatThreadsKey } from './useGameQuestions';

export interface SwitchChatThreadStyleInput {
  readonly threadId: string;
  /** Il gioco del thread: si rilegge solo la sua lista. */
  readonly gameId: string;
  readonly intent: AnswerIntent;
}

export function useSwitchChatThreadStyle(): UseMutationResult<
  ChatThreadDto,
  Error,
  SwitchChatThreadStyleInput
> {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ threadId, intent }: SwitchChatThreadStyleInput) =>
      api.chat.switchThreadAgent(threadId, intent),
    onSuccess: (thread, { threadId, gameId }) => {
      queryClient.setQueryData(chatThreadKeys.detail(threadId), thread);
      void queryClient.invalidateQueries({ queryKey: gameChatThreadsKey(gameId) });
      void queryClient.invalidateQueries({ queryKey: conversationsKeys.all });
    },
  });
}
