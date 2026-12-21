/**
 * liveSessionsClient.getInProgress — la barra della partita in corso (#5464, tappa 4 di #5297).
 *
 * Il client vero sopra un `fetch` finto: l'indirizzo letto, la tinta che il server può mandare e che il client non
 * conosce (Terracotta, non un errore), e il 204 («nessuna partita») che è `null`.
 */

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { resetAllCircuits } from '../../core/circuitBreaker';
import { SchemaValidationError } from '../../core/errors';
import { HttpClient } from '../../core/httpClient';
import { globalRequestCache } from '../../core/requestCache';
import { InProgressLiveSessionSchema } from '../../schemas/in-progress-live-session.schemas';
import { createLiveSessionsClient } from '../liveSessionsClient';

const SESSION_ID = '11111111-1111-4111-8111-111111111111';
const GAME_ID = '22222222-2222-4222-8222-222222222222';

function dto(overrides: Record<string, unknown> = {}, game: Record<string, unknown> = {}) {
  return {
    id: SESSION_ID,
    status: 'InProgress',
    startedAt: '2026-12-20T19:15:00Z',
    pausedAt: null,
    playerCount: 3,
    game: {
      id: GAME_ID,
      isPrivate: false,
      title: 'Wingspan',
      tint: 'Bosco',
      coverUrl: 'https://cdn.example.com/wingspan.jpg',
      ...game,
    },
    ...overrides,
  };
}

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

function clientAnswering(answer: () => Response) {
  const fetchImpl = vi.fn(async (_url: string, _init?: RequestInit) => answer());
  const client = createLiveSessionsClient({
    httpClient: new HttpClient({ baseUrl: 'http://localhost', fetchImpl: fetchImpl as never }),
  });
  return { client, fetchImpl };
}

beforeEach(() => {
  // A GET answered less than 100 ms ago is served again from the dedup cache: each test reads its own answer.
  globalRequestCache.clear();
  resetAllCircuits();
});

afterEach(() => {
  vi.useRealTimers();
});

describe('InProgressLiveSessionSchema', () => {
  it('una tinta sconosciuta è Terracotta, non un errore', () => {
    const parsed = InProgressLiveSessionSchema.parse(dto({}, { tint: 'Fucsia' }));

    expect(parsed.game.tint).toBe('Terracotta');
  });

  it('una tinta mancante è Terracotta', () => {
    const { tint: _tint, ...game } = dto().game;

    const parsed = InProgressLiveSessionSchema.parse({ ...dto(), game });

    expect(parsed.game.tint).toBe('Terracotta');
  });

  it('un gioco senza id, il nome libero o il gioco cancellato, è letto', () => {
    const parsed = InProgressLiveSessionSchema.parse(
      dto({}, { id: null, title: 'Briscola', tint: 'Terracotta', coverUrl: null })
    );

    expect(parsed.game).toMatchObject({ id: null, title: 'Briscola', coverUrl: null });
  });

  it("in pausa porta l'ora della pausa", () => {
    const parsed = InProgressLiveSessionSchema.parse(
      dto({ status: 'Paused', pausedAt: '2026-12-20T19:50:00Z' })
    );

    expect(parsed).toMatchObject({ status: 'Paused', pausedAt: '2026-12-20T19:50:00Z' });
  });

  it('uno stato che la barra non mostra (Created) è rifiutato', () => {
    expect(InProgressLiveSessionSchema.safeParse(dto({ status: 'Created' })).success).toBe(false);
  });
});

describe('liveSessionsClient.getInProgress', () => {
  it('legge /api/v1/live-sessions/in-progress e restituisce la partita', async () => {
    const { client, fetchImpl } = clientAnswering(() => json(200, dto()));

    const result = await client.getInProgress();

    expect(String(fetchImpl.mock.calls[0]?.[0])).toBe(
      'http://localhost/api/v1/live-sessions/in-progress'
    );
    expect(result).toMatchObject({
      id: SESSION_ID,
      status: 'InProgress',
      playerCount: 3,
      game: { id: GAME_ID, title: 'Wingspan', tint: 'Bosco', isPrivate: false },
    });
  });

  it('una tinta sconosciuta nella risposta diventa Terracotta', async () => {
    const { client } = clientAnswering(() => json(200, dto({}, { tint: 'Fucsia' })));

    const result = await client.getInProgress();

    expect(result?.game.tint).toBe('Terracotta');
  });

  it('un 204, nessuna partita in corso, è null', async () => {
    const { client } = clientAnswering(() => new Response(null, { status: 204 }));

    await expect(client.getInProgress()).resolves.toBeNull();
  });

  it("un 401 è null: senza accesso non c'è una partita da mostrare", async () => {
    const { client } = clientAnswering(() => json(401, { error: 'unauthorized' }));

    await expect(client.getInProgress()).resolves.toBeNull();
  });

  it('una risposta fuori contratto è un errore di schema, non una barra con dati inventati', async () => {
    const { client } = clientAnswering(() => json(200, dto({ status: 'Created' })));

    await expect(client.getInProgress()).rejects.toBeInstanceOf(SchemaValidationError);
  });
});
