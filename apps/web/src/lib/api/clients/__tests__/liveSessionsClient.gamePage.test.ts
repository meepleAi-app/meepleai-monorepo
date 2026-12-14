/**
 * liveSessionsClient — la pagina del gioco e il foglio «Chi gioca?» (#5315).
 *
 * Il client vero sopra un `fetch` finto: il corpo che parte, l'indirizzo letto, e cosa diventa la risposta (un 404 è
 * un `NotFoundError`, non un `null`).
 */

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { isSessionQuotaError } from '@/components/features/play/who-plays';

import { resetAllCircuits } from '../../core/circuitBreaker';
import { NotFoundError, SchemaValidationError } from '../../core/errors';
import { HttpClient } from '../../core/httpClient';
import { globalRequestCache } from '../../core/requestCache';
import { createLiveSessionsClient } from '../liveSessionsClient';

const SESSION_ID = '11111111-1111-4111-8111-111111111111';
const CATALOG_GAME_ID = '22222222-2222-4222-8222-222222222222';
const PRIVATE_GAME_ID = '33333333-3333-4333-8333-333333333333';
const HOST_ID = '44444444-4444-4444-8444-444444444444';
const MARCO_ID = '55555555-5555-4555-8555-555555555555';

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

function sentBody(
  fetchImpl: ReturnType<typeof clientAnswering>['fetchImpl']
): Record<string, unknown> {
  const init = fetchImpl.mock.calls[0]?.[1];
  return JSON.parse(String(init?.body)) as Record<string, unknown>;
}

function readUrl(fetchImpl: ReturnType<typeof clientAnswering>['fetchImpl']): string {
  return String(fetchImpl.mock.calls[0]?.[0]);
}

beforeEach(() => {
  // A GET answered less than 100 ms ago is served again from the dedup cache: each test reads its own answer.
  globalRequestCache.clear();
  // Every refused summary is a failure on the same path: five of them open its circuit, and the next test is denied
  // before any fetch.
  resetAllCircuits();
});

afterEach(() => {
  vi.useRealTimers();
});

describe('createSession — avvio dal foglio «Chi gioca?» (#5315)', () => {
  it('sends the private game, the players in order and the atomic start', async () => {
    const { client, fetchImpl } = clientAnswering(() => json(201, SESSION_ID));

    const id = await client.createSession({
      gameName: 'Terracotta',
      privateGameId: PRIVATE_GAME_ID,
      initialPlayers: [
        { displayName: 'Aaron', userId: HOST_ID },
        { displayName: 'Marco', userId: MARCO_ID },
        { displayName: 'Giulia' },
      ],
      startImmediately: true,
    });

    expect(id).toBe(SESSION_ID);
    expect(readUrl(fetchImpl)).toBe('http://localhost/api/v1/live-sessions');
    expect(sentBody(fetchImpl)).toEqual({
      gameName: 'Terracotta',
      privateGameId: PRIVATE_GAME_ID,
      initialPlayers: [
        { displayName: 'Aaron', userId: HOST_ID },
        { displayName: 'Marco', userId: MARCO_ID },
        { displayName: 'Giulia' },
      ],
      startImmediately: true,
    });
  });

  it('sends none of the new fields when the caller does not give them', async () => {
    const { client, fetchImpl } = clientAnswering(() => json(201, SESSION_ID));

    await client.createSession({ gameName: 'Wingspan', gameId: CATALOG_GAME_ID });

    expect(sentBody(fetchImpl)).toEqual({ gameName: 'Wingspan', gameId: CATALOG_GAME_ID });
  });

  it('is not resent when the server answers 503: a second send could start a second game', async () => {
    vi.useFakeTimers();
    const { client, fetchImpl } = clientAnswering(() =>
      json(503, { error: 'service_unavailable', message: 'Servizio non disponibile' })
    );

    const outcome = client
      .createSession({
        gameName: 'Wingspan',
        gameId: CATALOG_GAME_ID,
        initialPlayers: [{ displayName: 'Aaron', userId: HOST_ID }],
        startImmediately: true,
      })
      .then(
        () => null,
        (e: unknown) => e as Error
      );
    // Long enough for every backoff of the default policy: a scheduled retry would run here.
    await vi.advanceTimersByTimeAsync(60_000);
    const error = await outcome;

    expect(error).toBeInstanceOf(Error);
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });

  it('a refused start for the quota arrives with the quota code of the answer, which the sheet reads', async () => {
    // The body of ApiExceptionHandlerMiddleware for a QuotaExceededException.
    const { client, fetchImpl } = clientAnswering(() =>
      json(400, {
        error: 'quota_exceeded',
        message: 'Session limit reached (3 active sessions for free tier).',
      })
    );

    const error = await client
      .createSession({
        gameName: 'Wingspan',
        gameId: CATALOG_GAME_ID,
        initialPlayers: [{ displayName: 'Aaron', userId: HOST_ID }],
        startImmediately: true,
      })
      .then(
        () => null,
        (e: unknown) => e
      );

    expect(isSessionQuotaError(error)).toBe(true);
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });
});

describe('getGamePlaySummary (#5315)', () => {
  const SUMMARY = {
    active: { id: SESSION_ID, status: 'Paused', startedAt: '2026-12-10T18:00:00Z', playerCount: 3 },
    lastCompleted: {
      id: '66666666-6666-4666-8666-666666666666',
      completedAt: '2026-12-02T21:55:00Z',
      durationMinutes: 55,
      // The players with their account, so the page says «Tu» by id and not by name; a guest has none.
      players: [
        { userId: HOST_ID, displayName: 'Aaron', isWinner: false },
        { userId: MARCO_ID, displayName: 'Marco', isWinner: false },
        { userId: null, displayName: 'Giulia', isWinner: true },
      ],
    },
  };

  it('reads the summary of a catalog game by gameId', async () => {
    const { client, fetchImpl } = clientAnswering(() => json(200, SUMMARY));

    const summary = await client.getGamePlaySummary({ gameId: CATALOG_GAME_ID });

    expect(readUrl(fetchImpl)).toBe(
      `http://localhost/api/v1/live-sessions/game-summary?gameId=${CATALOG_GAME_ID}`
    );
    expect(summary).toEqual(SUMMARY);
  });

  it('reads the summary of a private game by privateGameId', async () => {
    const { client, fetchImpl } = clientAnswering(() =>
      json(200, { active: null, lastCompleted: null })
    );

    const summary = await client.getGamePlaySummary({ privateGameId: PRIVATE_GAME_ID });

    expect(readUrl(fetchImpl)).toBe(
      `http://localhost/api/v1/live-sessions/game-summary?privateGameId=${PRIVATE_GAME_ID}`
    );
    expect(summary).toEqual({ active: null, lastCompleted: null });
  });

  it('keeps the nulls of a completed game without start, winner or seats', async () => {
    const lastCompleted = {
      id: '66666666-6666-4666-8666-666666666666',
      completedAt: '2026-12-02T21:55:00Z',
      durationMinutes: null,
      players: [],
    };
    const { client } = clientAnswering(() => json(200, { active: null, lastCompleted }));

    const summary = await client.getGamePlaySummary({ gameId: CATALOG_GAME_ID });

    expect(summary.lastCompleted).toEqual(lastCompleted);
  });

  it('refuses a game in progress without its count of players', async () => {
    const { client } = clientAnswering(() =>
      json(200, {
        active: { id: SESSION_ID, status: 'InProgress', startedAt: null },
        lastCompleted: null,
      })
    );

    await expect(client.getGamePlaySummary({ gameId: CATALOG_GAME_ID })).rejects.toBeInstanceOf(
      SchemaValidationError
    );
  });

  it('refuses a player of a completed game without the winner flag', async () => {
    const { client } = clientAnswering(() =>
      json(200, {
        active: null,
        lastCompleted: {
          id: '66666666-6666-4666-8666-666666666666',
          completedAt: '2026-12-02T21:55:00Z',
          durationMinutes: 40,
          players: [{ userId: null, displayName: 'Giulia' }],
        },
      })
    );

    await expect(client.getGamePlaySummary({ gameId: CATALOG_GAME_ID })).rejects.toBeInstanceOf(
      SchemaValidationError
    );
  });

  it('refuses a game in progress with a negative count of players', async () => {
    const { client } = clientAnswering(() =>
      json(200, {
        active: { id: SESSION_ID, status: 'InProgress', startedAt: null, playerCount: -1 },
        lastCompleted: null,
      })
    );

    await expect(client.getGamePlaySummary({ gameId: CATALOG_GAME_ID })).rejects.toBeInstanceOf(
      SchemaValidationError
    );
  });

  it('refuses a player without the userId key: a guest is null, not absent', async () => {
    // The server writes `userId: null` for a guest. A missing key would make every player a guest, and the page
    // would never say «Tu».
    const { client } = clientAnswering(() =>
      json(200, {
        active: null,
        lastCompleted: {
          id: '66666666-6666-4666-8666-666666666666',
          completedAt: '2026-12-02T21:55:00Z',
          durationMinutes: 40,
          players: [{ displayName: 'Giulia', isWinner: false }],
        },
      })
    );

    await expect(client.getGamePlaySummary({ gameId: CATALOG_GAME_ID })).rejects.toBeInstanceOf(
      SchemaValidationError
    );
  });

  it('refuses a completed game without its players', async () => {
    const { client } = clientAnswering(() =>
      json(200, {
        active: null,
        lastCompleted: {
          id: '66666666-6666-4666-8666-666666666666',
          completedAt: '2026-12-02T21:55:00Z',
          durationMinutes: 40,
        },
      })
    );

    await expect(client.getGamePlaySummary({ gameId: CATALOG_GAME_ID })).rejects.toBeInstanceOf(
      SchemaValidationError
    );
  });

  it('a 401 (the client answers null) is a game never played, not a crash', async () => {
    const { client } = clientAnswering(() => json(401, { error: 'unauthorized' }));

    const summary = await client.getGamePlaySummary({ gameId: CATALOG_GAME_ID });

    expect(summary).toEqual({ active: null, lastCompleted: null });
  });

  it('throws NotFoundError for a private game that is not the caller’s', async () => {
    const { client } = clientAnswering(() =>
      json(404, { error: 'not_found', message: 'PrivateGame not found' })
    );

    await expect(
      client.getGamePlaySummary({ privateGameId: PRIVATE_GAME_ID })
    ).rejects.toBeInstanceOf(NotFoundError);
  });
});

describe('getRecentCompanions (#5315)', () => {
  it('reads the companions, guests with a null userId', async () => {
    const companions = [
      { userId: MARCO_ID, displayName: 'Marco', lastPlayedAt: '2026-12-10T18:00:00Z' },
      { userId: null, displayName: 'Giulia', lastPlayedAt: '2026-12-02T20:00:00Z' },
    ];
    const { client, fetchImpl } = clientAnswering(() => json(200, companions));

    const result = await client.getRecentCompanions();

    expect(readUrl(fetchImpl)).toBe('http://localhost/api/v1/live-sessions/recent-companions');
    expect(result).toEqual(companions);
  });

  it('a 401 (the client answers null) is no companion', async () => {
    const { client } = clientAnswering(() => json(401, { error: 'unauthorized' }));

    await expect(client.getRecentCompanions()).resolves.toEqual([]);
  });

  it('fails on a companion without a name instead of showing an empty chip', async () => {
    const { client } = clientAnswering(() =>
      json(200, [{ userId: null, lastPlayedAt: '2026-12-02T20:00:00Z' }])
    );

    await expect(client.getRecentCompanions()).rejects.toThrow();
  });
});
