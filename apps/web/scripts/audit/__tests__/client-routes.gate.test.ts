/**
 * Gate: ogni chiamata del frontend (`src/**`) a `/api/v…` corrisponde a una rotta che il backend
 * registra, con quel verbo (#4752, forma di #3954).
 *
 * Il caso che lo ha fatto nascere: «Aggiungi partita» faceva `POST /api/v1/games/{id}/sessions`, e il
 * backend registra su quel percorso solo il `GET`. Un confronto per percorso non lo vede, e un 405 non
 * lascia traccia in nessun log di chi guarda le pagine.
 *
 * Si leggono i client (`.get/.post/…`) e le chiamate dirette (`fetch`, `EventSource`, `XMLHttpRequest`)
 * di tutto `src/`, non solo di `lib/api`: la chat di prova dell'agente (#5516) e il caricamento
 * dell'avatar facevano `fetch` a rotte inesistenti, e il gate non li vedeva.
 *
 * Il gate è un cricchetto: `client-routes-baseline.json` elenca i candidati noti, ciascuno con il motivo
 * per cui resta. Fallisce per una voce NUOVA e per una voce che non serve più, così l'elenco può solo
 * accorciarsi.
 *
 * Limiti dell'estrattore: vedi `client-routes.ts`. Le rotte vengono da `extractApiEndpoints`.
 */

import { readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

import { describe, expect, it } from 'vitest';

import {
  compareCallsToEndpoints,
  extractClientCallsFromDir,
  mismatchKey,
  type Mismatch,
} from '../client-routes';
import { extractApiEndpoints } from '../extract-api-endpoints';

const here = path.dirname(fileURLToPath(import.meta.url));
const webRoot = path.resolve(here, '../../..');

/** Una voce del baseline: la chiamata, perché resta, e la issue che la chiude (DoD 4 di #3954). */
type BaselineEntry = { call: string; reason: string; issue: string };
type BaselineFile = { wrongVerb: BaselineEntry[]; unknownPath: BaselineEntry[] };
type Baseline = { wrongVerb: string[]; unknownPath: string[] };

const baselineFile: BaselineFile = JSON.parse(
  readFileSync(path.join(here, '../client-routes-baseline.json'), 'utf8')
);
const baseline: Baseline = {
  wrongVerb: baselineFile.wrongVerb.map(e => e.call),
  unknownPath: baselineFile.unknownPath.map(e => e.call),
};

// Oltre a Routing/ ci sono rotte vere in BoundedContexts/*/Routing (KbQuality, GameManagement).
const endpoints = extractApiEndpoints(path.resolve(webRoot, '../api/src/Api'), [
  'Routing',
  'BoundedContexts',
]);
const calls = extractClientCallsFromDir(path.join(webRoot, 'src'), webRoot);
const mismatches = compareCallsToEndpoints(calls, endpoints);

const keysOf = (kind: Mismatch['kind']): string[] =>
  mismatches
    .filter(m => m.kind === kind)
    .map(mismatchKey)
    .sort();

const BASELINE_LIST: Record<Mismatch['kind'], keyof Baseline> = {
  'wrong-verb': 'wrongVerb',
  'unknown-path': 'unknownPath',
};

/** Dove cade la chiamata nel baseline, se in una lista che non è quella del suo rilievo di oggi. */
const movedHint = (kind: Mismatch['kind'], key: string): string => {
  const wasIn = (Object.keys(BASELINE_LIST) as Mismatch['kind'][]).find(
    other => other !== kind && baseline[BASELINE_LIST[other]].includes(key)
  );
  if (!wasIn) return '';
  return (
    `  [la voce è già in "${BASELINE_LIST[wasIn]}": ` +
    (kind === 'wrong-verb'
      ? 'il percorso ora esiste, ma con un altro verbo'
      : 'il percorso non è più registrato con nessun verbo') +
    `; spostala in "${BASELINE_LIST[kind]}" nel baseline]`
  );
};

const describeNew = (kind: Mismatch['kind'], keys: string[]): string =>
  keys
    .map(key => {
      const m = mismatches.find(x => x.kind === kind && mismatchKey(x) === key)!;
      const registered =
        m.registeredMethods.length > 0
          ? ` (sul percorso il backend registra: ${m.registeredMethods.join(', ')})`
          : '';
      return `  ${key}${registered}  <- ${m.file}:${m.line}${movedHint(kind, key)}`;
    })
    .join('\n');

describe('chiamate dei client e rotte del backend', () => {
  it('il confronto vede qualcosa da entrambe le parti', () => {
    // Un estrattore cieco (cartella sbagliata, rotte non lette) farebbe sembrare ogni chiamata
    // «sconosciuta»: il cricchetto resterebbe verde per le voci già note e rosso per tutte le altre,
    // ma nessun difetto nuovo si distinguerebbe. Qui si verifica che la maggioranza combaci.
    expect(calls.length).toBeGreaterThan(0);
    expect(endpoints.length).toBeGreaterThan(0);
    expect(mismatches.length).toBeLessThan(calls.length / 2);
  });

  it('registra le rotte vere di BoundedContexts con il loro prefisso', () => {
    // Con la sola radice Routing, una chiamata a `/admin/kb/docs/{id}/evaluations` o a `/games/search`
    // risultava «sconosciuta» benché la rotta esista: falsi positivi che spingono a gonfiare il baseline.
    // `AdminKbQualityEndpoints` dichiara `var group = app` e va a capo prima di `.MapGroup(...)`: se
    // l'estrattore perde il gruppo, le tre rotte escono come `POST /api/v1` e `GET /api/v1/{evaluationId}`.
    // Una sola rotta letta da `BoundedContexts/` non lo proverebbe: `/games/search` basta da sola.
    const registered = new Set(endpoints.map(e => `${e.method} ${e.path}`));
    const evaluations = '/api/v1/admin/kb/docs/{docId:guid}/evaluations';

    expect(registered).toContain(`POST ${evaluations}`);
    expect(registered).toContain(`GET ${evaluations}`);
    expect(registered).toContain(`GET ${evaluations}/{evaluationId:guid}`);
    expect(registered).toContain('GET /api/v1/games/search');
  });

  it('registra le rotte dei sottogruppi passati fra metodi e delle catene', () => {
    // #3954: erano i falsi positivi del baseline. Un sottogruppo passato a un metodo privato perdeva
    // il prefisso (`POST /api/v1/compare`), una registrazione in catena senza variabile non usciva.
    const registered = new Set(endpoints.map(e => `${e.method} ${e.path} ${e.auth}`));

    for (const route of [
      'POST /api/v1/games/{gameId:guid}/document-collections authenticated',
      'DELETE /api/v1/games/{gameId:guid}/document-collections/{collectionId:guid}/documents/{documentId:guid} authenticated',
      'POST /api/v1/admin/rag-executions/compare admin',
      'GET /api/v1/admin/rag-pipeline/strategies/ admin',
      'GET /api/v1/integrations/slack/connect authenticated',
      'POST /api/v1/admin/kb/cache/clear admin',
      'GET /api/v1/admin/llm/budget/usage admin',
      'GET /api/v1/admin/testing/accessibility admin',
      'GET /api/v1/admin/testing/performance admin',
      'GET /api/v1/admin/testing/e2e admin',
    ]) {
      expect(registered).toContain(route);
    }
  });

  it('nessuna rotta estratta comincia con un parametro', () => {
    // È la firma di un prefisso perso: nessuna rotta vera comincia con `/api/v1/{…}`, e il jolly del
    // parametro assorbirebbe in silenzio qualunque chiamata con quella forma. Prima si scartavano;
    // ora si risolvono, e una che torna è un difetto dell'estrattore da correggere.
    expect(
      endpoints
        .filter(e => /^\/api\/v\d+\/\{/.test(e.path))
        .map(e => `${e.method} ${e.path} <- ${e.file}:${e.line}`)
    ).toEqual([]);
  });

  it('legge le chiamate dirette fuori da lib/api', () => {
    // #5516: la chat di prova dell'agente fa `fetch(`${getApiBase()}/api/v1/agents/chat/ask`, { method: 'POST' })`.
    // Se il gate smettesse di leggere le `fetch`, quella voce del baseline diventerebbe «non più necessaria»
    // e la si cancellerebbe credendo il difetto corretto: questo controllo lo dice prima.
    expect(calls).toContainEqual(
      expect.objectContaining({
        method: 'POST',
        path: '/api/v1/agents/chat/ask',
        file: 'src/hooks/queries/useAgentTesting.ts',
      })
    );
  });

  it('ogni voce del baseline dice perché resta e quale issue la chiude', () => {
    const entries = [...baselineFile.wrongVerb, ...baselineFile.unknownPath];
    expect(entries.filter(e => !e.reason || e.reason.trim().length < 20).map(e => e.call)).toEqual(
      []
    );
    expect(
      entries.filter(e => typeof e.issue !== 'string' || !/^#\d+$/.test(e.issue)).map(e => e.call)
    ).toEqual([]);
  });

  it('nessuna chiamata nuova usa un verbo che il backend non registra su quel percorso', () => {
    const fresh = keysOf('wrong-verb').filter(k => !baseline.wrongVerb.includes(k));
    expect(
      fresh,
      `Il percorso esiste, ma non con questo verbo: la chiamata risponde 405.\n` +
        `Correggi il client (o registra la rotta). Se è un falso positivo dell'estrattore, ` +
        `aggiungi la voce a scripts/audit/client-routes-baseline.json dicendo perché.\n` +
        describeNew('wrong-verb', fresh)
    ).toEqual([]);
  });

  it('nessuna chiamata nuova punta a un percorso che il backend non registra', () => {
    const fresh = keysOf('unknown-path').filter(k => !baseline.unknownPath.includes(k));
    expect(
      fresh,
      `Nessun verbo è registrato su questo percorso: la chiamata risponde 404.\n` +
        `Correggi il client (o registra la rotta). Se la rotta esiste, verifica che l'estrattore la veda ` +
        `(extract-api-endpoints.ts); solo se è un suo limite, aggiungi la voce al baseline dicendo perché.\n` +
        describeNew('unknown-path', fresh)
    ).toEqual([]);
  });

  it('il baseline non contiene voci che non servono più', () => {
    // Una voce che ha solo cambiato lista (il percorso ora esiste con un altro verbo, o non esiste più)
    // non è superata: la segnalano i due test sopra, con l'azione giusta.
    const current = new Set(mismatches.map(mismatchKey));
    const stale = [
      ...baseline.wrongVerb.filter(k => !current.has(k)).map(k => `wrongVerb: ${k}`),
      ...baseline.unknownPath.filter(k => !current.has(k)).map(k => `unknownPath: ${k}`),
    ];
    expect(
      stale,
      'Queste voci non sono più un rilievo (chiamata corretta o rimossa): cancellale da ' +
        'scripts/audit/client-routes-baseline.json.'
    ).toEqual([]);
  });
});
