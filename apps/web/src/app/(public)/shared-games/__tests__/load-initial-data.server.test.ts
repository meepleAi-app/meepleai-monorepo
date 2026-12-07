/**
 * #5253, quello che `load-initial-data.test.ts` non vede perché passa l'ambiente come parametro:
 * - il default `env = process.env` della lettura;
 * - che `page.tsx` usi davvero la lettura, e senza un ambiente forzato.
 *
 * Sotto jsdom un `NODE_ENV=production` fa credere a `getApiBase()` di essere nel browser, e l'URL
 * diventa relativo: i gestori qui hanno il jolly `*` davanti al percorso, così lo prendono comunque.
 * Ogni asserzione sull'errore chiede quello della risposta 500 del catalogo, non un errore qualunque:
 * se l'URL sfuggisse al doppio, l'errore sarebbe un altro e il test lo direbbe. (L'ambiente node non
 * è usabile: il setup globale di vitest tocca `window` e `Range`.)
 */

import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { server } from '@/__tests__/mocks/server';

import { loadInitialData } from '../load-initial-data';
import SharedGamesPage from '../page';
import { CATALOG, CATEGORY, CONTRIBUTOR, fail500 } from './shared-games-fixtures';

const CATALOG_ERROR = /shared-games\?.*pageSize=100.* failed with status 500/;

/** Come `serveAll`, ma per qualunque origine: con l'URL relativo la richiesta non porta l'API_BASE. */
function serveAllAnyOrigin(
  catalog: Parameters<typeof http.get>[1] = () => HttpResponse.json(CATALOG)
): void {
  server.use(
    http.get('*/api/v1/shared-games/top-contributors', () => HttpResponse.json([CONTRIBUTOR])),
    http.get('*/api/v1/shared-games/categories', () => HttpResponse.json([CATEGORY])),
    http.get('*/api/v1/shared-games', catalog)
  );
}

describe('/shared-games sul server, con l’ambiente vero del processo (#5253)', () => {
  afterEach(() => {
    vi.unstubAllEnvs();
    vi.restoreAllMocks();
  });

  it('il default dell’ambiente è process.env: in produzione l’errore del catalogo risale', async () => {
    vi.stubEnv('NODE_ENV', 'production');
    vi.stubEnv('NEXT_PHASE', 'phase-production-server');
    serveAllAnyOrigin(fail500);

    await expect(loadInitialData()).rejects.toThrow(CATALOG_ERROR);
  });

  it('con process.env in fase di build l’errore si tollera', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    vi.stubEnv('NODE_ENV', 'production');
    vi.stubEnv('NEXT_PHASE', 'phase-production-build');
    serveAllAnyOrigin(fail500);

    await expect(loadInitialData()).resolves.toMatchObject({ initial: null });
    expect(warn).toHaveBeenCalledWith(expect.stringMatching(CATALOG_ERROR));
  });

  it('la pagina usa la lettura: in produzione un catalogo illeggibile fa fallire la resa, non la mette in cache vuota', async () => {
    vi.stubEnv('NODE_ENV', 'production');
    vi.stubEnv('NEXT_PHASE', 'phase-production-server');
    serveAllAnyOrigin(fail500);

    await expect(SharedGamesPage()).rejects.toThrow(CATALOG_ERROR);
  });
});
