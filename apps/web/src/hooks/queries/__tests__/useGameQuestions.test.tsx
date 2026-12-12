/**
 * @vitest-environment jsdom
 *
 * useGameQuestions — «Le tue domande» della pagina del gioco (#5315): le ultime tre conversazioni sul gioco, ciascuna
 * con la prima domanda dell'utente e la data dell'ultimo messaggio. La lista dei thread per gioco porta già i
 * messaggi: nessuna richiesta per thread.
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import type { ChatThreadDto, ChatThreadMessageDto } from '@/lib/api/schemas/chat.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { useGameQuestions } from '../useGameQuestions';

vi.mock('@/lib/api', () => ({
  api: { chat: { getThreadsByGame: vi.fn() } },
}));

const GAME_ID = '22222222-2222-4222-8222-222222222222';

function message(
  role: 'user' | 'assistant',
  content: string,
  timestamp: string
): ChatThreadMessageDto {
  return { role, content, timestamp } as ChatThreadMessageDto;
}

function thread(
  id: string,
  lastMessageAt: string | null,
  messages: ChatThreadMessageDto[],
  createdAt = '2026-11-01T10:00:00Z'
): ChatThreadDto {
  return {
    id,
    gameId: GAME_ID,
    title: null,
    createdAt,
    lastMessageAt,
    messageCount: messages.length,
    messages,
  };
}

const T1 = '11111111-1111-4111-8111-111111111111';
const T2 = '22222222-1111-4111-8111-111111111111';
const T3 = '33333333-1111-4111-8111-111111111111';
const T4 = '44444444-1111-4111-8111-111111111111';
const T5 = '55555555-1111-4111-8111-111111111111';
const T6 = '66666666-1111-4111-8111-111111111111';

async function getThreadsByGame(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.chat.getThreadsByGame as Mock;
}

function wrapperFor(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

function renderQuestions(
  gameId: string | null = GAME_ID,
  queryClient: QueryClient = makeQueryClient()
) {
  return renderHook(() => useGameQuestions(gameId), { wrapper: wrapperFor(queryClient) });
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('useGameQuestions (#5315)', () => {
  it('gives the first question of each thread, the most recent thread first, three at most', async () => {
    const threads = await getThreadsByGame();
    threads.mockResolvedValue([
      thread(T1, '2026-11-28T09:00:00Z', [
        message('user', 'Come funziona l’obiettivo di fine round?', '2026-11-28T08:59:00Z'),
        message('assistant', 'Si confronta…', '2026-11-28T09:00:00Z'),
      ]),
      thread(T2, '2026-12-11T20:00:00Z', [
        message('user', 'Quante carte uccello si pescano a fine round?', '2026-12-11T19:58:00Z'),
        message('assistant', 'Nessuna…', '2026-12-11T19:59:00Z'),
        message('user', 'E nel primo round?', '2026-12-11T20:00:00Z'),
      ]),
      thread(T3, '2026-11-20T09:00:00Z', [
        message('user', 'La più vecchia', '2026-11-20T09:00:00Z'),
      ]),
      thread(T4, '2026-12-04T23:30:00+01:00', [
        message(
          'user',
          'Il potere marrone si attiva quando gioco l’uccello?',
          '2026-12-04T23:30:00+01:00'
        ),
      ]),
    ]);

    const { result } = renderQuestions();

    await waitFor(() =>
      expect(result.current.data).toEqual([
        {
          threadId: T2,
          question: 'Quante carte uccello si pescano a fine round?',
          lastMessageAt: '2026-12-11T20:00:00Z',
        },
        {
          threadId: T4,
          question: 'Il potere marrone si attiva quando gioco l’uccello?',
          lastMessageAt: '2026-12-04T23:30:00+01:00',
        },
        {
          threadId: T1,
          question: 'Come funziona l’obiettivo di fine round?',
          lastMessageAt: '2026-11-28T09:00:00Z',
        },
      ])
    );
    expect(threads).toHaveBeenCalledWith(GAME_ID);
    expect(threads).toHaveBeenCalledTimes(1);
  });

  it('orders by instant, not by the text of the date: an offset can put a later day in an earlier instant', async () => {
    (await getThreadsByGame()).mockResolvedValue([
      // 2026-12-11T22:30Z: as text it sorts after the other, as an instant it comes before.
      thread(T1, '2026-12-12T00:30:00+02:00', [
        message('user', 'Chi inizia?', '2026-12-12T00:30:00+02:00'),
      ]),
      thread(T2, '2026-12-11T23:00:00Z', [
        message('user', 'Si può passare?', '2026-12-11T23:00:00Z'),
      ]),
    ]);

    const { result } = renderQuestions();

    await waitFor(() =>
      expect(result.current.data?.map(question => question.threadId)).toEqual([T2, T1])
    );
  });

  it('leaves out a thread with no question of the user, and takes the next one in its place', async () => {
    // The two threads without a question are among the three most recent: cutting to three before leaving them out
    // would show one question, not three.
    (await getThreadsByGame()).mockResolvedValue([
      thread(T5, '2026-12-07T20:00:00Z', [
        message('user', 'Quanti cubi cibo si pescano?', '2026-12-07T20:00:00Z'),
      ]),
      thread(T1, '2026-12-11T20:00:00Z', [
        message('assistant', 'Benvenuto!', '2026-12-11T20:00:00Z'),
      ]),
      thread(T6, '2026-12-06T20:00:00Z', [
        message('user', 'La più vecchia', '2026-12-06T20:00:00Z'),
      ]),
      thread(T3, '2026-12-09T20:00:00Z', [
        message('user', 'Si può passare?', '2026-12-09T20:00:00Z'),
      ]),
      thread(T2, '2026-12-10T20:00:00Z', []),
      thread(T4, '2026-12-08T20:00:00Z', [message('user', 'Chi inizia?', '2026-12-08T20:00:00Z')]),
    ]);

    const { result } = renderQuestions();

    await waitFor(() =>
      expect(result.current.data).toEqual([
        { threadId: T3, question: 'Si può passare?', lastMessageAt: '2026-12-09T20:00:00Z' },
        { threadId: T4, question: 'Chi inizia?', lastMessageAt: '2026-12-08T20:00:00Z' },
        {
          threadId: T5,
          question: 'Quanti cubi cibo si pescano?',
          lastMessageAt: '2026-12-07T20:00:00Z',
        },
      ])
    );
  });

  it('skips an opening message of the assistant and spaces around the question', async () => {
    (await getThreadsByGame()).mockResolvedValue([
      thread(T1, '2026-12-11T20:00:00Z', [
        message('assistant', 'Chiedimi pure.', '2026-12-11T19:58:00Z'),
        message('user', '  Chi inizia?  ', '2026-12-11T19:59:00Z'),
        message('user', 'E dopo?', '2026-12-11T20:00:00Z'),
      ]),
    ]);

    const { result } = renderQuestions();

    await waitFor(() => expect(result.current.data?.[0]?.question).toBe('Chi inizia?'));
  });

  it('dates a thread without a last message by its creation', async () => {
    (await getThreadsByGame()).mockResolvedValue([
      thread(
        T1,
        null,
        [message('user', 'Chi inizia?', '2026-12-01T10:00:00Z')],
        '2026-12-01T10:00:00Z'
      ),
      thread(T2, '2026-11-30T10:00:00Z', [
        message('user', 'Si può passare?', '2026-11-30T10:00:00Z'),
      ]),
    ]);

    const { result } = renderQuestions();

    await waitFor(() =>
      expect(result.current.data).toEqual([
        { threadId: T1, question: 'Chi inizia?', lastMessageAt: '2026-12-01T10:00:00Z' },
        { threadId: T2, question: 'Si può passare?', lastMessageAt: '2026-11-30T10:00:00Z' },
      ])
    );
  });

  it('reads nothing without a game', async () => {
    const threads = await getThreadsByGame();

    const { result } = renderQuestions(null);

    expect(result.current.isLoading).toBe(false);
    expect(threads).not.toHaveBeenCalled();
  });

  it('reads again when the page is opened again: a question asked in the chat shows at once', async () => {
    const threads = await getThreadsByGame();
    threads
      .mockResolvedValueOnce([])
      .mockResolvedValue([
        thread(T1, '2026-12-12T10:00:00Z', [
          message('user', 'Chi inizia?', '2026-12-12T10:00:00Z'),
        ]),
      ]);
    const queryClient = makeQueryClient();

    const first = renderQuestions(GAME_ID, queryClient);
    await waitFor(() => expect(first.result.current.data).toEqual([]));
    first.unmount();

    const second = renderQuestions(GAME_ID, queryClient);

    await waitFor(() => expect(second.result.current.data).toHaveLength(1));
    expect(threads).toHaveBeenCalledTimes(2);
  });
});
