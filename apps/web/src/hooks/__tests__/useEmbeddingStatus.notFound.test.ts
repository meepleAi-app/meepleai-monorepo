/**
 * #5248 — `useEmbeddingStatus` dice quando il server non ha trovato lo stato della KB, e non mescola i giochi.
 *
 * Il client lancia `NotFoundError` su un 404. Prima l'hook lo ritentava tre volte, 1,5 s l'una dall'altra: per quel
 * tempo il pannello della chat leggeva «in caricamento». Poi l'errore si azzerava a ogni lettura, e lo stato mostrato
 * passava da «sconosciuto» a «in caricamento» a ogni poll. E una lettura del gioco di prima, arrivata dopo il cambio,
 * scriveva il suo stato sul gioco nuovo.
 */

import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { NotFoundError, ServerError } from '@/lib/api/core/errors';

import { useEmbeddingStatus } from '../useEmbeddingStatus';

vi.mock('@/lib/api', () => ({
  api: { knowledgeBase: { getEmbeddingStatus: vi.fn() } },
}));

const COMPLETED = { status: 'Completed', progress: 100, totalChunks: 12, processedChunks: 12 };

function notFound(): NotFoundError {
  return new NotFoundError({ message: 'HTTP 404', endpoint: '/api/v1/knowledge-base/x/status' });
}

async function getEmbeddingStatus(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.knowledgeBase.getEmbeddingStatus as Mock;
}

describe('useEmbeddingStatus — stato non trovato e cambio di gioco (#5248)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('a 404 is «not found» at once, with its error, and is not retried', async () => {
    let answer: (reason: unknown) => void = () => {};
    const status = await getEmbeddingStatus();
    status.mockReturnValue(new Promise((_resolve, reject) => (answer = reject)));

    const { result } = renderHook(() =>
      useEmbeddingStatus('nanolith', { pollingInterval: 60_000 })
    );

    expect(result.current.isNotFound).toBe(false);
    answer(notFound());
    await waitFor(() => expect(result.current.isNotFound).toBe(true));
    expect(result.current.error).toBeInstanceOf(NotFoundError);
    expect(result.current.data).toBeNull();
    // The retries were 1.5 s apart: none is scheduled for a 404.
    await new Promise(resolve => setTimeout(resolve, 1700));
    expect(status).toHaveBeenCalledTimes(1);
  });

  it('#5315: a fault of the server (500) is not «not found»: it is asked again', async () => {
    const status = await getEmbeddingStatus();
    status
      .mockRejectedValueOnce(
        new ServerError({
          message: 'Internal server error',
          endpoint: '/api/v1/knowledge-base/x/status',
        })
      )
      .mockResolvedValue(COMPLETED);

    const { result } = renderHook(() => useEmbeddingStatus('azul', { pollingInterval: 60_000 }));

    // A 404 is not retried, and the next poll is a minute away: only the retry of a fault,
    // 1.5 s later, reads the status.
    await waitFor(() => expect(result.current.data?.status).toBe('Completed'), { timeout: 3000 });
    expect(status).toHaveBeenCalledTimes(2);
    expect(result.current.isNotFound).toBe(false);
    expect(result.current.error).toBeNull();
  });

  it('a status the server found is not «not found»', async () => {
    (await getEmbeddingStatus()).mockResolvedValue(COMPLETED);

    const { result } = renderHook(() => useEmbeddingStatus('azul', { pollingInterval: 60_000 }));

    await waitFor(() => expect(result.current.data?.status).toBe('Completed'));
    expect(result.current.isNotFound).toBe(false);
    expect(result.current.error).toBeNull();
  });

  it('a 401 (the client answers null) is not «not found»', async () => {
    const status = await getEmbeddingStatus();
    status.mockResolvedValue(null);

    const { result } = renderHook(() => useEmbeddingStatus('azul', { pollingInterval: 60_000 }));

    await waitFor(() => expect(status).toHaveBeenCalled());
    await waitFor(() => expect(result.current.isLoading).toBe(false));
    expect(result.current.isNotFound).toBe(false);
  });

  it('the next poll does not clear the 404 while it runs', async () => {
    const status = await getEmbeddingStatus();
    status.mockRejectedValueOnce(notFound());
    status.mockReturnValue(new Promise(() => {}));

    const { result } = renderHook(() => useEmbeddingStatus('nanolith', { pollingInterval: 50 }));

    await waitFor(() => expect(result.current.isNotFound).toBe(true));
    await waitFor(() => expect(status).toHaveBeenCalledTimes(2));
    expect(result.current.isNotFound).toBe(true);
    expect(result.current.error).toBeInstanceOf(NotFoundError);
  });

  it('a status that arrives after a 404 clears it', async () => {
    const status = await getEmbeddingStatus();
    status.mockRejectedValueOnce(notFound());
    status.mockResolvedValue({ ...COMPLETED, status: 'Embedding', progress: 50 });

    const { result } = renderHook(() => useEmbeddingStatus('nanolith', { pollingInterval: 50 }));

    await waitFor(() => expect(result.current.data?.status).toBe('Embedding'));
    expect(result.current.isNotFound).toBe(false);
    expect(result.current.error).toBeNull();
  });

  it('a 404 after a status in progress drops that status: it no longer describes the game', async () => {
    const status = await getEmbeddingStatus();
    status.mockResolvedValueOnce({ ...COMPLETED, status: 'Embedding', progress: 50 });
    status.mockRejectedValue(notFound());

    const { result } = renderHook(() => useEmbeddingStatus('nanolith', { pollingInterval: 50 }));

    await waitFor(() => expect(result.current.isNotFound).toBe(true));
    expect(result.current.data).toBeNull();
  });

  it('another game starts again from «not read»', async () => {
    const status = await getEmbeddingStatus();
    status.mockRejectedValueOnce(notFound());
    const { result, rerender } = renderHook(
      ({ id }) => useEmbeddingStatus(id, { pollingInterval: 60_000 }),
      { initialProps: { id: 'nanolith' } }
    );
    await waitFor(() => expect(result.current.isNotFound).toBe(true));

    status.mockReturnValue(new Promise(() => {}));
    rerender({ id: 'azul' });

    await waitFor(() => expect(result.current.isNotFound).toBe(false));
    expect(result.current.error).toBeNull();
  });

  it('a read of the game before, answering after the change, does not land on the new game', async () => {
    let answerAzul: (value: unknown) => void = () => {};
    const status = await getEmbeddingStatus();
    status.mockImplementation((gameId: string) =>
      gameId === 'azul' ? new Promise(resolve => (answerAzul = resolve)) : new Promise(() => {})
    );
    const { result, rerender } = renderHook(
      ({ id }) => useEmbeddingStatus(id, { pollingInterval: 60_000 }),
      { initialProps: { id: 'azul' } }
    );
    await waitFor(() => expect(status).toHaveBeenCalledWith('azul'));

    rerender({ id: 'nanolith' });
    await waitFor(() => expect(status).toHaveBeenCalledWith('nanolith'));
    answerAzul(COMPLETED);
    await new Promise(resolve => setTimeout(resolve, 50));

    expect(result.current.data).toBeNull();
    expect(result.current.isReady).toBe(false);
  });
});
