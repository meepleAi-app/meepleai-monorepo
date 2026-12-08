/**
 * #5248 — `useEmbeddingStatus` dice quando il server non ha trovato lo stato della KB.
 *
 * Un 404 arriva come `null`, e prima l'hook lo lasciava uguale a «non ancora letto»: `data` nullo e nessun errore.
 * Il pannello della chat deve distinguere le due cose: una KB che non c'è non è una KB in caricamento.
 */

import { renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { useEmbeddingStatus } from '../useEmbeddingStatus';

vi.mock('@/lib/api', () => ({
  api: { knowledgeBase: { getEmbeddingStatus: vi.fn() } },
}));

async function getEmbeddingStatus(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.knowledgeBase.getEmbeddingStatus as Mock;
}

describe('useEmbeddingStatus — stato non trovato (#5248)', () => {
  beforeEach(async () => {
    vi.clearAllMocks();
  });

  it('a status the server did not find is not found once read, and not before', async () => {
    let answer: (value: null) => void = () => {};
    (await getEmbeddingStatus()).mockReturnValue(new Promise(resolve => (answer = resolve)));

    const { result } = renderHook(() =>
      useEmbeddingStatus('nanolith', { pollingInterval: 60_000 })
    );

    expect(result.current.isNotFound).toBe(false);
    answer(null);
    await waitFor(() => expect(result.current.isNotFound).toBe(true));
    expect(result.current.data).toBeNull();
    expect(result.current.error).toBeNull();
  });

  it('a status the server found is not «not found»', async () => {
    (await getEmbeddingStatus()).mockResolvedValue({
      status: 'Completed',
      progress: 100,
      totalChunks: 12,
      processedChunks: 12,
    });

    const { result } = renderHook(() => useEmbeddingStatus('azul', { pollingInterval: 60_000 }));

    await waitFor(() => expect(result.current.data?.status).toBe('Completed'));
    expect(result.current.isNotFound).toBe(false);
  });

  it('another game starts again from «not read»', async () => {
    const status = await getEmbeddingStatus();
    status.mockResolvedValueOnce(null);
    const { result, rerender } = renderHook(
      ({ id }) => useEmbeddingStatus(id, { pollingInterval: 60_000 }),
      {
        initialProps: { id: 'nanolith' },
      }
    );
    await waitFor(() => expect(result.current.isNotFound).toBe(true));

    status.mockReturnValue(new Promise(() => {}));
    rerender({ id: 'azul' });

    await waitFor(() => expect(result.current.isNotFound).toBe(false));
  });
});
