/**
 * #4059 — `agentDefinitionsApi` rifiuta un id inutilizzabile PRIMA di interpolarlo nel path.
 *
 * Il difetto: la pagina di edit leggeva `params.id` da una Promise, otteneva `undefined`, e il
 * valore finiva nel path. Misurato con un id reale nella URL del browser:
 * `404 /api/v1/admin/agent-definitions/undefined`.
 *
 * Perché la guardia serve anche ora che la pagina è corretta: quel 404 era **indistinguibile**
 * da «questo id non esiste» — tanto che la pagina mostrava «Agent not found», cioè la diagnosi
 * sbagliata. Un 404 è un esito legittimo dell'API, un id assente è un difetto del chiamante, e
 * i due vanno separati prima della richiesta.
 *
 * Il caso `"undefined"` come **stringa** è il più importante: è quello che si ottiene
 * interpolando il valore, quindi un controllo di sola verità (`if (!id)`) non lo vedrebbe.
 */

import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi, beforeEach } from 'vitest';

import { server } from '@/__tests__/mocks/server';

import { agentDefinitionsApi } from '../agent-definitions.api';

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';

describe("agentDefinitionsApi — guardia sull'id (#4059)", () => {
  beforeEach(() => {
    // Qualunque chiamata di rete qui fa fallire il test: la guardia deve scattare prima, e il
    // setup rifiuta ogni richiesta che nessun handler prende (#5548).
    vi.restoreAllMocks();
  });

  const unusable: Array<[label: string, value: string]> = [
    ['la stringa letterale "undefined"', 'undefined'],
    ['la stringa letterale "null"', 'null'],
    ['una stringa vuota', ''],
    ['soli spazi', '   '],
  ];

  describe.each(unusable)('con %s', (_label, value) => {
    it('getById lancia e NON fa alcuna richiesta', async () => {
      const fetchSpy = vi.spyOn(globalThis, 'fetch');

      await expect(agentDefinitionsApi.getById(value)).rejects.toThrow(/id non utilizzabile/);
      expect(fetchSpy).not.toHaveBeenCalled();
    });

    it('update lancia e NON fa alcuna richiesta', async () => {
      const fetchSpy = vi.spyOn(globalThis, 'fetch');

      await expect(
        agentDefinitionsApi.update(value, {
          name: 'x',
          description: null,
          model: 'm',
          maxTokens: 1,
          temperature: 0,
          prompts: [],
          tools: [],
        } as unknown as Parameters<typeof agentDefinitionsApi.update>[1])
      ).rejects.toThrow(/id non utilizzabile/);
      expect(fetchSpy).not.toHaveBeenCalled();
    });

    it('delete lancia e NON fa alcuna richiesta', async () => {
      const fetchSpy = vi.spyOn(globalThis, 'fetch');

      await expect(agentDefinitionsApi.delete(value)).rejects.toThrow(/id non utilizzabile/);
      expect(fetchSpy).not.toHaveBeenCalled();
    });
  });

  it('il messaggio dice al chiamante cosa ha sbagliato, non solo che ha sbagliato', async () => {
    // Un «invalid id» non avrebbe risparmiato il giro di diagnosi che questo difetto è costato:
    // il messaggio deve nominare la causa vera, cioè il parametro di rotta non risolto.
    await expect(agentDefinitionsApi.getById('undefined')).rejects.toThrow(/use\(params\)/);
    await expect(agentDefinitionsApi.getById('undefined')).rejects.toThrow(/getById/);
  });

  it('un id plausibile NON viene rifiutato: la guardia non è un blocco generico', async () => {
    // 🔴 Il controllo di non-vacuità al rovescio, e serve: una guardia che rifiutasse *tutto*
    // passerebbe ogni test qui sopra e romperebbe l'applicazione.
    //
    // ⚠️ Una spia su `globalThis.fetch` qui non vede nulla: `HttpClient` lega `fetchImpl` nel
    // costruttore, e `httpClient` è un singleton creato all'import del modulo. Un handler MSW sta
    // sotto quel `fetch` legato, quindi registra la richiesta. Prima di #5548 la richiesta andava
    // alla rete vera, e si poteva controllare solo il motivo del fallimento. L'handler risponde
    // 200, quindi `getById` si risolve: l'id ha superato la guardia ed è arrivato al server.
    const requested: string[] = [];
    server.use(
      http.get(`${API_BASE}/api/v1/admin/agent-definitions/:id`, ({ request, params }) => {
        requested.push(`${request.method} ${new URL(request.url).pathname}`);
        return HttpResponse.json({ id: params.id });
      })
    );

    const outcome = await agentDefinitionsApi
      .getById('4496601f-060d-48ce-bdf0-5c3567a33acf')
      .then(() => null)
      .catch((error: unknown) => (error instanceof Error ? error.message : String(error)));

    expect(requested).toEqual([
      'GET /api/v1/admin/agent-definitions/4496601f-060d-48ce-bdf0-5c3567a33acf',
    ]);
    // Più forte di «non rifiutato con "id non utilizzabile"»: non rifiutato affatto.
    expect(outcome).toBeNull();
  });
});
