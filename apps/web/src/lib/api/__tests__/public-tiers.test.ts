/**
 * getPublicTiers — la lettura anonima dei limiti dei piani per `/pricing` (#4387).
 *
 * La rotta non dipende dalla sessione, e il cookie di una sessione che il backend ferma o rifiuta
 * (email non verificata a grazia scaduta → 403, impersonificazione scaduta → 401) faceva di
 * `/pricing` una pagina d'errore. Le credenziali sono `omit` sempre, anche se il chiamante chiede
 * altro.
 */

import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';

import { server } from '@/__tests__/mocks/server';

import { getPublicTiers, PUBLIC_TIERS_PATH } from '../public-tiers';

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';
const TIERS_URL = `${API_BASE}${PUBLIC_TIERS_PATH}`;

const FREE = {
  name: 'free',
  displayName: 'Free',
  maxAgentQueriesPerDay: 7,
  maxLibraryGames: 4,
  maxPrivateGames: 2,
};

describe('getPublicTiers (#4387)', () => {
  it('non manda il cookie, neanche se il chiamante chiede `include`', async () => {
    const credentials: RequestCredentials[] = [];
    server.use(
      http.get(TIERS_URL, ({ request }) => {
        credentials.push(request.credentials);
        return HttpResponse.json([FREE]);
      })
    );

    await expect(getPublicTiers({ credentials: 'include' })).resolves.toEqual([FREE]);
    expect(credentials).toEqual(['omit']);
  });

  it('una risposta non 2xx è un errore, non una lista vuota', async () => {
    server.use(http.get(TIERS_URL, () => HttpResponse.json({ error: 'boom' }, { status: 403 })));

    await expect(getPublicTiers()).rejects.toThrow(/status 403/);
  });
});
