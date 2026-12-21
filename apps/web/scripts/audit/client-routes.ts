/**
 * Confronta le chiamate dei client frontend con le rotte che il backend registra, verbo compreso.
 *
 * Due classi di difetto, entrambe invisibili a chi guarda solo lo stato HTTP delle GET del browser:
 *   - `unknown-path`: nessun verbo è registrato su quel percorso (#3954);
 *   - `wrong-verb`: il percorso esiste ma non con quel verbo. È il 405 di «Aggiungi partita» (#4752):
 *     `POST /games/{id}/sessions` con il solo `GET` registrato, e un confronto per percorso non lo
 *     vede, perché il percorso c'è.
 *
 * Si leggono le chiamate a `/api/v…` dei client (`.get/.post/.put/.patch/.delete`) e quelle dirette:
 * `fetch` (il verbo dalle opzioni, GET se mancano), `new EventSource` (GET) e `XMLHttpRequest.open`.
 * Una base davanti al percorso (`${getApiBase()}`, `http://host`) si toglie. I percorsi `/api/…` non
 * versionati sono rotte di Next, non del backend, e non si leggono.
 *
 * Il confronto segue l'instradamento di ASP.NET quando il client interpola un id: un parametro del
 * backend vale per un segmento del client che ne soddisfi il vincolo (`cost-tracking` non è un
 * `{id:guid}`), e un parametro del client vale solo per un parametro del backend (l'id che interpola
 * non vale mai il letterale `code` di `/game-sessions/code/{code}`).
 *
 * L'estrattore è statico (regex e uno scanner di commenti e stringhe, non un parser), quindi sbaglia in
 * ENTRAMBI i versi. Falsi negativi (un difetto che il confronto non vede):
 *   - si leggono solo le chiamate il cui primo argomento è un letterale INTERO (`'/a/' + id + '/b'` non
 *     lo è), o un identificatore che è una costante con valore letterale (`const URL = '/api/…'`, anche
 *     composta da altre costanti): `httpClient.get(builder(x))`, le costanti importate da un altro file
 *     e gli oggetti di rotte (`ENDPOINTS.users`) non si vedono;
 *   - di una `fetch` con le opzioni in una variabile, con uno spread o con un `method` che non è un
 *     letterale non si legge il verbo, e la chiamata non si confronta;
 *   - una costante di file (livello più alto) dichiarata più volte con valori diversi è ambigua e non si
 *     legge; una locale vale nel blocco che la dichiara (vince la dichiarazione più vicina, ancora aperta
 *     alla chiamata), come il `const url = …` ripetuto in ogni metodo di un client;
 *   - un vincolo diverso da `:guid`, `:int` e `:long` non si applica: il parametro vale per qualunque
 *     segmento.
 * Falsi positivi (un rilievo che non è un difetto):
 *   - un parametro di funzione omonimo di una costante di file si legge come la costante: l'estrattore
 *     non conosce i parametri (`function f(url)` accanto a un `const url` di file);
 *   - un segmento interpolato con un valore letterale fisso (`${'games'}`) è un parametro, quindi non
 *     combacia con il letterale del backend;
 *   - le rotte vengono da `Routing/**` e `BoundedContexts/**` (`Routing`); chi registra altrove non c'è.
 */

import { readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';

import type { EndpointEntry } from './types';

export type ClientCall = { method: string; path: string; file: string; line: number };

export type Mismatch = {
  kind: 'wrong-verb' | 'unknown-path';
  method: string;
  path: string;
  /** Verbi registrati sullo stesso percorso (vuoto per `unknown-path`). */
  registeredMethods: string[];
  file: string;
  line: number;
};

type Part = { text: string } | { expr: string };

const CALL_OPEN = /\.(get|post|put|patch|delete)\s*(?:<[^()`'"]*>)?\s*\(/g;
const CONST_DECL = /\bconst\s+([A-Za-z_$][\w$]*)\s*(?::\s*string\s*)?=\s*/g;
const IDENTIFIER = /^[A-Za-z_$][\w$]*$/;

/** Copia di `source` con i commenti sostituiti da spazi: gli a capo restano, le righe non si spostano. */
export function stripComments(source: string): string {
  const n = source.length;
  let out = '';
  const blank = (from: number, to: number): string => source.slice(from, to).replace(/[^\n]/g, ' ');

  const copyQuoted = (start: number): number => {
    const quote = source[start];
    let j = start + 1;
    while (j < n && source[j] !== quote && source[j] !== '\n') j += source[j] === '\\' ? 2 : 1;
    j = Math.min(n, j + 1);
    out += source.slice(start, j);
    return j;
  };

  // Le interpolazioni di un template sono codice: possono contenere altri template e commenti.
  const copyTemplate = (start: number): number => {
    out += '`';
    let j = start + 1;
    while (j < n && source[j] !== '`') {
      if (source[j] === '\\') {
        out += source.slice(j, j + 2);
        j += 2;
      } else if (source[j] === '$' && source[j + 1] === '{') {
        out += '${';
        j = scanCode(j + 2, true);
      } else {
        out += source[j];
        j++;
      }
    }
    if (j < n) {
      out += '`';
      j++;
    }
    return j;
  };

  const scanCode = (start: number, untilBrace: boolean): number => {
    let j = start;
    let depth = 0;
    while (j < n) {
      const ch = source[j];
      const next = source[j + 1];
      if (ch === '/' && next === '/') {
        const eol = source.indexOf('\n', j);
        const end = eol === -1 ? n : eol;
        out += blank(j, end);
        j = end;
      } else if (ch === '/' && next === '*') {
        const close = source.indexOf('*/', j + 2);
        const end = close === -1 ? n : close + 2;
        out += blank(j, end);
        j = end;
      } else if (ch === "'" || ch === '"') {
        j = copyQuoted(j);
      } else if (ch === '`') {
        j = copyTemplate(j);
      } else if (untilBrace && ch === '}' && depth === 0) {
        out += '}';
        return j + 1;
      } else {
        if (untilBrace && ch === '{') depth++;
        if (untilBrace && ch === '}') depth--;
        out += ch;
        j++;
      }
    }
    return j;
  };

  scanCode(0, false);
  return out;
}

/** Indice della `}` che chiude un'interpolazione cominciata in `from`, o -1. */
function matchingBrace(code: string, from: number): number {
  let depth = 0;
  for (let j = from; j < code.length; j++) {
    const ch = code[j];
    if (ch === "'" || ch === '"' || ch === '`') {
      const literal = readLiteral(code, j);
      if (!literal) return -1;
      j = literal.end - 1;
    } else if (ch === '{') {
      depth++;
    } else if (ch === '}') {
      if (depth === 0) return j;
      depth--;
    }
  }
  return -1;
}

/** Legge il letterale (stringa o template) che comincia in `start`: testo e interpolazioni, e dove finisce. */
function readLiteral(code: string, start: number): { parts: Part[]; end: number } | null {
  const quote = code[start];
  if (quote !== '`' && quote !== "'" && quote !== '"') return null;

  const parts: Part[] = [];
  let text = '';
  let j = start + 1;
  while (j < code.length) {
    const ch = code[j];
    if (ch === '\\') {
      text += code[j + 1] ?? '';
      j += 2;
    } else if (ch === quote) {
      if (text) parts.push({ text });
      return { parts, end: j + 1 };
    } else if (quote === '`' && ch === '$' && code[j + 1] === '{') {
      const close = matchingBrace(code, j + 2);
      if (close === -1) return null;
      if (text) parts.push({ text });
      text = '';
      parts.push({ expr: code.slice(j + 2, close) });
      j = close + 1;
    } else if (ch === '\n' && quote !== '`') {
      return null;
    } else {
      text += ch;
      j++;
    }
  }
  return null;
}

/**
 * L'inizializzatore che comincia in `start` è un ternario i cui due rami sono letterali che valgono una
 * query string (`?…`) o niente: `gameId ? `?gameId=${gameId}` : ''`. L'espressione finisce al `;`.
 */
function isQueryOnly(code: string, start: number): boolean {
  let depth = 0;
  let question = -1;
  let colon = -1;
  let end = -1;
  for (let j = start; j < Math.min(code.length, start + 400); j++) {
    const ch = code[j];
    if (ch === "'" || ch === '"' || ch === '`') {
      const literal = readLiteral(code, j);
      if (!literal) return false;
      j = literal.end - 1;
    } else if ('([{'.includes(ch)) {
      depth++;
    } else if (')]}'.includes(ch)) {
      if (depth === 0) return false;
      depth--;
    } else if (depth === 0 && ch === ';') {
      end = j;
      break;
    } else if (depth === 0 && ch === '?' && (code[j + 1] === '?' || code[j + 1] === '.')) {
      j++; // `??` e `?.` non sono il ternario
    } else if (depth === 0 && ch === '?' && question === -1) {
      question = j;
    } else if (depth === 0 && ch === ':' && question !== -1 && colon === -1) {
      colon = j;
    }
  }
  if (question === -1 || colon === -1 || end === -1) return false;

  const queryLiteral = (from: number, to: number): boolean => {
    const branch = code.slice(from, to);
    const offset = branch.search(/\S/);
    if (offset === -1) return false;
    const literal = readLiteral(code, from + offset);
    if (!literal || code.slice(literal.end, to).trim() !== '') return false;
    const first = literal.parts[0];
    return literal.parts.length === 0 || ('text' in first && first.text.startsWith('?'));
  };
  return queryLiteral(question + 1, colon) && queryLiteral(colon + 1, end);
}

/** Un'assegnazione `const NAME = <letterale>` e il blocco in cui vale. */
type Declaration = {
  name: string;
  index: number;
  /** Profondità di graffe alla dichiarazione: 0 è il livello più alto del file. */
  depth: number;
  /** Indice del carattere dopo la `}` che chiude il blocco della dichiarazione (infinito al livello più alto). */
  end: number;
  parts: Part[];
};

type Resolve = (name: string) => string | null;
type Lookup = (name: string, at: number, exclude?: Declaration) => string | null;

/** Il testo di un letterale: le costanti note si sostituiscono, ogni altra interpolazione diventa `{}`. */
function evaluate(parts: Part[], resolve: Resolve): string {
  return parts
    .map(part => {
      if ('text' in part) return part.text;
      const name = part.expr.trim();
      return (IDENTIFIER.test(name) ? resolve(name) : null) ?? '{}';
    })
    .join('');
}

/** Profondità di graffe PRIMA di ogni carattere; le graffe dentro stringhe e template non contano. */
function braceDepths(code: string): Int32Array {
  const depths = new Int32Array(code.length + 1);
  let depth = 0;
  let i = 0;
  while (i < code.length) {
    const ch = code[i];
    if (ch === "'" || ch === '"' || ch === '`') {
      const literal = readLiteral(code, i);
      const end = literal ? literal.end : i + 1;
      for (; i < end; i++) depths[i] = depth;
      continue;
    }
    depths[i] = depth;
    if (ch === '{') depth++;
    else if (ch === '}') depth--;
    i++;
  }
  depths[code.length] = depth;
  return depths;
}

/**
 * Risolve le costanti con valore letterale (`const NAME = '…'`, o un template). Una costante locale vale nel
 * blocco che la dichiara, dalla dichiarazione alla `}` che lo chiude: fra più dichiarazioni dello stesso nome
 * vince la più vicina ancora aperta alla chiamata (`const url = …` ripetuto in ogni metodo di un client).
 * Una costante di file (livello più alto) vale in tutto il file, anche sopra la dichiarazione: le funzioni
 * girano dopo. Due di file con lo stesso nome e valori diversi sono ambigue e non si risolvono.
 * L'estrattore non conosce i parametri: un `function f(url)` accanto a un `const url` di file si legge
 * come la costante.
 */
function makeLookup(code: string): Lookup {
  const depths = braceDepths(code);
  const declarations: Declaration[] = [];
  for (const m of code.matchAll(CONST_DECL)) {
    const index = m.index ?? 0;
    const literal = readLiteral(code, index + m[0].length);
    if (!literal) continue;
    const depth = depths[index];
    let end = Number.POSITIVE_INFINITY;
    if (depth > 0) {
      end = index;
      while (end < code.length && depths[end] >= depth) end++;
    }
    declarations.push({ name: m[1], index, depth, end, parts: literal.parts });
  }

  // Una costante che non è un letterale ma vale soltanto una query string o niente
  // (`const params = id ? `?gameId=${id}` : ''`): conta come `?`, cioè la fine del percorso.
  for (const m of code.matchAll(CONST_DECL)) {
    const index = m.index ?? 0;
    if (readLiteral(code, index + m[0].length) || !isQueryOnly(code, index + m[0].length)) continue;
    const depth = depths[index];
    let end = Number.POSITIVE_INFINITY;
    if (depth > 0) {
      end = index;
      while (end < code.length && depths[end] >= depth) end++;
    }
    declarations.push({ name: m[1], index, depth, end, parts: [{ text: '?' }] });
  }

  const cache = new Map<Declaration, string>();
  const visiting = new Set<Declaration>();

  function valueOf(declaration: Declaration): string {
    const cached = cache.get(declaration);
    if (cached !== undefined) return cached;
    if (visiting.has(declaration)) return '{}';
    visiting.add(declaration);
    const value = evaluate(declaration.parts, name => lookup(name, declaration.index, declaration));
    visiting.delete(declaration);
    cache.set(declaration, value);
    return value;
  }

  function lookup(name: string, at: number, exclude?: Declaration): string | null {
    const named = declarations.filter(d => d.name === name && d !== exclude);
    const local = named.filter(d => d.depth > 0 && d.index < at && at < d.end);
    if (local.length > 0) return valueOf(local.reduce((a, b) => (b.index > a.index ? b : a)));
    const values = new Set(named.filter(d => d.depth === 0).map(valueOf));
    return values.size === 1 ? [...values][0] : null;
  }

  return lookup;
}

/**
 * Percorso di una chiamata: senza la base davanti a `/api/` (`${getApiBase()}`, `http://host`), senza query
 * string, con il suffisso interpolato attaccato all'ultimo segmento tolto.
 */
function normalizeClientPath(raw: string): string {
  const segments = raw
    .replace(/^(?:\{\}|https?:\/\/[^/]+)(?=\/api\/)/, '')
    .split('?')[0]
    .split('/')
    // `diary{}` è il percorso con in coda una query string interpolata: il segmento è `diary`. Un
    // segmento fatto solo di interpolazioni (`${id}${qs}`) è invece un parametro.
    .map(segment => (/^(?:\{\})+$/.test(segment) ? '{}' : segment.replace(/\{\}/g, '')));
  return segments.join('/').replace(/\/+$/, '');
}

/**
 * Solo i percorsi versionati sono del backend: `/api/logs` e `/api/metrics/…` sono rotte di Next
 * (`app/api/**\/route.ts`), che sotto `/api/v1` ha soltanto il proxy verso il backend.
 */
const BACKEND_PATH = /^\/api\/v\d+(?:\/|$)/;

const ENDS_ARGUMENT = /^\s*[,)]/;

/**
 * L'argomento che comincia in `from`, se è leggibile: un letterale INTERO, o una costante con valore
 * letterale. `'/api/x/' + id + '/y'` non è `/api/x/`: il letterale deve finire con una virgola o una
 * parentesi, altrimenti la chiamata si legge come «non letterale». `end` è subito dopo l'argomento.
 */
function readArgument(
  code: string,
  from: number,
  lookup: Lookup
): { value: string; end: number } | null {
  let i = from;
  while (/\s/.test(code[i] ?? '')) i++;
  const resolve: Resolve = name => lookup(name, from);

  const literal = readLiteral(code, i);
  if (literal) {
    return ENDS_ARGUMENT.test(code.slice(literal.end, literal.end + 200))
      ? { value: evaluate(literal.parts, resolve), end: literal.end }
      : null;
  }

  const identifier = /^[A-Za-z_$][\w$]*/.exec(code.slice(i, i + 120))?.[0];
  if (
    !identifier ||
    !ENDS_ARGUMENT.test(code.slice(i + identifier.length, i + identifier.length + 200))
  ) {
    return null;
  }
  const value = resolve(identifier);
  return value === null ? null : { value, end: i + identifier.length };
}

const VERBS = new Set(['GET', 'POST', 'PUT', 'PATCH', 'DELETE']);

/** Il testo di primo livello di un oggetto letterale: gli oggetti, gli array e le chiamate annidate no. */
function topLevelText(code: string, from: number, to: number): string {
  let depth = 0;
  let out = '';
  for (let j = from; j < to; j++) {
    const ch = code[j];
    if (ch === "'" || ch === '"' || ch === '`') {
      const literal = readLiteral(code, j);
      const end = literal ? literal.end : j + 1;
      if (depth === 0) out += code.slice(j, end);
      j = end - 1;
    } else if ('([{'.includes(ch)) {
      depth++;
    } else if (')]}'.includes(ch)) {
      depth--;
    } else if (depth === 0) {
      out += ch;
    }
  }
  return out;
}

/**
 * Il verbo di una `fetch`, dalle opzioni che seguono il percorso (che finisce in `afterPath`): GET senza
 * opzioni o senza `method`; `null` se non si legge (opzioni in una variabile, uno spread, un `method` che
 * non è un letterale).
 */
function fetchMethod(code: string, afterPath: number): string | null {
  let i = afterPath;
  while (/\s/.test(code[i] ?? '')) i++;
  if (code[i] === ')') return 'GET';
  if (code[i] !== ',') return null;
  i++;
  while (/\s/.test(code[i] ?? '')) i++;
  if (code[i] === ')') return 'GET';
  if (code[i] !== '{') return null;
  const close = matchingBrace(code, i + 1);
  if (close === -1) return null;

  const options = topLevelText(code, i + 1, close);
  if (options.includes('...')) return null;
  const key = /(?:^|[\s,])method\b\s*(:\s*)?/.exec(options);
  if (!key) return 'GET';
  if (!key[1]) return null;
  const literal = readLiteral(options, key.index + key[0].length);
  if (!literal || literal.parts.some(part => 'expr' in part)) return null;
  const verb = literal.parts
    .map(part => ('text' in part ? part.text : ''))
    .join('')
    .toUpperCase();
  return VERBS.has(verb) ? verb : null;
}

const FETCH_OPEN = /(?<![\w$.])(?:(?:window|globalThis|self)\s*\.\s*)?fetch\s*\(/g;
const EVENT_SOURCE_OPEN = /\bnew\s+EventSource\s*\(/g;
const XHR_OPEN = /\.open\s*\(\s*(['"])(GET|POST|PUT|PATCH|DELETE)\1\s*,/g;

/**
 * Chiamate con un percorso `/api/v…` leggibile dal sorgente: `.get/.post/.put/.patch/.delete` di un
 * client, e le chiamate dirette che non passano da un client — `fetch` (il verbo dalle opzioni),
 * `new EventSource` (GET) e `XMLHttpRequest.open`.
 */
export function extractClientCalls(source: string, file: string): ClientCall[] {
  const code = stripComments(source);
  const lookup = makeLookup(code);
  const found: { index: number; method: string; raw: string }[] = [];

  for (const m of code.matchAll(CALL_OPEN)) {
    const index = m.index ?? 0;
    const arg = readArgument(code, index + m[0].length, lookup);
    if (arg) found.push({ index, method: m[1].toUpperCase(), raw: arg.value });
  }
  for (const m of code.matchAll(FETCH_OPEN)) {
    const index = m.index ?? 0;
    const arg = readArgument(code, index + m[0].length, lookup);
    const method = arg && fetchMethod(code, arg.end);
    if (arg && method) found.push({ index, method, raw: arg.value });
  }
  for (const m of code.matchAll(EVENT_SOURCE_OPEN)) {
    const index = m.index ?? 0;
    const arg = readArgument(code, index + m[0].length, lookup);
    if (arg) found.push({ index, method: 'GET', raw: arg.value });
  }
  for (const m of code.matchAll(XHR_OPEN)) {
    const index = m.index ?? 0;
    const arg = readArgument(code, index + m[0].length, lookup);
    if (arg) found.push({ index, method: m[2], raw: arg.value });
  }

  return found
    .sort((a, b) => a.index - b.index)
    .map(({ index, method, raw }) => ({ index, method, path: normalizeClientPath(raw) }))
    .filter(call => BACKEND_PATH.test(call.path))
    .map(({ index, method, path }) => ({
      method,
      path,
      file,
      line: code.slice(0, index).split('\n').length,
    }));
}

const isParam = (segment: string): boolean => segment.startsWith('{');
const isCatchAll = (segment: string): boolean => /^\{\*+\w*\}$/.test(segment);

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Un segmento letterale del client soddisfa il vincolo del parametro (`{id:guid}`, `{n:int}`). */
function satisfiesConstraint(literal: string, param: string): boolean {
  if (param.endsWith(':guid}')) return GUID.test(literal);
  if (param.endsWith(':int}') || param.endsWith(':long}')) return /^-?\d+$/.test(literal);
  return true;
}

/**
 * I segmenti combaciano uno a uno, come li instrada ASP.NET quando il client interpola un id:
 *   - un parametro del backend vale per qualunque segmento del client che ne soddisfi il vincolo
 *     (`cost-tracking` non è un `{id:guid}`, e quella chiamata risponde 404);
 *   - un parametro del client vale solo per un parametro del backend: il valore che interpola è un id,
 *     e non vale mai il letterale `code` di `/game-sessions/code/{code}`.
 */
function pathsMatch(clientPath: string, endpointPath: string): boolean {
  const client = clientPath.split('/').filter(Boolean);
  const endpoint = endpointPath.split('/').filter(Boolean);

  for (let i = 0; i < endpoint.length; i++) {
    if (isCatchAll(endpoint[i])) return client.length > i;
    if (i >= client.length) return false;
    if (isParam(endpoint[i])) {
      if (!isParam(client[i]) && !satisfiesConstraint(client[i], endpoint[i])) return false;
      continue;
    }
    if (isParam(client[i])) return false;
    if (endpoint[i].toLowerCase() !== client[i].toLowerCase()) return false;
  }
  return client.length === endpoint.length;
}

/** Chiave stabile di un rilievo: verbo e percorso, senza file né riga (che si spostano). */
export const mismatchKey = (m: Pick<Mismatch, 'method' | 'path'>): string =>
  `${m.method} ${m.path}`;

/** Rilievi di un elenco di chiamate, uno per (verbo, percorso), con la posizione della prima. */
export function compareCallsToEndpoints(
  calls: readonly ClientCall[],
  endpoints: readonly EndpointEntry[]
): Mismatch[] {
  const found = new Map<string, Mismatch>();

  for (const call of calls) {
    const key = mismatchKey(call);
    if (found.has(key)) continue;

    const samePath = endpoints.filter(e => pathsMatch(call.path, e.path));
    if (samePath.some(e => e.method === call.method)) continue;

    found.set(key, {
      kind: samePath.length > 0 ? 'wrong-verb' : 'unknown-path',
      method: call.method,
      path: call.path,
      registeredMethods: [...new Set(samePath.map(e => e.method))].sort(),
      file: call.file,
      line: call.line,
    });
  }
  return [...found.values()];
}

const SKIPPED_DIRS = new Set(['__tests__', '__mocks__', 'test-utils', 'node_modules']);

/** Chiamate di tutti i file sotto `clientDir`, esclusi i test, le storie e i loro doppi. */
export function extractClientCallsFromDir(clientDir: string, repoRelativeTo: string): ClientCall[] {
  const calls: ClientCall[] = [];

  const walk = (dir: string): void => {
    for (const name of readdirSync(dir).sort()) {
      const full = path.join(dir, name);
      if (statSync(full).isDirectory()) {
        if (SKIPPED_DIRS.has(name)) continue;
        walk(full);
        continue;
      }
      if (!/\.tsx?$/.test(name) || /\.(test|spec|stories)\.tsx?$/.test(name)) continue;
      const rel = path.relative(repoRelativeTo, full).split(path.sep).join('/');
      calls.push(...extractClientCalls(readFileSync(full, 'utf8'), rel));
    }
  };

  walk(clientDir);
  return calls;
}
