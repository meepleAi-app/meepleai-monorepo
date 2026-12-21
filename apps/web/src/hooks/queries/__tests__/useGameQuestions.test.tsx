/**
 * @vitest-environment jsdom
 *
 * useGameQuestions — «Le tue domande» della pagina del gioco (#5315): le ultime tre domande fatte dall'utente sul
 * gioco, dalla più recente, cercate fra tutti i thread del gioco. Non la prima domanda di ogni thread: la chat riapre
 * l'ultimo thread, quindi di solito ce n'è uno solo, e la sua prima domanda è la più vecchia. La lista dei thread per
 * gioco porta già i messaggi: nessuna richiesta per thread.
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import type { ChatThreadDto, ChatThreadMessageDto } from '@/lib/api/schemas/chat.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { toGameQuestions, useGameQuestions } from '../useGameQuestions';

vi.mock('@/lib/api', () => ({
  api: { chat: { getThreadsByGame: vi.fn() } },
}));

const GAME_ID = '22222222-2222-4222-8222-222222222222';

function message(
  role: 'user' | 'assistant',
  content: string,
  timestamp: string,
  extra: Partial<ChatThreadMessageDto> = {}
): ChatThreadMessageDto {
  return { role, content, timestamp, ...extra } as ChatThreadMessageDto;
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

describe('toGameQuestions — le ultime domande fatte (#5315)', () => {
  it('gives the last three questions of the user across the threads, the most recent first', () => {
    const questions = toGameQuestions([
      thread(T1, '2026-11-28T09:00:00Z', [
        message('user', 'Come funziona l’obiettivo di fine round?', '2026-11-28T08:59:00Z'),
        message('assistant', 'Si confronta…', '2026-11-28T09:00:00Z'),
      ]),
      thread(T2, '2026-12-11T20:01:00Z', [
        message('user', 'Quante carte uccello si pescano a fine round?', '2026-12-11T19:58:00Z'),
        message('assistant', 'Nessuna…', '2026-12-11T19:59:00Z'),
        message('user', 'E nel primo round?', '2026-12-11T20:00:00Z'),
        message('assistant', 'Neanche.', '2026-12-11T20:01:00Z'),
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

    expect(questions).toEqual([
      { threadId: T2, question: 'E nel primo round?', askedAt: '2026-12-11T20:00:00Z' },
      {
        threadId: T2,
        question: 'Quante carte uccello si pescano a fine round?',
        askedAt: '2026-12-11T19:58:00Z',
      },
      {
        threadId: T4,
        question: 'Il potere marrone si attiva quando gioco l’uccello?',
        askedAt: '2026-12-04T23:30:00+01:00',
      },
    ]);
  });

  it('one thread, as the chat keeps it: its last three questions, not its first', () => {
    const questions = toGameQuestions([
      thread(T1, '2026-12-11T20:30:00Z', [
        message('user', 'Chi inizia?', '2026-12-01T20:00:00Z'),
        message('assistant', 'Il più giovane.', '2026-12-01T20:00:05Z'),
        message('user', 'Si può passare?', '2026-12-05T20:00:00Z'),
        message('user', 'Quanti cubi cibo si pescano?', '2026-12-08T20:00:00Z'),
        message('user', 'Quando finisce il round?', '2026-12-11T20:00:00Z'),
        message('assistant', 'Quando…', '2026-12-11T20:30:00Z'),
      ]),
    ]);

    expect(questions.map(question => question.question)).toEqual([
      'Quando finisce il round?',
      'Quanti cubi cibo si pescano?',
      'Si può passare?',
    ]);
  });

  it('orders by the instant of the question, not by the text of the date nor by the thread', () => {
    const questions = toGameQuestions([
      // 2026-12-11T22:30Z: as text it sorts after the other, as an instant it comes before. Its thread had a reply
      // later still: the thread's last message is not when the question was asked.
      thread(T1, '2026-12-13T09:00:00Z', [
        message('user', 'Chi inizia?', '2026-12-12T00:30:00+02:00'),
        message('assistant', 'Il più giovane.', '2026-12-13T09:00:00Z'),
      ]),
      thread(T2, '2026-12-11T23:00:00Z', [
        message('user', 'Si può passare?', '2026-12-11T23:00:00Z'),
      ]),
    ]);

    expect(questions.map(question => question.threadId)).toEqual([T2, T1]);
  });

  it('two questions at the same instant: the later one in the thread comes first', () => {
    const questions = toGameQuestions([
      thread(T1, '2026-12-11T20:00:00Z', [
        message('user', 'Prima', '2026-12-11T20:00:00Z'),
        message('user', 'Dopo', '2026-12-11T20:00:00Z'),
      ]),
    ]);

    expect(questions.map(question => question.question)).toEqual(['Dopo', 'Prima']);
  });

  it('leaves out the assistant, a deleted question and an empty one, and takes the next in their place', () => {
    const questions = toGameQuestions([
      thread(T1, '2026-12-11T20:00:00Z', [
        message('user', 'Cancellata', '2026-12-11T20:00:00Z', { isDeleted: true }),
        message('assistant', 'Benvenuto!', '2026-12-11T19:00:00Z'),
        message('user', '   ', '2026-12-10T20:00:00Z'),
        message('user', 'Si può passare?', '2026-12-09T20:00:00Z', { isDeleted: false }),
      ]),
      thread(T2, '2026-12-10T20:00:00Z', []),
      thread(T3, '2026-12-08T20:00:00Z', [
        message('user', 'Chi inizia?', '2026-12-08T20:00:00Z'),
        message('user', 'Quanti cubi cibo si pescano?', '2026-12-07T20:00:00Z'),
        message('user', 'La più vecchia', '2026-12-06T20:00:00Z'),
      ]),
    ]);

    expect(questions).toEqual([
      { threadId: T1, question: 'Si può passare?', askedAt: '2026-12-09T20:00:00Z' },
      { threadId: T3, question: 'Chi inizia?', askedAt: '2026-12-08T20:00:00Z' },
      { threadId: T3, question: 'Quanti cubi cibo si pescano?', askedAt: '2026-12-07T20:00:00Z' },
    ]);
  });

  it('trims the spaces around a question', () => {
    const questions = toGameQuestions([
      thread(T1, '2026-12-11T20:00:00Z', [
        message('user', '  Chi inizia?  ', '2026-12-11T19:59:00Z'),
      ]),
    ]);

    expect(questions[0]?.question).toBe('Chi inizia?');
  });

  it('no thread, or no question: nothing to show', () => {
    expect(toGameQuestions([])).toEqual([]);
    expect(
      toGameQuestions([
        thread(T1, null, [message('assistant', 'Chiedimi pure.', '2026-12-11T19:58:00Z')]),
      ])
    ).toEqual([]);
  });
});

describe('useGameQuestions (#5315)', () => {
  it('reads the threads of the game once and gives their last questions', async () => {
    const threads = await getThreadsByGame();
    threads.mockResolvedValue([
      thread(T1, '2026-12-11T20:00:00Z', [
        message('user', 'Chi inizia?', '2026-12-11T19:00:00Z'),
        message('user', 'Si può passare?', '2026-12-11T20:00:00Z'),
      ]),
    ]);

    const { result } = renderQuestions();

    await waitFor(() =>
      expect(result.current.data).toEqual([
        { threadId: T1, question: 'Si può passare?', askedAt: '2026-12-11T20:00:00Z' },
        { threadId: T1, question: 'Chi inizia?', askedAt: '2026-12-11T19:00:00Z' },
      ])
    );
    expect(threads).toHaveBeenCalledWith(GAME_ID);
    expect(threads).toHaveBeenCalledTimes(1);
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
