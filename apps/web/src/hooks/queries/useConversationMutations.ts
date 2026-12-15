/**
 * Rinomina e cancella una conversazione (#5367, tappa 3 di #5297, compito C2).
 *
 * Le usano la chat (il menu della testata) e l'elenco «Le tue conversazioni»: la stessa scrittura, la stessa cache.
 * Dopo una scrittura riuscita tutti e tre i punti che mostrano il thread devono dire la stessa cosa: il dettaglio del
 * thread, l'elenco delle conversazioni e «Le tue domande» della pagina del gioco. Il dettaglio si scrive o si toglie
 * subito (la rinomina ne cambia solo il titolo); i due elenchi si invalidano e si rileggono quando qualcuno li mostra.
 */

import {
  useMutation,
  useQueryClient,
  type QueryClient,
  type UseMutationResult,
} from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';

import { chatThreadKeys, conversationsKeys } from './chatThreadKeys';
import { gameChatThreadsKeyRoot } from './useGameQuestions';

/** Il tetto del titolo, lo stesso del server (`UpdateChatThreadTitleCommandValidator`): oltre, la PATCH dà 422. */
const MAX_TITLE_LENGTH = 200;

/** Le unità UTF-16 di una coppia surrogata: la prima apre l'emoji, la seconda la chiude. */
const isHighSurrogate = (code: number): boolean => code >= 0xd800 && code <= 0xdbff;

/**
 * Il titolo che «Salva» manda al server.
 *
 * Il titolo scritto, senza spazi ai bordi; se il campo è vuoto, la prima domanda («Senza un titolo, vale la prima
 * domanda»). Al più 200 caratteri, senza spezzare una coppia surrogata: mezza emoji non è testo, e il server la
 * rifiuterebbe.
 *
 * @returns `''` solo se il campo e la prima domanda sono entrambi vuoti: la PATCH non parte mai con un titolo vuoto
 *   (il server dà 400), quindi con `''` «Salva» resta spento.
 */
export function titleToSave(input: string, firstQuestion: string | null): string {
  const wanted = input.trim() || firstQuestion?.trim() || '';
  if (wanted.length <= MAX_TITLE_LENGTH) return wanted;
  const cut = isHighSurrogate(wanted.charCodeAt(MAX_TITLE_LENGTH - 1))
    ? MAX_TITLE_LENGTH - 1
    : MAX_TITLE_LENGTH;
  return wanted.slice(0, cut).trimEnd();
}

export interface RenameConversationInput {
  readonly threadId: string;
  /** Ciò che c'è nel campo, com'è: lo ripulisce `titleToSave`. */
  readonly title: string;
  /** La prima domanda del thread, per un campo vuoto; `null` se non ce n'è. */
  readonly firstQuestion: string | null;
}

export interface DeleteConversationInput {
  readonly threadId: string;
}

/** Dice a «Le tue conversazioni» e a «Le tue domande» di ogni gioco che i thread sono cambiati. */
function invalidateConversationLists(queryClient: QueryClient): void {
  void queryClient.invalidateQueries({ queryKey: conversationsKeys.all });
  void queryClient.invalidateQueries({ queryKey: gameChatThreadsKeyRoot });
}

export function useRenameConversation(): UseMutationResult<
  ChatThreadDto,
  Error,
  RenameConversationInput
> {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ threadId, title, firstQuestion }: RenameConversationInput) => {
      const toSave = titleToSave(title, firstQuestion);
      // The server answers 400 to an empty title: the request is not worth sending.
      if (!toSave) return Promise.reject(new Error('A conversation title cannot be empty'));
      return api.chat.updateThreadTitle(threadId, toSave);
    },
    onSuccess: (thread, { threadId }) => {
      // Only the title: the rename changes nothing else, and a field the answer leaves out (the style, before #5367)
      // must not overwrite the one read with the thread.
      queryClient.setQueryData<ChatThreadDto>(chatThreadKeys.detail(threadId), cached =>
        cached ? { ...cached, title: thread.title } : thread
      );
      invalidateConversationLists(queryClient);
    },
  });
}

export function useDeleteConversation(): UseMutationResult<void, Error, DeleteConversationInput> {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ threadId }: DeleteConversationInput) => api.chat.deleteThread(threadId),
    onSuccess: (_result, { threadId }) => {
      queryClient.removeQueries({ queryKey: chatThreadKeys.detail(threadId) });
      invalidateConversationLists(queryClient);
    },
  });
}
