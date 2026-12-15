/**
 * Rinomina e cancella una conversazione (#5367, tappa 3 di #5297, compito C2).
 *
 * Le due mutazioni sono di chi mostra una conversazione: la chat e l'elenco. Dopo la scrittura la cache dice la stessa
 * cosa a tutti e due: il dettaglio del thread, l'elenco «Le tue conversazioni» e «Le tue domande» della pagina del
 * gioco. Il `QueryClient` è quello dell'app (`makeQueryClient`): con un client nudo i default di produzione non si
 * vedono.
 */

import type { ReactNode } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { ChatThreadDto } from '@/lib/api/schemas/chat.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { chatThreadKeys, conversationsKeys } from '../chatThreadKeys';
import {
  titleToSave,
  useDeleteConversation,
  useRenameConversation,
} from '../useConversationMutations';
import { gameChatThreadsKey } from '../useGameQuestions';

const updateThreadTitle = vi.hoisted(() => vi.fn());
const deleteThread = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { chat: { updateThreadTitle, deleteThread } } }));

const THREAD: ChatThreadDto = {
  id: 't1',
  gameId: 'g1',
  privateGameId: null,
  agentId: null,
  agentType: 'qa',
  title: 'Il faro',
  createdAt: '2026-12-14T10:00:00Z',
  lastMessageAt: '2026-12-14T10:05:00Z',
  messageCount: 0,
  messages: [],
};

function setup() {
  const queryClient = makeQueryClient();
  const invalidate = vi.spyOn(queryClient, 'invalidateQueries');
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  return { queryClient, invalidate, wrapper };
}

describe('titleToSave', () => {
  it('il titolo scritto, senza spazi ai bordi', () => {
    expect(titleToSave('  Il faro  ', 'q')).toBe('Il faro');
  });

  it('campo vuoto: vale la prima domanda, senza spazi ai bordi', () => {
    expect(titleToSave('   ', ' Quante carte? ')).toBe('Quante carte?');
    expect(titleToSave('', 'Quante carte?')).toBe('Quante carte?');
  });

  it('il titolo scritto vince sulla prima domanda', () => {
    expect(titleToSave('Il faro', 'Quante carte?')).toBe('Il faro');
  });

  it('al più 200 caratteri, il tetto del server: il titolo e la prima domanda', () => {
    expect(titleToSave('x'.repeat(250), 'q')).toHaveLength(200);
    expect(titleToSave('', 'y'.repeat(250))).toBe('y'.repeat(200));
  });

  it('il taglio non spezza una coppia surrogata e non lascia uno spazio in coda', () => {
    // 199 caratteri e poi un'emoji (due unità): tagliare a 200 ne terrebbe la metà, che non è testo.
    expect(titleToSave('a'.repeat(199) + '😀', 'q')).toBe('a'.repeat(199));
    expect(titleToSave('a'.repeat(199) + ' b', 'q')).toBe('a'.repeat(199));
  });

  it("'' solo se il titolo e la prima domanda sono vuoti", () => {
    expect(titleToSave('  ', null)).toBe('');
    expect(titleToSave('', '   ')).toBe('');
  });
});

describe('useRenameConversation', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    updateThreadTitle.mockResolvedValue(THREAD);
  });

  it('rinomina: PATCH col titolo da salvare, il dettaglio in cache, poi invalida elenco e «Le tue domande»', async () => {
    const { queryClient, invalidate, wrapper } = setup();
    const { result } = renderHook(() => useRenameConversation(), { wrapper });

    await result.current.mutateAsync({ threadId: 't1', title: '  Il faro ', firstQuestion: 'q' });

    expect(updateThreadTitle).toHaveBeenCalledTimes(1);
    expect(updateThreadTitle).toHaveBeenCalledWith('t1', 'Il faro');
    expect(queryClient.getQueryData<ChatThreadDto>(chatThreadKeys.detail('t1'))?.title).toBe(
      'Il faro'
    );
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['chat-conversations'] });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['game-chat-threads'] });
  });

  // La rinomina cambia il titolo e nient'altro: lo stile, i messaggi e il resto del dettaglio in cache restano quelli
  // letti. Una risposta della PATCH che non porta lo stile (il server prima di #5367) non lo riporta ad Auto.
  it('rinomina: nel dettaglio in cache cambia solo il titolo', async () => {
    const { queryClient, wrapper } = setup();
    const cached: ChatThreadDto = {
      ...THREAD,
      title: 'Vecchio',
      agentType: 'tutor',
      messageCount: 2,
      messages: [
        { role: 'user', content: 'Quante carte?', timestamp: '2026-12-14T10:00:00Z' },
        { role: 'assistant', content: 'Cinque.', timestamp: '2026-12-14T10:05:00Z' },
      ],
    };
    queryClient.setQueryData(chatThreadKeys.detail('t1'), cached);
    updateThreadTitle.mockResolvedValue({ ...THREAD, title: 'Il faro', agentType: null });
    const { result } = renderHook(() => useRenameConversation(), { wrapper });

    await result.current.mutateAsync({ threadId: 't1', title: 'Il faro', firstQuestion: null });

    expect(queryClient.getQueryData(chatThreadKeys.detail('t1'))).toEqual({
      ...cached,
      title: 'Il faro',
    });
  });

  it('le due invalidazioni toccano davvero le chiavi vere, di ogni gioco', async () => {
    const { queryClient, wrapper } = setup();
    queryClient.setQueryData(conversationsKeys.list(), { items: [] });
    queryClient.setQueryData(gameChatThreadsKey('g1'), [THREAD]);
    queryClient.setQueryData(gameChatThreadsKey('altro-gioco'), [THREAD]);
    const { result } = renderHook(() => useRenameConversation(), { wrapper });

    await result.current.mutateAsync({ threadId: 't1', title: 'Il faro', firstQuestion: null });

    const invalidated = (key: readonly unknown[]) => queryClient.getQueryState(key)?.isInvalidated;
    expect(invalidated(conversationsKeys.list())).toBe(true);
    expect(invalidated(gameChatThreadsKey('g1'))).toBe(true);
    expect(invalidated(gameChatThreadsKey('altro-gioco'))).toBe(true);
  });

  it('titolo vuoto e nessuna prima domanda: nessuna PATCH, la mutazione fallisce', async () => {
    const { queryClient, invalidate, wrapper } = setup();
    const { result } = renderHook(() => useRenameConversation(), { wrapper });

    await expect(
      result.current.mutateAsync({ threadId: 't1', title: '   ', firstQuestion: null })
    ).rejects.toThrow();

    expect(updateThreadTitle).not.toHaveBeenCalled();
    expect(invalidate).not.toHaveBeenCalled();
    expect(queryClient.getQueryData(chatThreadKeys.detail('t1'))).toBeUndefined();
  });

  it('PATCH rifiutata: la cache non cambia e niente si invalida', async () => {
    updateThreadTitle.mockRejectedValue(new Error('boom'));
    const { queryClient, invalidate, wrapper } = setup();
    queryClient.setQueryData(chatThreadKeys.detail('t1'), { ...THREAD, title: 'Vecchio' });
    const { result } = renderHook(() => useRenameConversation(), { wrapper });

    await expect(
      result.current.mutateAsync({ threadId: 't1', title: 'Il faro', firstQuestion: null })
    ).rejects.toThrow('boom');

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(queryClient.getQueryData<ChatThreadDto>(chatThreadKeys.detail('t1'))?.title).toBe(
      'Vecchio'
    );
    expect(invalidate).not.toHaveBeenCalled();
  });
});

describe('useDeleteConversation', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    deleteThread.mockResolvedValue(undefined);
  });

  it('cancella: DELETE, il dettaglio tolto dalla cache, le stesse due invalidazioni', async () => {
    const { queryClient, invalidate, wrapper } = setup();
    queryClient.setQueryData(chatThreadKeys.detail('t1'), THREAD);
    queryClient.setQueryData(chatThreadKeys.detail('t2'), { ...THREAD, id: 't2' });
    const { result } = renderHook(() => useDeleteConversation(), { wrapper });

    await result.current.mutateAsync({ threadId: 't1' });

    expect(deleteThread).toHaveBeenCalledTimes(1);
    expect(deleteThread).toHaveBeenCalledWith('t1');
    expect(queryClient.getQueryData(chatThreadKeys.detail('t1'))).toBeUndefined();
    // Gli altri thread restano dov'erano.
    expect(queryClient.getQueryData<ChatThreadDto>(chatThreadKeys.detail('t2'))?.id).toBe('t2');
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['chat-conversations'] });
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['game-chat-threads'] });
  });

  it('DELETE rifiutata: il dettaglio resta in cache e niente si invalida', async () => {
    deleteThread.mockRejectedValue(new Error('boom'));
    const { queryClient, invalidate, wrapper } = setup();
    queryClient.setQueryData(chatThreadKeys.detail('t1'), THREAD);
    const { result } = renderHook(() => useDeleteConversation(), { wrapper });

    await expect(result.current.mutateAsync({ threadId: 't1' })).rejects.toThrow('boom');

    await waitFor(() => expect(result.current.isError).toBe(true));
    expect(queryClient.getQueryData<ChatThreadDto>(chatThreadKeys.detail('t1'))?.id).toBe('t1');
    expect(invalidate).not.toHaveBeenCalled();
  });
});

describe('le chiavi', () => {
  it('chatThreadKeys e conversationsKeys: la radice è prefisso di ogni chiave', () => {
    expect(chatThreadKeys.all).toEqual(['chat-threads']);
    expect(chatThreadKeys.detail('t1')).toEqual(['chat-threads', 'detail', 't1']);
    expect(conversationsKeys.all).toEqual(['chat-conversations']);
    expect(conversationsKeys.list()).toEqual(['chat-conversations', 'list']);
  });
});
