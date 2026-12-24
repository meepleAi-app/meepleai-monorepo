/**
 * liveSessionsClient.recordScore / editScore — #4728 fetta 2b.
 *
 * Writing a score replaces the cell (player, round, dimension). Since #5590 the backend answers with
 * the value written and the one it replaced, `null` when the cell was empty. The client reads that
 * answer through a real `HttpClient`, so the schema runs: a mock of the client would skip it.
 */

import { describe, expect, it, vi } from 'vitest';

import { HttpClient } from '../../core/httpClient';
import { SchemaValidationError } from '../../core/errors';
import { createLiveSessionsClient } from '../liveSessionsClient';

const SESSION_ID = '11111111-1111-4111-8111-111111111111';
const REQUEST = {
  playerId: '22222222-2222-4222-8222-222222222222',
  round: 2,
  dimension: 'punti',
  value: 8,
};

function answer(status: number, body?: unknown): Response {
  return body === undefined
    ? new Response(null, { status })
    : new Response(JSON.stringify(body), {
        status,
        headers: { 'content-type': 'application/json' },
      });
}

function clientAnswering(response: Response) {
  const fetchImpl = vi.fn(async () => response);
  const client = createLiveSessionsClient({
    httpClient: new HttpClient({ baseUrl: 'http://localhost', fetchImpl: fetchImpl as never }),
  });
  return { client, fetchImpl };
}

function sent(fetchImpl: ReturnType<typeof vi.fn>): { url: string; method: string; body: unknown } {
  const [url, init] = fetchImpl.mock.calls[0] as [string, RequestInit];
  return { url, method: String(init.method), body: JSON.parse(String(init.body)) };
}

describe('liveSessionsClient score writes — #4728', () => {
  it('records a cell with POST and returns the value written and the one it replaced', async () => {
    const { client, fetchImpl } = clientAnswering(answer(200, { value: 8, previousValue: 5 }));

    const written = await client.recordScore(SESSION_ID, REQUEST);

    expect(written).toEqual({ value: 8, previousValue: 5 });
    expect(sent(fetchImpl)).toEqual({
      url: `http://localhost/api/v1/live-sessions/${SESSION_ID}/scores`,
      method: 'POST',
      body: REQUEST,
    });
  });

  it('corrects a cell with PUT, and a cell that was empty answers no previous value', async () => {
    const { client, fetchImpl } = clientAnswering(answer(200, { value: 8, previousValue: null }));

    const written = await client.editScore(SESSION_ID, REQUEST);

    expect(written).toEqual({ value: 8, previousValue: null });
    expect(sent(fetchImpl).method).toBe('PUT');
  });

  it('a backend from before #5590 answers 204: the score is saved, and there is nothing to say', async () => {
    const { client } = clientAnswering(answer(204));

    await expect(client.recordScore(SESSION_ID, REQUEST)).resolves.toBeNull();
  });

  it('refuses an answer without the previous value, which the backend always writes', async () => {
    const { client } = clientAnswering(answer(200, { value: 8 }));

    await expect(client.recordScore(SESSION_ID, REQUEST)).rejects.toBeInstanceOf(
      SchemaValidationError
    );
  });
});
