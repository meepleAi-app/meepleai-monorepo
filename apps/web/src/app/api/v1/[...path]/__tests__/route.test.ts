/**
 * Proxy /api/v1/* verso il backend: l'annullamento del browser (#5367, D6).
 *
 * «Ferma» in chat annulla il fetch del browser verso il proxy. Se il proxy non
 * passa quel segnale al suo `fetch` verso l'API, l'API completa e salva una
 * risposta che l'utente ha fermato.
 */

import { NextRequest } from 'next/server';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const { loggerMock } = vi.hoisted(() => ({
  loggerMock: { debug: vi.fn(), info: vi.fn(), warn: vi.fn(), error: vi.fn() },
}));

vi.mock('@/lib/logger', () => ({ logger: loggerMock }));

const fetchMock = vi.fn();

const URL_CHAT = 'http://localhost:3000/api/v1/games/g1/chat/qastream';

function abortError(): DOMException {
  return new DOMException('The operation was aborted.', 'AbortError');
}

function okResponse(): Response {
  return new Response(JSON.stringify({ ok: true }), {
    status: 200,
    headers: { 'content-type': 'application/json' },
  });
}

describe('proxy /api/v1/[...path] — annullamento del browser', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('passa all’API l’annullamento del browser', async () => {
    fetchMock.mockResolvedValue(okResponse());
    const { POST } = await import('../route');
    const controller = new AbortController();
    const request = new NextRequest(URL_CHAT, {
      method: 'POST',
      body: JSON.stringify({ question: 'Come si pesca?' }),
      signal: controller.signal,
    });

    await POST(request);

    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(fetchMock).toHaveBeenCalledWith(
      expect.stringContaining('/api/v1/games/g1/chat/qastream'),
      expect.objectContaining({ signal: request.signal })
    );
    // Non basta che «ci sia un signal»: deve essere quello della richiesta,
    // così l'annullamento del browser lo raggiunge.
    const passedSignal = (fetchMock.mock.calls[0][1] as RequestInit).signal as AbortSignal;
    expect(passedSignal).toBe(request.signal);
    expect(passedSignal.aborted).toBe(false);
    controller.abort();
    expect(passedSignal.aborted).toBe(true);
  });

  it('un annullamento prima della risposta non è un errore del proxy', async () => {
    const controller = new AbortController();
    const { POST } = await import('../route');
    const request = new NextRequest(URL_CHAT, {
      method: 'POST',
      body: JSON.stringify({ question: 'Come si pesca?' }),
      signal: controller.signal,
    });
    controller.abort();
    fetchMock.mockRejectedValue(abortError());

    const response = await POST(request);

    expect(response.status).toBe(499);
    expect(await response.text()).toBe('');
    expect(loggerMock.error).not.toHaveBeenCalled();
  });

  it('un guasto vero resta 502 con il log', async () => {
    const { POST } = await import('../route');
    const request = new NextRequest(URL_CHAT, {
      method: 'POST',
      body: JSON.stringify({ question: 'Come si pesca?' }),
    });
    fetchMock.mockRejectedValue(new TypeError('fetch failed'));

    const response = await POST(request);

    expect(response.status).toBe(502);
    expect(await response.json()).toEqual({ error: 'Proxy error', message: 'fetch failed' });
    expect(loggerMock.error).toHaveBeenCalledTimes(1);
  });
});
