/**
 * useMyConversations — l'elenco di «Le tue conversazioni» (#5367, tappa 3 di #5297, compito D3, D9).
 *
 * I thread dell'utente con il loro gioco, dal più recente (`GET /api/v1/chat-threads/conversations`), sotto la chiave
 * che rinomina e cancellazione (C2) invalidano: `conversationsKeys.list()`.
 *
 * L'elenco si rilegge a ogni apertura (`staleTime: 0`, `refetchOnMount: true`, come le letture della chat in C11). Il
 * default dell'app non rilegge al montaggio una lettura già in cache, e un elenco invalidato mentre nessuno lo mostrava
 * resterebbe vecchio al ritorno sulla pagina; in più una domanda fatta nella chat del gioco non passa da questa cache.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { ConversationList } from '@/lib/api/schemas/chat-conversations.schemas';

import { conversationsKeys } from './chatThreadKeys';

export function useMyConversations(): UseQueryResult<ConversationList, Error> {
  return useQuery<ConversationList, Error>({
    queryKey: conversationsKeys.list(),
    queryFn: () => api.chat.getMyConversations(),
    staleTime: 0,
    refetchOnMount: true,
  });
}
