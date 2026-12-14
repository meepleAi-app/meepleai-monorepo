/**
 * @vitest-environment jsdom
 *
 * useGameRulesStatus — lo stato delle regole di un gioco per la pagina del gioco (#5315).
 *
 * Quattro stati, letti da `GET /knowledge-base/{id}/status` con la regola del pannello della chat (`kbPanelStatus`,
 * #5280): contano `indexedDocumentCount` e `readinessErrorCode`, non lo stato dell'ultimo PDF. Il 404 è `locked`, e
 * solo il rifiuto dell'accesso (possesso non dichiarato) lo dà: un guasto del server è un 500 (#5315). Il caricamento e i
 * guasti non sono stati delle regole.
 */

import { type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { NotFoundError, ServerError } from '@/lib/api/core/errors';
import type { KnowledgeBaseStatus } from '@/lib/api/schemas/knowledge-base.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { GAME_RULES_POLL_MS, useGameRulesStatus } from '../useGameRulesStatus';

vi.mock('@/lib/api', () => ({
  api: { knowledgeBase: { getEmbeddingStatus: vi.fn() } },
}));

const GAME_ID = '22222222-2222-4222-8222-222222222222';

function kbStatus(overrides: Partial<KnowledgeBaseStatus>): KnowledgeBaseStatus {
  return {
    status: 'Completed',
    progress: 100,
    totalChunks: 40,
    processedChunks: 40,
    indexedDocumentCount: 1,
    readinessErrorCode: null,
    ...overrides,
  };
}

function notFound(): NotFoundError {
  return new NotFoundError({
    message: 'HTTP 404',
    endpoint: `/api/v1/knowledge-base/${GAME_ID}/status`,
  });
}

/** What the client throws on the 500 the global middleware answers for a fault of the handler (#5315). */
function serverFault(): ServerError {
  return new ServerError({
    message: 'Internal server error',
    endpoint: `/api/v1/knowledge-base/${GAME_ID}/status`,
  });
}

async function getEmbeddingStatus(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.knowledgeBase.getEmbeddingStatus as Mock;
}

function wrapperFor(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

function renderRules(
  gameId: string | null = GAME_ID,
  queryClient: QueryClient = makeQueryClient()
) {
  return renderHook(() => useGameRulesStatus(gameId), { wrapper: wrapperFor(queryClient) });
}

beforeEach(() => {
  vi.clearAllMocks();
});

afterEach(() => {
  vi.useRealTimers();
});

describe('useGameRulesStatus — i quattro stati (#5315)', () => {
  it('an index the answers read, with nothing blocking them, is «ready»', async () => {
    (await getEmbeddingStatus()).mockResolvedValue(kbStatus({}));

    const { result } = renderRules();

    await waitFor(() => expect(result.current.status).toBe('ready'));
    expect(result.current.isLoading).toBe(false);
    expect(result.current.isError).toBe(false);
  });

  it('#5321: a PDF queued for a reindex keeps its index, so the rules stay «ready» whatever its status says', async () => {
    (await getEmbeddingStatus()).mockResolvedValue(
      kbStatus({ status: 'Pending', progress: 0, totalChunks: 0, processedChunks: 0 })
    );

    const { result } = renderRules();

    await waitFor(() => expect(result.current.status).toBe('ready'));
  });

  it('#5321: a failed reindex keeps its index, so the rules stay «ready» although the latest PDF says «Failed»', async () => {
    (await getEmbeddingStatus()).mockResolvedValue(
      kbStatus({
        status: 'Failed',
        progress: 0,
        totalChunks: 0,
        processedChunks: 0,
        indexedDocumentCount: 1,
        readinessErrorCode: null,
      })
    );

    const { result } = renderRules();

    await waitFor(() => expect(result.current.status).toBe('ready'));
  });

  it('a game with no PDF, as the server answers it, is «missing»', async () => {
    // GetKnowledgeBaseStatusQueryHandler with no PDF for the game: «Pending», nothing indexed, nothing blocking.
    (await getEmbeddingStatus()).mockResolvedValue(
      kbStatus({
        status: 'Pending',
        progress: 0,
        totalChunks: 0,
        processedChunks: 0,
        indexedDocumentCount: 0,
        readinessErrorCode: null,
      })
    );

    const { result } = renderRules();

    await waitFor(() => expect(result.current.status).toBe('missing'));
  });

  it('a completed status with no index the answers read is «missing»', async () => {
    (await getEmbeddingStatus()).mockResolvedValue(kbStatus({ indexedDocumentCount: 0 }));

    const { result } = renderRules();

    await waitFor(() => expect(result.current.status).toBe('missing'));
  });

  it('a PDF still being processed is «processing», even next to an indexed one', async () => {
    (await getEmbeddingStatus()).mockResolvedValue(
      kbStatus({ status: 'Embedding', progress: 40, readinessErrorCode: 'DOCUMENT_PROCESSING' })
    );

    const { result } = renderRules();

    await waitFor(() => expect(result.current.status).toBe('processing'));
  });

  it('every PDF failed is «missing»: what helps is uploading the PDF again', async () => {
    (await getEmbeddingStatus()).mockResolvedValue(
      kbStatus({
        status: 'Failed',
        indexedDocumentCount: 0,
        readinessErrorCode: 'DOCUMENTS_FAILED',
      })
    );

    const { result } = renderRules();

    await waitFor(() => expect(result.current.status).toBe('missing'));
  });

  it('a 404 (ownership not declared) is «locked», and is not asked again', async () => {
    const status = await getEmbeddingStatus();
    status.mockRejectedValue(notFound());

    const { result } = renderRules();

    await waitFor(() => expect(result.current.status).toBe('locked'));
    expect(result.current.isError).toBe(false);
    // The production client retries a failed query once, 1 s later: a 404 is an answer, not a fault.
    await new Promise(resolve => setTimeout(resolve, 1200));
    expect(status).toHaveBeenCalledTimes(1);
  });
});

describe('useGameRulesStatus — ciò che non è uno stato delle regole (#5315)', () => {
  it('before the answer there is no state, only the loading', async () => {
    (await getEmbeddingStatus()).mockReturnValue(new Promise(() => {}));

    const { result } = renderRules();

    expect(result.current.status).toBeUndefined();
    expect(result.current.isLoading).toBe(true);
    expect(result.current.isError).toBe(false);
  });

  it('#5315: a fault of the server (500) is asked once more, then is an error, neither «locked» nor «missing»', async () => {
    const status = await getEmbeddingStatus();
    status.mockRejectedValue(serverFault());

    const { result } = renderRules();

    expect(result.current.isError).toBe(false);
    await waitFor(() => expect(result.current.isError).toBe(true), { timeout: 3000 });
    // Not «locked»: a passing fault must not tell someone who declared the ownership to declare it.
    expect(result.current.status).toBeUndefined();
    expect(result.current.isLoading).toBe(false);
    // The first read and one retry: a fault that passes does not show the band in error.
    expect(status).toHaveBeenCalledTimes(2);
  });

  it('a poll that fails after a status was read keeps that status, and is not an error', async () => {
    vi.useFakeTimers();
    const status = await getEmbeddingStatus();
    status
      .mockResolvedValueOnce(
        kbStatus({ status: 'Embedding', readinessErrorCode: 'DOCUMENT_PROCESSING' })
      )
      .mockRejectedValue(serverFault());

    const { result } = renderRules();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(result.current.status).toBe('processing');

    // The poll fails, and so does its retry, 1 s later.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(GAME_RULES_POLL_MS + 1000);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1);
    });
    expect(status).toHaveBeenCalledTimes(3);
    expect(result.current.status).toBe('processing');
    expect(result.current.isError).toBe(false);
  });

  it('a 401 (the client answers null) is an error, not a loading that never ends', async () => {
    (await getEmbeddingStatus()).mockResolvedValue(null);

    const { result } = renderRules();

    expect(result.current.isError).toBe(false);
    await waitFor(() => expect(result.current.isError).toBe(true), { timeout: 3000 });
    expect(result.current.status).toBeUndefined();
    expect(result.current.isLoading).toBe(false);
  });

  it('without a game nothing is read', async () => {
    const status = await getEmbeddingStatus();

    const { result } = renderRules(null);

    expect(result.current.status).toBeUndefined();
    expect(result.current.isLoading).toBe(false);
    expect(status).not.toHaveBeenCalled();
  });
});

describe('useGameRulesStatus — quando rilegge (#5315)', () => {
  it('reads again while a PDF is being processed, and stops once the rules are ready', async () => {
    vi.useFakeTimers();
    const status = await getEmbeddingStatus();
    status
      .mockResolvedValueOnce(
        kbStatus({ status: 'Embedding', readinessErrorCode: 'DOCUMENT_PROCESSING' })
      )
      .mockResolvedValue(kbStatus({}));

    const { result } = renderRules();
    expect(result.current.status).toBeUndefined();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(result.current.status).toBe('processing');

    await act(async () => {
      await vi.advanceTimersByTimeAsync(GAME_RULES_POLL_MS);
    });
    // The answer resolves after the interval fired, and TanStack notifies on a timer of its own.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1);
    });
    expect(result.current.status).toBe('ready');
    expect(status).toHaveBeenCalledTimes(2);

    await act(async () => {
      await vi.advanceTimersByTimeAsync(GAME_RULES_POLL_MS * 3);
    });
    expect(status).toHaveBeenCalledTimes(2);
  });

  it('does not poll a game with no PDF: nothing is in progress', async () => {
    vi.useFakeTimers();
    const status = await getEmbeddingStatus();
    status.mockResolvedValue(
      kbStatus({
        status: 'Pending',
        progress: 0,
        totalChunks: 0,
        processedChunks: 0,
        indexedDocumentCount: 0,
        readinessErrorCode: null,
      })
    );

    const { result } = renderRules();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(result.current.status).toBe('missing');

    await act(async () => {
      await vi.advanceTimersByTimeAsync(GAME_RULES_POLL_MS * 4);
    });
    expect(status).toHaveBeenCalledTimes(1);
  });

  it('does not poll a «locked» game', async () => {
    vi.useFakeTimers();
    const status = await getEmbeddingStatus();
    status.mockRejectedValue(notFound());

    const { result } = renderRules();
    expect(result.current.status).toBeUndefined();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(GAME_RULES_POLL_MS * 4);
    });
    expect(result.current.status).toBe('locked');
    expect(status).toHaveBeenCalledTimes(1);
  });

  it('stops polling when a status in progress is followed by a 404, which reads as «locked»', async () => {
    vi.useFakeTimers();
    const status = await getEmbeddingStatus();
    status
      .mockResolvedValueOnce(
        kbStatus({ status: 'Embedding', readinessErrorCode: 'DOCUMENT_PROCESSING' })
      )
      .mockRejectedValue(notFound());

    const { result } = renderRules();
    expect(result.current.status).toBeUndefined();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(result.current.status).toBe('processing');

    await act(async () => {
      await vi.advanceTimersByTimeAsync(GAME_RULES_POLL_MS);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1);
    });
    expect(result.current.status).toBe('locked');
    expect(status).toHaveBeenCalledTimes(2);

    await act(async () => {
      await vi.advanceTimersByTimeAsync(GAME_RULES_POLL_MS * 3);
    });
    expect(status).toHaveBeenCalledTimes(2);
  });

  it('refetch reads again: after the ownership is declared, «locked» becomes the state of the rules', async () => {
    const status = await getEmbeddingStatus();
    status.mockRejectedValueOnce(notFound()).mockResolvedValue(kbStatus({}));

    const { result } = renderRules();
    await waitFor(() => expect(result.current.status).toBe('locked'));

    act(() => result.current.refetch());

    await waitFor(() => expect(result.current.status).toBe('ready'));
    expect(status).toHaveBeenCalledTimes(2);
  });

  it('reads again when the page is opened again: a PDF uploaded meanwhile is not hidden by the cache', async () => {
    const status = await getEmbeddingStatus();
    status
      .mockResolvedValueOnce(kbStatus({ indexedDocumentCount: 0 }))
      .mockResolvedValue(
        kbStatus({ status: 'Extracting', readinessErrorCode: 'DOCUMENT_PROCESSING' })
      );
    const queryClient = makeQueryClient();

    const first = renderRules(GAME_ID, queryClient);
    await waitFor(() => expect(first.result.current.status).toBe('missing'));
    first.unmount();

    const second = renderRules(GAME_ID, queryClient);

    await waitFor(() => expect(second.result.current.status).toBe('processing'));
    expect(status).toHaveBeenCalledTimes(2);
  });
});
