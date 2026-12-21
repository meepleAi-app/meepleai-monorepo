/**
 * La lettura dei piani sul server di `/pricing`: quando un errore si tollera e quando risale (#4387).
 *
 * La pagina è ISR (`revalidate = 60`). A runtime ogni rigenerazione ha già una pagina precedente:
 * se la lettura fallisce e l'errore risale, Next tiene quella e riprova. Se invece l'errore viene
 * ingoiato, la resa «riesce» senza piani, e Next mette in cache, al posto della pagina buona, una
 * pagina senza le card di Free e Premium. Un errore si tollera solo dove una pagina precedente non
 * c'è: durante la build, quando l'API non è raggiungibile, e in sviluppo.
 */

import { http, HttpResponse } from 'msw';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { server } from '@/__tests__/mocks/server';

import { loadInitialTiers } from '../load-initial-tiers';

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';
const TIERS_URL = `${API_BASE}/api/v1/tiers`;

const FREE = {
  name: 'free',
  displayName: 'Free',
  maxAgentQueriesPerDay: 7,
  maxLibraryGames: 4,
  maxPrivateGames: 2,
};

/** Il server di produzione: `next start` o il server standalone dell'immagine. */
const RUNTIME = { NODE_ENV: 'production', NEXT_PHASE: 'phase-production-server' };

function failWith500(): void {
  server.use(http.get(TIERS_URL, () => HttpResponse.json({ error: 'boom' }, { status: 500 })));
}

describe('loadInitialTiers — gli errori della lettura sul server (#4387)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('a runtime in produzione l’errore risale: Next tiene l’ultima pagina buona e riprova', async () => {
    failWith500();

    await expect(loadInitialTiers(RUNTIME)).rejects.toThrow('/api/v1/tiers');
  });

  it('a runtime in produzione, anche senza NEXT_PHASE, l’errore risale', async () => {
    failWith500();

    await expect(loadInitialTiers({ NODE_ENV: 'production' })).rejects.toThrow('/api/v1/tiers');
  });

  it('durante la build l’errore si tollera: l’API non c’è, e la build non deve cadere', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    failWith500();

    await expect(
      loadInitialTiers({ NODE_ENV: 'production', NEXT_PHASE: 'phase-production-build' })
    ).resolves.toBeNull();
    // Il motivo resta scritto nel log della build.
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('/api/v1/tiers'));
  });

  it('in sviluppo l’errore si tollera: la pagina si apre anche con l’API spenta', async () => {
    vi.spyOn(console, 'warn').mockImplementation(() => {});
    failWith500();

    await expect(
      loadInitialTiers({ NODE_ENV: 'development', NEXT_PHASE: 'phase-development-server' })
    ).resolves.toBeNull();
  });

  it('una lettura riuscita porta i piani e l’ora della risposta', async () => {
    server.use(http.get(TIERS_URL, () => HttpResponse.json([FREE])));
    const before = Date.now();

    const initial = await loadInitialTiers(RUNTIME);

    expect(initial?.tiers).toEqual([FREE]);
    expect(initial?.fetchedAt).toBeGreaterThanOrEqual(before);
    expect(initial?.fetchedAt).toBeLessThanOrEqual(Date.now());
  });
});
