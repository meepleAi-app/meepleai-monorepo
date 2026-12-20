/**
 * libraryClient.getLibraryHome — la libreria come home (#5464, tappa 4 di #5297).
 *
 * Il client vero sopra un `fetch` finto: l'indirizzo letto, la tinta che il server può mandare e che il client non
 * conosce (Terracotta, non un errore), la data dell'ultima partita con e senza offset (System.Text.Json manda l'una o
 * l'altra), i campi che possono mancare (copertina, numero di giocatori).
 */

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { resetAllCircuits } from '../../core/circuitBreaker';
import { SchemaValidationError } from '../../core/errors';
import { HttpClient } from '../../core/httpClient';
import { globalRequestCache } from '../../core/requestCache';
import { LibraryHomeResponseSchema, parseLastCompleted } from '../../schemas/library-home.schemas';
import { createLibraryClient } from '../libraryClient';

const CATALOG_ID = '11111111-1111-4111-8111-111111111111';
const PRIVATE_ID = '22222222-2222-4222-8222-222222222222';

function game(overrides: Record<string, unknown> = {}) {
  return {
    gameId: CATALOG_ID,
    isPrivate: false,
    title: 'Wingspan',
    tint: 'Bosco',
    coverUrl: 'https://cdn.example.com/wingspan.jpg',
    minPlayers: 1,
    maxPlayers: 5,
    rulesReady: true,
    lastCompletedAt: '2026-12-02T20:15:00Z',
    inProgress: false,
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
  const client = createLibraryClient({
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

describe('LibraryHomeResponseSchema', () => {
  it('una tinta sconosciuta è Terracotta, non un errore', () => {
    const parsed = LibraryHomeResponseSchema.parse({ games: [game({ tint: 'Fucsia' })] });

    expect(parsed.games[0]?.tint).toBe('Terracotta');
  });

  it('una tinta mancante è Terracotta', () => {
    const { tint: _tint, ...withoutTint } = game();

    const parsed = LibraryHomeResponseSchema.parse({ games: [withoutTint] });

    expect(parsed.games[0]?.tint).toBe('Terracotta');
  });

  it("l'ultima partita si legge con l'offset, con la Z e anche senza nessuno dei due", () => {
    for (const lastCompletedAt of [
      '2026-12-02T20:15:00Z',
      '2026-12-02T21:15:00+01:00',
      '2026-12-02T20:15:00.1234567',
    ]) {
      const parsed = LibraryHomeResponseSchema.safeParse({ games: [game({ lastCompletedAt })] });

      expect(parsed.success, lastCompletedAt).toBe(true);
    }
  });

  it('copertina e numero di giocatori possono mancare', () => {
    const parsed = LibraryHomeResponseSchema.parse({
      games: [game({ coverUrl: null, minPlayers: null, maxPlayers: null, lastCompletedAt: null })],
    });

    expect(parsed.games[0]).toMatchObject({
      coverUrl: null,
      minPlayers: null,
      maxPlayers: null,
      lastCompletedAt: null,
    });
  });

  it('un gioco senza `rulesReady` è fuori contratto: non si indovina «pronte»', () => {
    const { rulesReady: _rulesReady, ...withoutRules } = game();

    expect(LibraryHomeResponseSchema.safeParse({ games: [withoutRules] }).success).toBe(false);
  });
});

describe('parseLastCompleted', () => {
  it('null resta null', () => {
    expect(parseLastCompleted(null)).toBeNull();
  });

  it('una stringa che non è una data non lancia: vale «mai giocato»', () => {
    expect(parseLastCompleted('non è una data')).toBeNull();
  });

  it('una data con offset è lo stesso istante della sua forma UTC', () => {
    expect(parseLastCompleted('2026-12-02T21:15:00+01:00')?.getTime()).toBe(
      parseLastCompleted('2026-12-02T20:15:00Z')?.getTime()
    );
  });
});

describe('libraryClient.getLibraryHome', () => {
  it('legge /api/v1/library/home e restituisce i giochi, del catalogo e privati', async () => {
    const { client, fetchImpl } = clientAnswering(() =>
      json(200, {
        games: [
          game(),
          game({
            gameId: PRIVATE_ID,
            isPrivate: true,
            title: 'Draghi di casa',
            tint: 'Terracotta',
            coverUrl: null,
            rulesReady: false,
            lastCompletedAt: null,
          }),
        ],
      })
    );

    const result = await client.getLibraryHome();

    expect(String(fetchImpl.mock.calls[0]?.[0])).toBe('http://localhost/api/v1/library/home');
    expect(result.games).toHaveLength(2);
    expect(result.games[0]).toMatchObject({ gameId: CATALOG_ID, isPrivate: false, tint: 'Bosco' });
    expect(result.games[1]).toMatchObject({
      gameId: PRIVATE_ID,
      isPrivate: true,
      coverUrl: null,
      rulesReady: false,
    });
  });

  it('una tinta sconosciuta nella risposta diventa Terracotta', async () => {
    const { client } = clientAnswering(() => json(200, { games: [game({ tint: 'Fucsia' })] }));

    const result = await client.getLibraryHome();

    expect(result.games[0]?.tint).toBe('Terracotta');
  });

  it('una libreria vuota è un elenco vuoto', async () => {
    const { client } = clientAnswering(() => json(200, { games: [] }));

    await expect(client.getLibraryHome()).resolves.toEqual({ games: [] });
  });

  it('un 401 (senza sessione) non è una libreria vuota: lancia', async () => {
    const { client } = clientAnswering(() => new Response(null, { status: 401 }));

    await expect(client.getLibraryHome()).rejects.toThrow(/no data/);
  });

  it('un 204 (senza corpo) non è una libreria vuota: lancia', async () => {
    const { client } = clientAnswering(() => new Response(null, { status: 204 }));

    await expect(client.getLibraryHome()).rejects.toThrow(/no data/);
  });

  it('una risposta fuori contratto è un errore di schema, non una griglia con dati inventati', async () => {
    const { client } = clientAnswering(() => json(200, { games: [game({ isPrivate: 'sì' })] }));

    await expect(client.getLibraryHome()).rejects.toBeInstanceOf(SchemaValidationError);
  });
});
