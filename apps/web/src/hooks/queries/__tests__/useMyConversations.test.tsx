/**
 * @vitest-environment jsdom
 *
 * useMyConversations — l'elenco di «Le tue conversazioni» (#5367, tappa 3 di #5297, compito D3, D9).
 *
 * Il client della chat è quello vero, sopra un `HttpClient` finto: così il test vede la richiesta che parte davvero,
 * non solo che il gancio chiama una funzione. Il `QueryClient` è quello dell'app (`makeQueryClient`), che non rilegge al
 * montaggio: l'elenco lo fa da sé, perché rinomina e cancellazione (C2) lo invalidano e chi torna sulla pagina deve
 * vedere l'elenco del server.
 */

import type { ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { ConversationListSchema } from '@/lib/api/schemas/chat-conversations.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { conversationsKeys } from '../chatThreadKeys';
import { useMyConversations } from '../useMyConversations';

const httpGet = vi.hoisted(() => vi.fn());

vi.mock('@/lib/api', async () => {
  const { createChatClient } = await vi.importActual<typeof import('@/lib/api/clients/chatClient')>(
    '@/lib/api/clients/chatClient'
  );
  const httpClient = { get: httpGet, post: vi.fn(), put: vi.fn(), patch: vi.fn(), delete: vi.fn() };
  return { api: { chat: createChatClient({ httpClient: httpClient as never }) } };
});

const LIST = {
  items: [
    {
      id: '1a2b3c4d-5e6f-4a1b-9c2d-3e4f5a6b7c8d',
      title: null,
      firstQuestion: 'Quante carte si pescano?',
      lastMessageAt: '2026-12-14T13:20:00Z',
      game: {
        kind: 'catalog',
        id: 'g1',
        title: 'Porto Ventoso',
        tint: 'Petrolio',
        coverUrl: null,
      },
    },
  ],
  totalCount: 1,
  page: 1,
  pageSize: 50,
};

function renderConversations(queryClient: QueryClient = makeQueryClient()) {
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  return renderHook(() => useMyConversations(), { wrapper });
}

beforeEach(() => {
  httpGet.mockReset();
  httpGet.mockResolvedValue(LIST);
});

describe('useMyConversations', () => {
  it('useMyConversations: GET dell’endpoint, una volta, con la chiave conversationsKeys.list()', async () => {
    const queryClient = makeQueryClient();
    const { result } = renderConversations(queryClient);

    await waitFor(() => expect(result.current.isSuccess).toBe(true));

    expect(result.current.data).toEqual(LIST);
    expect(httpGet).toHaveBeenCalledTimes(1);
    expect(httpGet).toHaveBeenCalledWith(
      '/api/v1/chat-threads/conversations',
      ConversationListSchema
    );
    expect(queryClient.getQueryData(conversationsKeys.list())).toEqual(LIST);
  });

  it('tornando sulla pagina rilegge l’elenco, anche se è in cache', async () => {
    const queryClient = makeQueryClient();
    const first = renderConversations(queryClient);
    await waitFor(() => expect(first.result.current.isSuccess).toBe(true));
    first.unmount();

    const again = renderConversations(queryClient);

    await waitFor(() => expect(httpGet).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(again.result.current.isFetching).toBe(false));
  });

  it('un 401 non è un elenco vuoto: la lettura fallisce', async () => {
    // Il client risponde null solo a un 401.
    httpGet.mockResolvedValue(null);
    // I default dell'app, col nuovo tentativo subito invece che dopo un secondo: l'attesa vera sarebbe un margine che
    // la suite, crescendo, consuma (#3601).
    const queryClient = makeQueryClient();
    const defaults = queryClient.getDefaultOptions();
    queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retryDelay: 0 } });
    const { result } = renderConversations(queryClient);

    // Il guasto si ritenta una volta, poi l'errore arriva.
    await waitFor(() => expect(result.current.isError).toBe(true), { timeout: 3000 });
    expect(result.current.data).toBeUndefined();
    expect(httpGet).toHaveBeenCalledTimes(2);
  });
});
