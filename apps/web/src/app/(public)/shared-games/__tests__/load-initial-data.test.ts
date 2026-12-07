/**
 * La lettura del catalogo sul server di `/shared-games`: quando un errore si tollera e quando risale
 * (#5253, lo stesso difetto che #4387 ha corretto su `/pricing`).
 *
 * La pagina è ISR (`revalidate = 60`). A runtime ogni rigenerazione ha già una pagina precedente: se
 * la lettura del catalogo fallisce e l'errore risale, Next tiene quella e riprova. Se invece l'errore
 * viene ingoiato, la resa «riesce» senza giochi, e Next mette in cache, al posto della pagina buona,
 * un catalogo vuoto: misurato sullo stack locale, 298 KB con i giochi contro 39 KB senza, anche dopo
 * il ritorno dell'API. Le categorie (la mappa del filtro per genere) seguono la stessa regola; i
 * contributori, decorativi, si tollerano sempre.
 *
 * Qui l'ambiente arriva come parametro. Il default `process.env` e il collegamento di `page.tsx` li
 * prova `load-initial-data.server.test.ts`, in ambiente node.
 */

import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { server } from '@/__tests__/mocks/server';

import { loadInitialData } from '../load-initial-data';
import {
  CATALOG,
  CATEGORY,
  CATEGORIES_URL,
  CONTRIBUTOR,
  CONTRIBUTORS_URL,
  GAMES_URL,
  fail500,
  serveAll,
} from './shared-games-fixtures';

/** Il server di produzione: `next start` o il server standalone dell'immagine. */
const RUNTIME = { NODE_ENV: 'production', NEXT_PHASE: 'phase-production-server' };
const BUILD = { NODE_ENV: 'production', NEXT_PHASE: 'phase-production-build' };
const DEVELOPMENT = { NODE_ENV: 'development', NEXT_PHASE: 'phase-development-server' };

/** L'errore della lettura del catalogo, non di una delle altre due (che contengono lo stesso prefisso). */
const CATALOG_ERROR = /shared-games\?.*pageSize=100.* failed with status 500/;
const CATEGORIES_ERROR = /shared-games\/categories failed with status 500/;

describe('loadInitialData — gli errori della lettura sul server (#5253)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('a runtime in produzione un catalogo illeggibile fa risalire l’errore: Next tiene l’ultima pagina buona', async () => {
    serveAll();
    server.use(http.get(GAMES_URL, fail500));

    await expect(loadInitialData(RUNTIME)).rejects.toThrow(CATALOG_ERROR);
  });

  it('a runtime in produzione, anche senza NEXT_PHASE, l’errore del catalogo risale', async () => {
    serveAll();
    server.use(http.get(GAMES_URL, fail500));

    await expect(loadInitialData({ NODE_ENV: 'production' })).rejects.toThrow(CATALOG_ERROR);
  });

  it('a runtime in produzione categorie illeggibili fanno risalire l’errore: una mappa vuota renderebbe muto il filtro per genere', async () => {
    serveAll();
    server.use(http.get(CATEGORIES_URL, fail500));

    await expect(loadInitialData(RUNTIME)).rejects.toThrow(CATEGORIES_ERROR);
  });

  it('durante la build catalogo e categorie illeggibili si tollerano: l’API non c’è, e la build non deve cadere', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    serveAll();
    server.use(http.get(GAMES_URL, fail500), http.get(CATEGORIES_URL, fail500));

    const data = await loadInitialData(BUILD);

    expect(data.initial).toBeNull();
    expect(data.categories).toEqual([]);
    expect(data.contributors).toEqual([CONTRIBUTOR]);
    // Il motivo resta scritto nel log della build, una riga per lettura.
    expect(warn).toHaveBeenCalledWith(expect.stringMatching(CATALOG_ERROR));
    expect(warn).toHaveBeenCalledWith(expect.stringMatching(CATEGORIES_ERROR));
  });

  it('in sviluppo un catalogo illeggibile si tollera: la pagina si apre anche con l’API spenta', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    serveAll();
    server.use(http.get(GAMES_URL, fail500));

    await expect(loadInitialData(DEVELOPMENT)).resolves.toMatchObject({ initial: null });
  });

  it('a runtime in produzione contributori illeggibili si tollerano, e catalogo e categorie arrivano', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    serveAll();
    server.use(http.get(CONTRIBUTORS_URL, fail500));

    const data = await loadInitialData(RUNTIME);

    expect(data.initial?.items.map(g => g.title)).toEqual(['Catan']);
    expect(data.categories).toEqual([CATEGORY]);
    expect(data.contributors).toEqual([]);
    // Il degrado non resta muto.
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('top-contributors'));
  });

  it('tre letture riuscite portano catalogo, contributori e categorie, senza avvisi', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    serveAll();

    const data = await loadInitialData(RUNTIME);

    expect(data.initial?.total).toBe(CATALOG.total);
    expect(data.initial?.items.map(g => g.title)).toEqual(['Catan']);
    expect(data.contributors).toEqual([CONTRIBUTOR]);
    expect(data.categories).toEqual([CATEGORY]);
    expect(warn).not.toHaveBeenCalled();
  });
});
