/**
 * #4388 — `qaStream` davanti al rifiuto 429 delle rotte di risposta.
 *
 * Il backend tiene aperte al massimo due risposte per utente. Le viste che usano `qaStream`
 * (la chat desktop e quella mobile) hanno bisogno di riconoscere quel rifiuto per dirlo in italiano:
 * con `QA stream failed: HTTP 429` potevano solo mostrare il guasto generico.
 */

import { afterEach, describe, expect, it, vi } from 'vitest';

import {
  QA_TOO_MANY_REQUESTS_MESSAGE,
  QaTooManyRequestsError,
} from '@/components/chat-unified/qaStreamErrors';

import { qaStream, type QaStreamEvent } from '../chatClient';

async function drain(): Promise<void> {
  for await (const _event of qaStream({ gameId: 'game-1', query: 'Quante carte?' })) {
    /* drain */
  }
}

describe('qaStream — HTTP refusals', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('throws the too-many-requests error for a 429, with the message the views show', async () => {
    vi.spyOn(global, 'fetch').mockResolvedValue(
      new Response(JSON.stringify({ error: 'Too Many Requests' }), { status: 429 })
    );

    const failure = await drain().then(
      () => null,
      (error: unknown) => error
    );

    expect(failure).toBeInstanceOf(QaTooManyRequestsError);
    expect((failure as Error).message).toBe(QA_TOO_MANY_REQUESTS_MESSAGE);
  });

  it('keeps the generic error, with the status, for any other refusal', async () => {
    vi.spyOn(global, 'fetch').mockResolvedValueOnce(new Response('boom', { status: 500 }));

    await expect(drain()).rejects.toThrow('QA stream failed: HTTP 500');
  });
});

/**
 * #5367 (C4): il parser SSE di `qaStream` com'è, prima che la chat del gioco ci costruisca sopra. Lo fissano cinque
 * comportamenti che le viste nuove danno per scontati: l'evento spezzato fra due letture, il `[DONE]` che chiude,
 * l'evento malformato che si salta, le righe `data:` che si uniscono, l'annullamento che si propaga.
 */
describe('qaStream — parser SSE', () => {
  const encoder = new TextEncoder();

  /** Un corpo che consegna ogni blocco di byte in una lettura a sé, poi si chiude. */
  function bodyOf(chunks: readonly Uint8Array[]): ReadableStream<Uint8Array> {
    return new ReadableStream<Uint8Array>({
      start(controller) {
        for (const chunk of chunks) controller.enqueue(chunk);
        controller.close();
      },
    });
  }

  function respondWith(body: ReadableStream<Uint8Array>): void {
    vi.spyOn(global, 'fetch').mockResolvedValue(
      new Response(body, { status: 200, headers: { 'content-type': 'text/event-stream' } })
    );
  }

  async function collect(): Promise<QaStreamEvent[]> {
    const events: QaStreamEvent[] = [];
    for await (const event of qaStream({ gameId: 'game-1', query: 'Quante carte?' })) {
      events.push(event);
    }
    return events;
  }

  const tokenEvent = (token: string): string =>
    `data: ${JSON.stringify({ type: 7, data: { token } })}\n\n`;

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('ricompone un evento spezzato fra due letture', async () => {
    const bytes = encoder.encode(tokenEvent('Sì'));
    // Il taglio cade dentro la «ì», che in UTF-8 sono due byte: senza `stream: true` il decoder la guasterebbe.
    const cut = bytes.indexOf(0xc3) + 1;
    respondWith(bodyOf([bytes.slice(0, cut), bytes.slice(cut)]));

    expect(await collect()).toEqual([{ type: 7, data: { token: 'Sì' } }]);
  });

  it('si ferma a [DONE] e ignora quello che segue', async () => {
    respondWith(
      bodyOf([encoder.encode(`${tokenEvent('uno')}data: [DONE]\n\n${tokenEvent('due')}`)])
    );

    expect(await collect()).toEqual([{ type: 7, data: { token: 'uno' } }]);
  });

  it('salta un evento con JSON malformato e legge il successivo', async () => {
    respondWith(bodyOf([encoder.encode(`data: {non e json\n\n${tokenEvent('dopo')}`)]));

    expect(await collect()).toEqual([{ type: 7, data: { token: 'dopo' } }]);
  });

  it('unisce le righe data: dello stesso evento', async () => {
    respondWith(
      bodyOf([encoder.encode('data: {"type": 7,\ndata: "data": {"token": "unito"}}\n\n')])
    );

    expect(await collect()).toEqual([{ type: 7, data: { token: 'unito' } }]);
  });

  it('con il segnale annullato rigetta con un AbortError', async () => {
    const abort = new AbortController();
    // Come fa il fetch vero: annullata la richiesta, la lettura del corpo rigetta con un AbortError.
    const body = new ReadableStream<Uint8Array>({
      start(controller) {
        controller.enqueue(encoder.encode(tokenEvent('prima')));
        abort.signal.addEventListener('abort', () =>
          controller.error(new DOMException('The operation was aborted.', 'AbortError'))
        );
      },
    });
    respondWith(body);

    const stream = qaStream({ gameId: 'game-1', query: 'Quante carte?' }, abort.signal);
    await expect(stream.next()).resolves.toMatchObject({
      value: { type: 7, data: { token: 'prima' } },
    });
    // Il fetch è un doppio: a far rigettare la lettura è il corpo qui sopra, non il segnale. Il collegamento che rende
    // possibile «Ferma» è un altro, ed è questo: il segnale di chi chiama arriva alle opzioni del fetch.
    expect(global.fetch).toHaveBeenCalledWith(
      expect.any(String),
      expect.objectContaining({ signal: abort.signal })
    );
    abort.abort();

    await expect(stream.next()).rejects.toMatchObject({ name: 'AbortError' });
  });
});
