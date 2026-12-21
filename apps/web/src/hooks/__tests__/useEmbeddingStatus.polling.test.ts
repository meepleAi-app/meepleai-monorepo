/**
 * #5280 — `useEmbeddingStatus` smette di interrogare quando non c'è più niente da aspettare.
 *
 * Lo stato è quello del PDF più recente del gioco, e un PDF che resta a metà (le righe finte del seed, l'upload privato
 * di un altro utente) teneva il pannello della chat a interrogare il server ogni 2 s finché restava aperto. Il server
 * ora dice se qualcosa che le risposte di chi chiede leggono è ancora in lavorazione (`readinessErrorCode`): il polling
 * si ferma quando il codice non è `DOCUMENT_PROCESSING`. Un server di prima non manda il campo, e allora si ferma solo
 * sugli stati terminali, come prima.
 */

import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { useEmbeddingStatus } from '../useEmbeddingStatus';

vi.mock('@/lib/api', () => ({
  api: { knowledgeBase: { getEmbeddingStatus: vi.fn() } },
}));

const POLL_MS = 20;

const EMBEDDING = { status: 'Embedding', progress: 70, totalChunks: 0, processedChunks: 0 };

async function getEmbeddingStatus(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.knowledgeBase.getEmbeddingStatus as Mock;
}

/** Long enough for several polls at {@link POLL_MS}. */
function severalPolls(): Promise<void> {
  return new Promise(resolve => setTimeout(resolve, POLL_MS * 8));
}

describe('useEmbeddingStatus — il polling si ferma quando non c’è niente da aspettare (#5280)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it.each([
    ['nothing blocks the answers', null],
    ['every PDF the answers read failed', 'DOCUMENTS_FAILED'],
  ])('stops when %s, even if the most recent PDF is mid-way', async (_case, code) => {
    const status = await getEmbeddingStatus();
    status.mockResolvedValue({ ...EMBEDDING, indexedDocumentCount: 1, readinessErrorCode: code });

    const { result } = renderHook(() =>
      useEmbeddingStatus('wingspan', { pollingInterval: POLL_MS })
    );

    await waitFor(() => expect(result.current.data?.status).toBe('Embedding'));
    await severalPolls();

    expect(status).toHaveBeenCalledTimes(1);
    expect(result.current.isPolling).toBe(false);
    expect(result.current.isReady).toBe(false);
  });

  it('keeps polling while a PDF the answers read is still processing', async () => {
    const status = await getEmbeddingStatus();
    status.mockResolvedValue({
      ...EMBEDDING,
      indexedDocumentCount: 0,
      readinessErrorCode: 'DOCUMENT_PROCESSING',
    });

    const { result } = renderHook(() =>
      useEmbeddingStatus('wingspan', { pollingInterval: POLL_MS })
    );

    await waitFor(() => expect(status.mock.calls.length).toBeGreaterThan(2));
    expect(result.current.isPolling).toBe(true);
  });

  it('keeps polling on a server that does not send the code, as before #5280', async () => {
    const status = await getEmbeddingStatus();
    status.mockResolvedValue(EMBEDDING);

    const { result } = renderHook(() =>
      useEmbeddingStatus('wingspan', { pollingInterval: POLL_MS })
    );

    await waitFor(() => expect(status.mock.calls.length).toBeGreaterThan(2));
    expect(result.current.isPolling).toBe(true);
  });

  it('a processing upload that completes still reports ready and stops', async () => {
    const status = await getEmbeddingStatus();
    status
      .mockResolvedValueOnce({ ...EMBEDDING, readinessErrorCode: 'DOCUMENT_PROCESSING' })
      .mockResolvedValue({
        status: 'Completed',
        progress: 100,
        totalChunks: 12,
        processedChunks: 12,
        indexedDocumentCount: 1,
        readinessErrorCode: null,
      });
    const onReady = vi.fn();

    const { result } = renderHook(() =>
      useEmbeddingStatus('wingspan', { pollingInterval: POLL_MS, onReady })
    );

    await waitFor(() => expect(result.current.isReady).toBe(true));
    const calls = status.mock.calls.length;
    await severalPolls();

    expect(status).toHaveBeenCalledTimes(calls);
    expect(onReady).toHaveBeenCalledTimes(1);
    expect(result.current.isPolling).toBe(false);
  });
  it('refetch reads again after the polling stopped, and polls while the answer is in progress', async () => {
    // A game with no PDF: nothing to wait for, the polling stops. Then a PDF is uploaded elsewhere.
    const status = await getEmbeddingStatus();
    status.mockResolvedValueOnce({
      status: 'Pending',
      progress: 0,
      totalChunks: 0,
      processedChunks: 0,
      indexedDocumentCount: 0,
      readinessErrorCode: null,
    });
    status.mockResolvedValue({ ...EMBEDDING, readinessErrorCode: 'DOCUMENT_PROCESSING' });

    const { result } = renderHook(() =>
      useEmbeddingStatus('wingspan', { pollingInterval: POLL_MS })
    );

    await waitFor(() => expect(result.current.data?.status).toBe('Pending'));
    await severalPolls();
    expect(status).toHaveBeenCalledTimes(1);

    act(() => result.current.refetch());

    await waitFor(() => expect(status.mock.calls.length).toBeGreaterThan(2));
    expect(result.current.data?.status).toBe('Embedding');
    expect(result.current.isPolling).toBe(true);
  });
});
