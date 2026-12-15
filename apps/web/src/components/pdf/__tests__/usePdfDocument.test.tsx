/**
 * usePdfDocument: la lettura del PDF con le credenziali, separata dal visore (#5367, C13, D7).
 *
 * Il visore la fa da sempre; la pagina del manuale nella chat ne ha bisogno senza la barra degli strumenti.
 * Qui si prova il solo contratto del hook: quale stato dà per ogni esito del download, e che un cambio di
 * documento non lasci né la lettura di prima né il PDF di prima.
 */
import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

// Il modulo del visore dichiara i `dynamic()` verso react-pdf: qui non si rende niente, ma il finto tiene
// pdfjs fuori da jsdom anche se un import cambiasse.
vi.mock('react-pdf', () => ({
  Document: () => null,
  Page: () => null,
  pdfjs: { GlobalWorkerOptions: { workerSrc: '' } },
}));

vi.mock('@/lib/api', () => ({
  api: {
    pdf: {
      getPdfDownloadUrl: (id: string) => `http://test/api/v1/pdfs/${id}/download`,
      getImageRegions: vi.fn().mockResolvedValue([]),
    },
  },
}));

const mockFetch = vi.fn();
vi.stubGlobal('fetch', mockFetch);

import { usePdfDocument } from '../PdfInlineViewer';

function pdfBlob(tag: string): Blob {
  return new Blob([tag], { type: 'application/pdf' });
}

function okResponse(blob: Blob) {
  return { ok: true, status: 200, statusText: 'OK', blob: () => Promise.resolve(blob) };
}

function failedResponse(status: number, statusText: string) {
  return { ok: false, status, statusText };
}

/** Una fetch che si risolve quando lo decide il test, e ricorda il segnale con cui è partita. */
function deferredFetch() {
  let resolve!: (value: unknown) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

describe('usePdfDocument', () => {
  beforeEach(() => {
    mockFetch.mockReset();
  });

  it('scarica il PDF dall’indirizzo del download, con le credenziali', async () => {
    const blob = pdfBlob('uno');
    mockFetch.mockResolvedValue(okResponse(blob));

    const { result } = renderHook(() => usePdfDocument('doc-1'));

    expect(result.current.load).toEqual({ status: 'loading' });
    await waitFor(() => expect(result.current.load.status).toBe('ready'));

    expect(mockFetch).toHaveBeenCalledTimes(1);
    expect(mockFetch).toHaveBeenCalledWith(
      'http://test/api/v1/pdfs/doc-1/download',
      expect.objectContaining({ credentials: 'include' })
    );
    const load = result.current.load;
    expect(load.status === 'ready' && load.blob).toBe(blob);
  });

  it.each([
    [403, 'Forbidden'],
    [404, 'Not Found'],
  ])('%i: non disponibile', async (status, statusText) => {
    mockFetch.mockResolvedValue(failedResponse(status, statusText));

    const { result } = renderHook(() => usePdfDocument('doc-1'));

    await waitFor(() => expect(result.current.load.status).toBe('error'));
    expect(result.current.load).toEqual({
      status: 'error',
      reason: 'unavailable',
      message: expect.any(String),
    });
    // Il testo resta quello che il visore mostra da sempre.
    expect(result.current.load).toMatchObject({ message: `HTTP ${status}: ${statusText}` });
  });

  it.each([
    [500, 'Internal Server Error'],
    [502, 'Bad Gateway'],
  ])('%i: rete', async (status, statusText) => {
    mockFetch.mockResolvedValue(failedResponse(status, statusText));

    const { result } = renderHook(() => usePdfDocument('doc-1'));

    await waitFor(() => expect(result.current.load.status).toBe('error'));
    expect(result.current.load).toEqual({
      status: 'error',
      reason: 'network',
      message: `HTTP ${status}: ${statusText}`,
    });
  });

  it('una fetch rifiutata è un errore di rete', async () => {
    mockFetch.mockRejectedValue(new TypeError('Failed to fetch'));

    const { result } = renderHook(() => usePdfDocument('doc-1'));

    await waitFor(() => expect(result.current.load.status).toBe('error'));
    expect(result.current.load).toEqual({
      status: 'error',
      reason: 'network',
      message: 'Failed to fetch',
    });
  });

  it('retry rilegge', async () => {
    const blob = pdfBlob('due');
    const second = deferredFetch();
    mockFetch
      .mockResolvedValueOnce(failedResponse(500, 'Server Error'))
      .mockReturnValueOnce(second.promise);

    const { result } = renderHook(() => usePdfDocument('doc-1'));
    await waitFor(() => expect(result.current.load.status).toBe('error'));

    act(() => result.current.retry());

    // Subito dopo il tentativo non resta l’errore di prima: si sta leggendo di nuovo.
    expect(result.current.load).toEqual({ status: 'loading' });
    expect(mockFetch).toHaveBeenCalledTimes(2);

    await act(async () => second.resolve(okResponse(blob)));
    await waitFor(() => expect(result.current.load.status).toBe('ready'));
    const load = result.current.load;
    expect(load.status === 'ready' && load.blob).toBe(blob);
    expect(mockFetch).toHaveBeenCalledTimes(2);
  });

  it('cambiare documento annulla la lettura di prima', async () => {
    const blobTwo = pdfBlob('doc-2');
    const first = deferredFetch();
    const second = deferredFetch();
    mockFetch.mockReturnValueOnce(first.promise).mockReturnValueOnce(second.promise);

    const { result, rerender } = renderHook(({ id }) => usePdfDocument(id), {
      initialProps: { id: 'doc-1' },
    });
    const firstSignal: AbortSignal = mockFetch.mock.calls[0][1].signal;
    expect(firstSignal.aborted).toBe(false);

    rerender({ id: 'doc-2' });

    expect(firstSignal.aborted).toBe(true);
    expect(mockFetch).toHaveBeenCalledTimes(2);
    expect(mockFetch.mock.calls[1][0]).toBe('http://test/api/v1/pdfs/doc-2/download');

    // La lettura di prima arriva comunque, in ritardo (una fetch che non onora il segnale): non deve contare.
    await act(async () => first.resolve(okResponse(pdfBlob('doc-1'))));
    expect(result.current.load).toEqual({ status: 'loading' });

    await act(async () => second.resolve(okResponse(blobTwo)));
    await waitFor(() => expect(result.current.load.status).toBe('ready'));
    const load = result.current.load;
    expect(load.status === 'ready' && load.blob).toBe(blobTwo);
  });

  it('cambiare documento annulla la lettura di prima, anche quando la fetch rifiuta con AbortError', async () => {
    const first = deferredFetch();
    mockFetch
      .mockReturnValueOnce(first.promise)
      .mockResolvedValueOnce(okResponse(pdfBlob('doc-2')));

    const { result, rerender } = renderHook(({ id }) => usePdfDocument(id), {
      initialProps: { id: 'doc-1' },
    });
    rerender({ id: 'doc-2' });

    // Come fa una fetch vera quando il segnale scatta: rifiuta con un AbortError, che non è un errore.
    const aborted = new Error('aborted');
    aborted.name = 'AbortError';
    await act(async () => first.reject(aborted));

    await waitFor(() => expect(result.current.load.status).toBe('ready'));
  });

  it('cambiare documento non mostra il PDF di prima mentre il nuovo si legge', async () => {
    const second = deferredFetch();
    mockFetch
      .mockResolvedValueOnce(okResponse(pdfBlob('doc-1')))
      .mockReturnValueOnce(second.promise);

    const { result, rerender } = renderHook(({ id }) => usePdfDocument(id), {
      initialProps: { id: 'doc-1' },
    });
    await waitFor(() => expect(result.current.load.status).toBe('ready'));

    rerender({ id: 'doc-2' });

    // Nello stesso render in cui cambia l’id: non un render con il PDF del documento sbagliato.
    expect(result.current.load).toEqual({ status: 'loading' });
  });
});
