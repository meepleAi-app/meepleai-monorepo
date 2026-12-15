/**
 * Lo stile delle risposte di una conversazione (#5367, tappa 3 di #5297, compito C11, D4 e D14).
 *
 * Il thread nasce al primo invio con lo stile scelto (D4); dopo, lo stile si cambia con la PATCH dell'intento. Il server
 * risponde col thread aggiornato: il dettaglio si scrive subito, e «Le tue domande» del gioco e «Le tue conversazioni»
 * si rileggono quando qualcuno le mostra. Il `QueryClient` è quello dell'app (`makeQueryClient`).
 */

import type { ReactNode } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { chatThreadKeys, conversationsKeys } from '../chatThreadKeys';
import { gameChatThreadsKey } from '../useGameQuestions';
import { useSwitchChatThreadStyle } from '../useSwitchChatThreadStyle';

const switchThreadAgent = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { chat: { switchThreadAgent } } }));

const THREAD: ChatThreadDto = {
  id: 't1',
  gameId: 'g1',
  privateGameId: null,
  agentId: null,
  agentType: 'auto',
  title: null,
  createdAt: '2026-12-14T10:00:00Z',
  lastMessageAt: '2026-12-14T10:05:00Z',
  messageCount: 0,
  messages: [],
};

function setup() {
  const queryClient = makeQueryClient();
  queryClient.setQueryData(chatThreadKeys.detail('t1'), THREAD);
  queryClient.setQueryData(gameChatThreadsKey('g1'), [THREAD]);
  queryClient.setQueryData(gameChatThreadsKey('un-altro-gioco'), []);
  queryClient.setQueryData(conversationsKeys.list(), { items: [] });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  const invalidated = (key: readonly unknown[]) => queryClient.getQueryState(key)?.isInvalidated;
  return { queryClient, wrapper, invalidated };
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('useSwitchChatThreadStyle', () => {
  it('lo stile manda il PATCH dell’intento, aggiorna il dettaglio, invalida «Le tue domande» e l’elenco', async () => {
    switchThreadAgent.mockResolvedValue({ ...THREAD, agentType: 'secca' });
    const { queryClient, wrapper, invalidated } = setup();
    const { result } = renderHook(() => useSwitchChatThreadStyle(), { wrapper });

    await result.current.mutateAsync({ threadId: 't1', gameId: 'g1', intent: 'secca' });

    expect(switchThreadAgent).toHaveBeenCalledTimes(1);
    expect(switchThreadAgent).toHaveBeenCalledWith('t1', 'secca');
    expect(queryClient.getQueryData<ChatThreadDto>(chatThreadKeys.detail('t1'))?.agentType).toBe(
      'secca'
    );
    expect(invalidated(gameChatThreadsKey('g1'))).toBe(true);
    expect(invalidated(conversationsKeys.list())).toBe(true);
    // Lo stile è di un thread di questo gioco: le domande degli altri giochi non cambiano.
    expect(invalidated(gameChatThreadsKey('un-altro-gioco'))).toBe(false);
  });

  it('PATCH rifiutata: il dettaglio non cambia e niente si invalida', async () => {
    switchThreadAgent.mockRejectedValue(new Error('boom'));
    const { queryClient, wrapper, invalidated } = setup();
    const { result } = renderHook(() => useSwitchChatThreadStyle(), { wrapper });

    await expect(
      result.current.mutateAsync({ threadId: 't1', gameId: 'g1', intent: 'tutor' })
    ).rejects.toThrow('boom');

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(queryClient.getQueryData<ChatThreadDto>(chatThreadKeys.detail('t1'))?.agentType).toBe(
      'auto'
    );
    expect(invalidated(gameChatThreadsKey('g1'))).toBe(false);
    expect(invalidated(conversationsKeys.list())).toBe(false);
  });
});
