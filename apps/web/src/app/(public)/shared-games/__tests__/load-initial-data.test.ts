/**
 * La lettura del catalogo sul server di `/shared-games`: quando un errore si tollera e quando risale
 * (#5253, lo stesso difetto che #4387 ha corretto su `/pricing`).
 *
 * La pagina è ISR (`revalidate = 60`). A runtime ogni rigenerazione ha già una pagina precedente: se
 * la lettura del catalogo fallisce e l'errore risale, Next tiene quella e riprova. Se invece l'errore
 * viene ingoiato, la resa «riesce» senza giochi, e Next mette in cache, al posto della pagina buona,
 * un catalogo vuoto: misurato sullo stack locale, 298 KB con i giochi contro 39 KB senza, anche dopo
 * il ritorno dell'API. Contributori e categorie sono di contorno: una loro lettura fallita si tollera
 * sempre, altrimenti un endpoint accessorio rotto fermerebbe per sempre l'aggiornamento del catalogo.
 */

import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { server } from '@/__tests__/mocks/server';

import { loadInitialData } from '../load-initial-data';

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';
const GAMES_URL = `${API_BASE}/api/v1/shared-games`;
const CONTRIBUTORS_URL = `${API_BASE}/api/v1/shared-games/top-contributors`;
const CATEGORIES_URL = `${API_BASE}/api/v1/shared-games/categories`;

const CATALOG = { items: [], total: 0, page: 1, pageSize: 100 };
const CONTRIBUTOR = {
  userId: '11111111-1111-4111-8111-111111111111',
  displayName: 'Ada',
  avatarUrl: null,
  totalSessions: 3,
  totalWins: 1,
  score: 7,
};
const CATEGORY = {
  id: '22222222-2222-4222-8222-222222222222',
  name: 'Strategia',
  slug: 'strategia',
};

/** Il server di produzione: `next start` o il server standalone dell'immagine. */
const RUNTIME = { NODE_ENV: 'production', NEXT_PHASE: 'phase-production-server' };
const BUILD = { NODE_ENV: 'production', NEXT_PHASE: 'phase-production-build' };
const DEVELOPMENT = { NODE_ENV: 'development', NEXT_PHASE: 'phase-development-server' };

const fail500 = () => HttpResponse.json({ error: 'boom' }, { status: 500 });

/** Le tre letture riuscite; ogni test rompe quella che gli serve. */
function serveAll(): void {
  server.use(
    http.get(CONTRIBUTORS_URL, () => HttpResponse.json([CONTRIBUTOR])),
    http.get(CATEGORIES_URL, () => HttpResponse.json([CATEGORY])),
    http.get(GAMES_URL, () => HttpResponse.json(CATALOG))
  );
}

describe('loadInitialData — gli errori della lettura sul server (#5253)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('a runtime in produzione un catalogo illeggibile fa risalire l’errore: Next tiene l’ultima pagina buona', async () => {
    serveAll();
    server.use(http.get(GAMES_URL, fail500));

    await expect(loadInitialData(RUNTIME)).rejects.toThrow('/api/v1/shared-games');
  });

  it('a runtime in produzione, anche senza NEXT_PHASE, l’errore del catalogo risale', async () => {
    serveAll();
    server.use(http.get(GAMES_URL, fail500));

    await expect(loadInitialData({ NODE_ENV: 'production' })).rejects.toThrow(
      '/api/v1/shared-games'
    );
  });

  it('durante la build un catalogo illeggibile si tollera: l’API non c’è, e la build non deve cadere', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    serveAll();
    server.use(http.get(GAMES_URL, fail500));

    const data = await loadInitialData(BUILD);

    expect(data.initial).toBeNull();
    expect(data.contributors).toEqual([CONTRIBUTOR]);
    // Il motivo resta scritto nel log della build.
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('/api/v1/shared-games'));
  });

  it('in sviluppo un catalogo illeggibile si tollera: la pagina si apre anche con l’API spenta', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    serveAll();
    server.use(http.get(GAMES_URL, fail500));

    await expect(loadInitialData(DEVELOPMENT)).resolves.toMatchObject({ initial: null });
  });

  it('a runtime in produzione contributori e categorie illeggibili si tollerano, e il catalogo arriva', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    serveAll();
    server.use(http.get(CONTRIBUTORS_URL, fail500), http.get(CATEGORIES_URL, fail500));

    const data = await loadInitialData(RUNTIME);

    expect(data.initial).toEqual(CATALOG);
    expect(data.contributors).toEqual([]);
    expect(data.categories).toEqual([]);
    // Due avvisi, uno per lettura: il degrado non resta muto.
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('top-contributors'));
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('categories'));
  });

  it('tre letture riuscite portano catalogo, contributori e categorie, senza avvisi', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    serveAll();

    const data = await loadInitialData(RUNTIME);

    expect(data).toEqual({ initial: CATALOG, contributors: [CONTRIBUTOR], categories: [CATEGORY] });
    expect(warn).not.toHaveBeenCalled();
  });
});
