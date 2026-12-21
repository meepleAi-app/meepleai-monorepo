/**
 * Il thread da mostrare nella chat del gioco (#5367, tappa 3 di #5297, compito C11, D4).
 *
 * Senza parametri la chat riapre l'ultima conversazione del gioco che ha messaggi visibili; `?thread=` riapre quella,
 * se è di questo gioco e di chi la chiede; `?new=1` non legge niente. Aprire la chat non crea thread: il thread nasce al
 * primo invio (D4). Il `QueryClient` è quello dell'app (`makeQueryClient`): una lettura fallita si chiede una volta in
 * più, un secondo dopo, e con un client nudo questo non si vedrebbe.
 */

import type { ReactNode } from 'react';

import { onlineManager, QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { ForbiddenError, NotFoundError, ServerError } from '@/lib/api/core/errors';
import type { ChatThreadDto, ChatThreadMessageDto } from '@/lib/api/schemas/chat.schemas';
import type { ThreadSelection } from '@/lib/chat/game-chat-href';
import { makeQueryClient } from '@/lib/queryClient';

import { chatThreadKeys } from '../chatThreadKeys';
import { latestThreadWithMessages, useGameChatThread } from '../useGameChatThread';
import { gameChatThreadsKey } from '../useGameQuestions';

const getThreadsByGame = vi.hoisted(() => vi.fn());
const getThreadById = vi.hoisted(() => vi.fn());
const createThread = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { chat: { getThreadsByGame, getThreadById, createThread } } }));

const GAME = 'g1';
const LATEST: ThreadSelection = { kind: 'latest' };
const NEW: ThreadSelection = { kind: 'new' };
const T2: ThreadSelection = { kind: 'thread', id: 't2' };

function message(
  role: 'user' | 'assistant',
  content: string,
  extra: Partial<ChatThreadMessageDto> = {}
): ChatThreadMessageDto {
  return {
    role,
    content,
    timestamp: '2026-12-13T10:00:00Z',
    backendMessageId: undefined,
    references: [],
    ...extra,
  };
}

function thread(
  id: string,
  lastMessageAt: string | null,
  messages: ChatThreadMessageDto[],
  extra: Partial<ChatThreadDto> = {}
): ChatThreadDto {
  return {
    id,
    gameId: GAME,
    privateGameId: null,
    title: null,
    createdAt: '2026-12-01T10:00:00Z',
    lastMessageAt,
    messageCount: messages.length,
    messages,
    ...extra,
  };
}

const ASKED = [message('user', 'Quante carte?'), message('assistant', 'Cinque.')];

function serverFault(): ServerError {
  return new ServerError({ message: 'HTTP 500', endpoint: '/api/v1/chat-threads/t2' });
}

function renderThread(selection: ThreadSelection, queryClient: QueryClient = makeQueryClient()) {
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  return renderHook(() => useGameChatThread(GAME, selection), { wrapper });
}

beforeEach(() => {
  // Non solo le chiamate: una risposta «once» che un test non ha usato risponderebbe al test dopo.
  vi.resetAllMocks();
});

describe('useGameChatThread — senza parametri, l’ultima conversazione', () => {
  it('latest: il thread più recente con messaggi visibili, ignorando i vuoti e i soli cancellati', async () => {
    const threads = [
      // I due più recenti non hanno niente da mostrare.
      thread('vuoto', '2026-12-14T12:00:00Z', []),
      thread('cancellati', '2026-12-14T11:00:00Z', [message('user', 'Via', { isDeleted: true })]),
      thread('prima', '2026-12-13T10:00:00Z', ASKED),
      // 11:30 UTC: come stringa verrebbe prima delle 10:00, come istante viene dopo.
      thread('dopo', '2026-12-13T09:30:00-02:00', ASKED),
      thread('vecchio', '2026-12-01T10:00:00Z', ASKED),
    ];
    getThreadsByGame.mockResolvedValue(threads);
    const queryClient = makeQueryClient();

    expect(latestThreadWithMessages(threads)?.id).toBe('dopo');

    const { result } = renderThread(LATEST, queryClient);

    await waitFor(() => expect(result.current.thread?.id).toBe('dopo'));
    expect(result.current).toMatchObject({ isLoading: false, isError: false, missing: false });
    expect(getThreadsByGame).toHaveBeenCalledWith(GAME);
    expect(getThreadById).not.toHaveBeenCalled();
    // La stessa cache di «Le tue domande» della pagina del gioco.
    expect(queryClient.getQueryData(gameChatThreadsKey(GAME))).toBe(threads);
  });

  it('latest: nessun thread con messaggi → thread null, niente creazione', async () => {
    getThreadsByGame.mockResolvedValue([
      thread('vuoto', '2026-12-14T12:00:00Z', []),
      thread('cancellati', '2026-12-14T11:00:00Z', [message('user', 'Via', { isDeleted: true })]),
    ]);

    const { result } = renderThread(LATEST);

    expect(result.current.isLoading).toBe(true);
    await waitFor(() => expect(result.current.isLoading).toBe(false));
    expect(result.current).toMatchObject({
      thread: null,
      isError: false,
      missing: false,
    });
    expect(getThreadsByGame).toHaveBeenCalledTimes(1);
    expect(createThread).not.toHaveBeenCalled();
    expect(latestThreadWithMessages([])).toBeNull();
  });
});

describe('useGameChatThread — ?thread=, quella conversazione', () => {
  it('thread: legge quel thread', async () => {
    const t2 = thread('t2', '2026-12-13T10:00:00Z', ASKED);
    getThreadById.mockResolvedValue(t2);
    const queryClient = makeQueryClient();

    const { result } = renderThread(T2, queryClient);

    expect(result.current.isLoading).toBe(true);
    await waitFor(() => expect(result.current.thread).toBe(t2));
    expect(result.current).toMatchObject({ isLoading: false, isError: false, missing: false });
    expect(getThreadById).toHaveBeenCalledTimes(1);
    expect(getThreadById).toHaveBeenCalledWith('t2');
    expect(queryClient.getQueryData(chatThreadKeys.detail('t2'))).toBe(t2);
    expect(getThreadsByGame).not.toHaveBeenCalled();
  });

  it('thread di un altro gioco → missing, thread null', async () => {
    getThreadById.mockResolvedValue(
      thread('t2', '2026-12-13T10:00:00Z', ASKED, { gameId: 'un-altro-gioco' })
    );

    const { result } = renderThread(T2);

    await waitFor(() => expect(result.current.missing).toBe(true));
    expect(result.current).toMatchObject({ thread: null, isLoading: false, isError: false });
  });

  it('thread che non c’è (404) → missing, non isError; nessun nuovo tentativo', async () => {
    getThreadById.mockRejectedValue(
      new NotFoundError({ message: 'HTTP 404', endpoint: '/api/v1/chat-threads/t2' })
    );

    const { result } = renderThread(T2);

    // L'errore arriva solo a tentativi finiti: una lettura sola, quando arriva, vuol dire nessun nuovo tentativo.
    await waitFor(() => expect(result.current.missing).toBe(true));
    expect(result.current).toMatchObject({ thread: null, isLoading: false, isError: false });
    expect(getThreadById).toHaveBeenCalledTimes(1);
  });

  it('un 403 (thread di un altro) → missing, non isError; nessun nuovo tentativo', async () => {
    getThreadById.mockRejectedValue(
      new ForbiddenError({ message: 'HTTP 403', endpoint: '/api/v1/chat-threads/t2' })
    );

    const { result } = renderThread(T2);

    await waitFor(() => expect(result.current.missing).toBe(true));
    expect(result.current).toMatchObject({ thread: null, isLoading: false, isError: false });
    expect(getThreadById).toHaveBeenCalledTimes(1);
  });

  it('un 500 → isError; retry rilegge', async () => {
    const t2 = thread('t2', '2026-12-13T10:00:00Z', ASKED);
    getThreadById
      .mockRejectedValueOnce(serverFault())
      .mockRejectedValueOnce(serverFault())
      .mockResolvedValue(t2);

    const { result } = renderThread(T2);

    await waitFor(() => expect(result.current.isError).toBe(true), { timeout: 3000 });
    expect(result.current).toMatchObject({ thread: null, isLoading: false, missing: false });
    // La prima lettura e un nuovo tentativo, un secondo dopo.
    expect(getThreadById).toHaveBeenCalledTimes(2);

    act(() => result.current.retry());

    await waitFor(() => expect(result.current.thread).toBe(t2));
    expect(result.current).toMatchObject({ isError: false, missing: false });
    expect(getThreadById).toHaveBeenCalledTimes(3);
  });

  it('un 401 (il client risponde null) è un errore, non una conversazione nuova', async () => {
    getThreadById.mockResolvedValue(null);

    const { result } = renderThread(T2);

    await waitFor(() => expect(result.current.isError).toBe(true), { timeout: 3000 });
    expect(result.current).toMatchObject({ thread: null, isLoading: false, missing: false });
  });
});

describe('useGameChatThread — ?new=1, una conversazione nuova', () => {
  it('new → thread null, nessuna richiesta', async () => {
    const { result } = renderThread(NEW);

    expect(result.current).toMatchObject({
      thread: null,
      isLoading: false,
      isError: false,
      missing: false,
      // Niente da leggere: ciò che mostra è già quello che vale.
      isSettled: true,
    });
    act(() => result.current.retry());
    await act(async () => {
      await new Promise(resolve => setTimeout(resolve, 0));
    });
    expect(getThreadsByGame).not.toHaveBeenCalled();
    expect(getThreadById).not.toHaveBeenCalled();
    expect(createThread).not.toHaveBeenCalled();
  });
});

describe('useGameChatThread — la lettura partita all’apertura', () => {
  it('latest a cache fredda: finita quando arriva la risposta', async () => {
    getThreadsByGame.mockResolvedValue([thread('t2', '2026-12-13T10:00:00Z', ASKED)]);

    const { result } = renderThread(LATEST);

    expect(result.current).toMatchObject({ thread: null, isLoading: true, isSettled: false });
    await waitFor(() => expect(result.current.isSettled).toBe(true));
    expect(result.current.thread?.id).toBe('t2');
  });

  it.each([
    {
      name: 'latest',
      selection: LATEST,
      key: gameChatThreadsKey(GAME),
      cache: (cached: ChatThreadDto) => [cached],
      serve: (cached: ChatThreadDto, fresh: ChatThreadDto): void => {
        getThreadsByGame.mockResolvedValue([cached, fresh]);
      },
    },
    {
      name: '?thread=',
      selection: T2,
      key: chatThreadKeys.detail('t2'),
      cache: (cached: ChatThreadDto) => cached,
      serve: (_cached: ChatThreadDto, fresh: ChatThreadDto): void => {
        getThreadById.mockResolvedValue(fresh);
      },
    },
  ])(
    '$name a cache calda: prima la copia in cache, non ancora finita; poi ciò che dice il server',
    async ({ selection, key, cache, serve }) => {
      const cached = thread('t2', '2026-12-13T10:00:00Z', ASKED);
      // Fatta altrove dopo la lettura che ha riempito la cache: per l'ultima è un thread più recente, per `?thread=`
      // lo stesso thread con una domanda in più.
      const fresh = thread(selection.kind === 'latest' ? 't3' : 't2', '2026-12-14T10:00:00Z', [
        ...ASKED,
        message('user', 'E la seconda?'),
      ]);
      serve(cached, fresh);
      const queryClient = makeQueryClient();
      queryClient.setQueryData(key, cache(cached));

      const { result } = renderThread(selection, queryClient);

      // A schermo subito la copia in cache, mentre il server la rilegge.
      expect(result.current).toMatchObject({ thread: cached, isLoading: false, isSettled: false });
      await waitFor(() => expect(result.current.isSettled).toBe(true));
      expect(result.current.thread).toEqual(fresh);
    }
  );

  it('latest a cache calda senza rete: la lettura aspetta, e non è finita', async () => {
    const cached = thread('t2', '2026-12-13T10:00:00Z', ASKED);
    const fresh = thread('t3', '2026-12-14T10:00:00Z', ASKED);
    getThreadsByGame.mockResolvedValue([cached, fresh]);
    const queryClient = makeQueryClient();
    queryClient.setQueryData(gameChatThreadsKey(GAME), [cached]);
    onlineManager.setOnline(false);
    try {
      const { result } = renderThread(LATEST, queryClient);
      await act(async () => {
        await new Promise(resolve => setTimeout(resolve, 0));
      });

      // In pausa la lettura non è in corso (`isFetching` falso), ma dall'apertura non è arrivata nessuna risposta.
      expect(result.current).toMatchObject({ thread: cached, isSettled: false });
      expect(getThreadsByGame).not.toHaveBeenCalled();

      act(() => onlineManager.setOnline(true));
      await waitFor(() => expect(result.current.isSettled).toBe(true));
      expect(result.current.thread).toEqual(fresh);
    } finally {
      onlineManager.setOnline(true);
    }
  });

  it('latest: una rilettura che fallisce è finita anch’essa, e resta la copia in cache', async () => {
    const cached = thread('t2', '2026-12-13T10:00:00Z', ASKED);
    getThreadsByGame.mockRejectedValue(serverFault());
    const queryClient = makeQueryClient();
    queryClient.setQueryData(gameChatThreadsKey(GAME), [cached]);

    const { result } = renderThread(LATEST, queryClient);

    expect(result.current.isSettled).toBe(false);
    // La lettura e il suo nuovo tentativo, un secondo dopo.
    await waitFor(() => expect(result.current.isSettled).toBe(true), { timeout: 3000 });
    expect(result.current).toMatchObject({ thread: cached, isError: false, isLoading: false });
    expect(getThreadsByGame).toHaveBeenCalledTimes(2);
  });

  it('latest di nuovo, dopo un thread per id: finita solo quando arriva la rilettura', async () => {
    // Il caso della chat: l'ultima tenuta per id, poi cancellata altrove (404), e la chat torna all'ultima.
    const t1 = thread('t1', '2026-12-13T10:00:00Z', ASKED);
    const t3 = thread('t3', '2026-12-14T10:00:00Z', ASKED);
    getThreadsByGame.mockResolvedValueOnce([t1]).mockResolvedValue([t3]);
    getThreadById.mockResolvedValue(t1);
    const queryClient = makeQueryClient();
    const wrapper = ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
    );
    const { result, rerender } = renderHook(
      ({ selection }: { selection: ThreadSelection }) => useGameChatThread(GAME, selection),
      { wrapper, initialProps: { selection: LATEST } }
    );
    await waitFor(() => expect(result.current.isSettled).toBe(true));
    rerender({ selection: { kind: 'thread', id: 't1' } });
    await waitFor(() => expect(result.current.isSettled).toBe(true));

    rerender({ selection: LATEST });

    // Una lettura dopo l'apertura c'è già stata, ma è quella di prima: la copia in cache non vale finché non si rilegge.
    expect(result.current).toMatchObject({ thread: t1, isSettled: false });
    await waitFor(() => expect(result.current.isSettled).toBe(true));
    // `toEqual`: la condivisione strutturale della cache copia l'oggetto della risposta.
    expect(result.current.thread).toEqual(t3);
    expect(getThreadsByGame).toHaveBeenCalledTimes(2);
  });
});

describe('useGameChatThread — senza rete, a cache fredda', () => {
  // La lettura aspetta la rete (`fetchStatus: 'paused'`): non è in corso, ma non ha ancora risposto. Il thread nullo è
  // un caricamento, non una conversazione nuova, che metterebbe a schermo le domande per cominciare.
  it.each([
    { name: 'l’ultima', selection: LATEST },
    { name: '?thread=', selection: T2 },
  ])('$name: la lettura in pausa è un caricamento', async ({ selection }) => {
    const t2 = thread('t2', '2026-12-13T10:00:00Z', ASKED);
    getThreadsByGame.mockResolvedValue([t2]);
    getThreadById.mockResolvedValue(t2);
    onlineManager.setOnline(false);
    try {
      const { result } = renderThread(selection);
      await act(async () => {
        await new Promise(resolve => setTimeout(resolve, 0));
      });

      expect(result.current).toMatchObject({
        thread: null,
        isLoading: true,
        isError: false,
        missing: false,
      });
      expect(getThreadsByGame).not.toHaveBeenCalled();
      expect(getThreadById).not.toHaveBeenCalled();

      act(() => onlineManager.setOnline(true));
      await waitFor(() => expect(result.current.thread?.id).toBe('t2'));
      expect(result.current.isLoading).toBe(false);
    } finally {
      onlineManager.setOnline(true);
    }
  });
});

describe('useGameChatThread — una rilettura che fallisce', () => {
  it.each([
    { name: 'l’ultima', selection: LATEST, key: gameChatThreadsKey(GAME) },
    { name: '?thread=', selection: T2, key: chatThreadKeys.detail('t2') },
  ])(
    '$name: dopo una lettura riuscita il thread resta, e non è un errore',
    async ({ selection, key }) => {
      const t2 = thread('t2', '2026-12-13T10:00:00Z', ASKED);
      getThreadsByGame.mockResolvedValueOnce([t2]).mockRejectedValue(serverFault());
      getThreadById.mockResolvedValueOnce(t2).mockRejectedValue(serverFault());
      const queryClient = makeQueryClient();
      const { result } = renderThread(selection, queryClient);
      await waitFor(() => expect(result.current.thread).toBe(t2));

      act(() => result.current.retry());

      // Falliscono la rilettura e il suo nuovo tentativo, un secondo dopo.
      await waitFor(() => expect(queryClient.getQueryState(key)?.status).toBe('error'), {
        timeout: 3000,
      });
      await act(async () => {
        await new Promise(resolve => setTimeout(resolve, 0));
      });
      expect(result.current).toMatchObject({ isError: false, missing: false, isLoading: false });
      expect(result.current.thread).toBe(t2);
    }
  );
});
