/**
 * gameToolkitClient — il punteggio dei toolkit di un gioco, per il default del foglio «Chi gioca?» (#5315).
 *
 * Il client vero sopra un `fetch` finto: l'indirizzo letto per un gioco del catalogo e per un gioco privato, la parte del
 * `GameToolkitDto` che arriva (il modello di punteggio, null per un toolkit che non ne ha), e cosa diventa un 401.
 */

import { beforeEach, describe, expect, it, vi } from 'vitest';

import { resetAllCircuits } from '../../core/circuitBreaker';
import { SchemaValidationError } from '../../core/errors';
import { HttpClient } from '../../core/httpClient';
import { globalRequestCache } from '../../core/requestCache';
import { createGameToolkitClient } from '../gameToolkitClient';

const GAME_ID = '22222222-2222-4222-8222-222222222222';
const PRIVATE_GAME_ID = '33333333-3333-4333-8333-333333333333';

/** Un `GameToolkitDto` come lo scrive il server, con i campi che il foglio non legge. */
function toolkitDto(overrides: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: '66666666-6666-4666-8666-666666666666',
    gameId: GAME_ID,
    privateGameId: null,
    name: 'Wingspan',
    version: 2,
    createdByUserId: '77777777-7777-4777-8777-777777777777',
    isPublished: true,
    overridesTurnOrder: false,
    overridesScoreboard: true,
    overridesDiceSet: false,
    createdAt: '2026-12-01T10:00:00Z',
    updatedAt: '2026-12-01T10:00:00Z',
    diceTools: [],
    cardTools: [],
    timerTools: [],
    counterTools: [],
    userDicePresets: [],
    scoringTemplate: { dimensions: ['Uccelli', 'Uova'], defaultUnit: 'pt', scoreType: 'Points' },
    turnTemplate: null,
    stateTemplate: null,
    agentConfig: null,
    templateStatus: 'Draft',
    isTemplate: false,
    reviewNotes: null,
    reviewedByUserId: null,
    reviewedAt: null,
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
  const client = createGameToolkitClient({
    httpClient: new HttpClient({ baseUrl: 'http://localhost', fetchImpl: fetchImpl as never }),
  });
  return { client, fetchImpl };
}

beforeEach(() => {
  globalRequestCache.clear();
  resetAllCircuits();
});

describe('getToolkitScoringByGame / getToolkitScoringByPrivateGame (#5315)', () => {
  it('reads the toolkits of a catalog game and keeps publication and scoring template', async () => {
    const { client, fetchImpl } = clientAnswering(() =>
      json(200, [toolkitDto(), toolkitDto({ isPublished: false, scoringTemplate: null })])
    );

    const result = await client.getToolkitScoringByGame(GAME_ID);

    expect(String(fetchImpl.mock.calls[0]?.[0])).toBe(
      `http://localhost/api/v1/game-toolkits/by-game/${GAME_ID}`
    );
    expect(result).toEqual([
      {
        isPublished: true,
        scoringTemplate: { dimensions: ['Uccelli', 'Uova'], defaultUnit: 'pt' },
      },
      { isPublished: false, scoringTemplate: null },
    ]);
  });

  it('reads the toolkits of a private game from its own route', async () => {
    const { client, fetchImpl } = clientAnswering(() =>
      json(200, [toolkitDto({ gameId: null, privateGameId: PRIVATE_GAME_ID, isPublished: false })])
    );

    const result = await client.getToolkitScoringByPrivateGame(PRIVATE_GAME_ID);

    expect(String(fetchImpl.mock.calls[0]?.[0])).toBe(
      `http://localhost/api/v1/game-toolkits/by-private-game/${PRIVATE_GAME_ID}`
    );
    expect(result).toEqual([
      {
        isPublished: false,
        scoringTemplate: { dimensions: ['Uccelli', 'Uova'], defaultUnit: 'pt' },
      },
    ]);
  });

  it('a 401 (the client answers null) is no toolkit', async () => {
    const { client } = clientAnswering(() => json(401, { error: 'unauthorized' }));

    await expect(client.getToolkitScoringByGame(GAME_ID)).resolves.toEqual([]);
  });

  it('a 401 on a private game is no toolkit as well', async () => {
    const { client } = clientAnswering(() => json(401, { error: 'unauthorized' }));

    await expect(client.getToolkitScoringByPrivateGame(PRIVATE_GAME_ID)).resolves.toEqual([]);
  });

  it('refuses a toolkit whose scoring template has no unit instead of inventing one', async () => {
    const { client } = clientAnswering(() =>
      json(200, [toolkitDto({ scoringTemplate: { dimensions: ['Uccelli'], scoreType: 'Points' } })])
    );

    await expect(client.getToolkitScoringByGame(GAME_ID)).rejects.toBeInstanceOf(
      SchemaValidationError
    );
  });
});
