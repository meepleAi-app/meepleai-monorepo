/**
 * Estrae gli endpoint registrati dal backend leggendo `Routing/**` e `Program.cs`.
 *
 * Quattro insidie che il parser deve gestire, misurate sul codice reale:
 *   1. il path di una Map è relativo al gruppo della VARIABILE che la riceve, e
 *      un file può dichiarare più gruppi annidati;
 *   2. quella variabile è spesso il PARAMETRO di un metodo privato, che riceve un
 *      sottogruppo dal metodo che lo chiama (`MapCompareEndpoint(execGroup)`), e
 *      ogni metodo chiama `group` il suo: il gruppo si risolve per metodo;
 *   3. il prefisso esterno arriva da Program.cs, in due forme di registrazione;
 *   4. l'autorizzazione è spesso dichiarata sul gruppo, non sull'endpoint.
 *
 * Limite: le chiamate fra metodi si seguono dentro un file. Un sottogruppo passato a un metodo di un
 * ALTRO file (`OtherEndpoints.Map(subGroup)`) arriverebbe come gruppo radice; oggi nessun file lo fa
 * (gli orchestratori come `UserLibraryEndpoints` passano il gruppo radice).
 *
 * Spec: docs/for-developers/specs/2026-08-26-full-feature-audit-design.md
 */

import { readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';

import type { EndpointEntry } from './types';

// `\s*\.\s*`: la dichiarazione può andare a capo prima del punto (`var group = app\n    .MapGroup(...)`,
// come in AdminKbQualityEndpoints): senza, il gruppo si perde e le sue rotte escono senza prefisso.
const GROUP_DECL = /var\s+(\w+)\s*=\s*(\w+)\s*\.\s*MapGroup\(\s*"([^"]+)"\s*\)/g;
const PROGRAM_GROUP = /(\w+)\.MapGroup\(\s*"([^"]+)"\s*\)\s*\.\s*(Map\w+)\(/g;
const PROGRAM_DIRECT = /(\w+)\.(Map\w+Endpoints|Map\w+Routes)\(\s*\)/g;
const ADMIN_POLICY = /admin/i;

// Il progetto protegge gli endpoint con filtri custom definiti in
// Extensions/EndpointFilterExtensions.cs, non con le policy ASP.NET: 890 usi
// contro 264. Senza questi, l'81% degli endpoint resterebbe non classificato.
const ADMIN_FILTERS = ['.RequireAdminSession()', 'AddEndpointFilter<RequireAdminSessionFilter>'];
const AUTHENTICATED_FILTERS = [
  '.RequireAuthenticatedUser()',
  '.RequireSession()',
  '.RequireLiveSessionParticipant()',
  'AddEndpointFilter<RequireSessionFilter>',
  'AddEndpointFilter<RequireAuthenticatedUserFilter>',
  'AddEndpointFilter<RequireLiveSessionParticipantFilter>',
];
const HANDLER_REF = /\.Map(?:Get|Post|Put|Delete|Patch)\(\s*"[^"]*"\s*,\s*(\w+)\s*\)/;

export type GroupInfo = { prefix: string; auth: EndpointEntry['auth'] | null };

/**
 * Ritorna la statement C# che inizia a `index`: fino al ';' a profondità zero,
 * saltando stringhe e commenti.
 *
 * Serve perché gli handler sono lambda inline il cui corpo è pieno di ';':
 * fermarsi al primo significherebbe non vedere mai i modificatori che seguono
 * la chiusura del lambda, cioè proprio dove sta l'autorizzazione.
 */
export function statementFrom(source: string, index: number): string {
  let depth = 0;

  for (let i = index; i < source.length; i++) {
    const ch = source[i];
    const next = source[i + 1];

    if (ch === '/' && next === '/') {
      const eol = source.indexOf('\n', i);
      if (eol === -1) break;
      i = eol;
      continue;
    }
    if (ch === '/' && next === '*') {
      const end = source.indexOf('*/', i + 2);
      if (end === -1) break;
      i = end + 1;
      continue;
    }
    if (ch === '@' && next === '"') {
      i += 2;
      // In una verbatim string, "" è l'escape di una virgoletta.
      while (i < source.length && !(source[i] === '"' && source[i + 1] !== '"')) {
        i += source[i] === '"' ? 2 : 1;
      }
      continue;
    }
    if (ch === '"') {
      i++;
      while (i < source.length && source[i] !== '"') {
        i += source[i] === '\\' ? 2 : 1;
      }
      continue;
    }

    if (ch === '(' || ch === '{' || ch === '[') depth++;
    else if (ch === ')' || ch === '}' || ch === ']') depth--;
    else if (ch === ';' && depth === 0) return source.slice(index, i + 1);
  }

  return source.slice(index);
}

/** Deduce l'autorizzazione da una catena di modificatori. null = nessun modificatore. */
export function authFromChain(chain: string): EndpointEntry['auth'] | null {
  // Il vincolo più restrittivo vince: un endpoint che combina più filtri non va
  // declassato al meno severo.
  if (ADMIN_FILTERS.some(f => chain.includes(f))) return 'admin';
  if (chain.includes('.AllowAnonymous()')) return 'anonymous';
  if (AUTHENTICATED_FILTERS.some(f => chain.includes(f))) return 'authenticated';
  if (!chain.includes('.RequireAuthorization(')) return null;
  const policy = chain.match(/RequireAuthorization\(([^;]*?)\)\s*(?:\.|;)/)?.[1] ?? '';
  return ADMIN_POLICY.test(policy) ? 'admin' : 'authenticated';
}

/**
 * Corpo del metodo `name`, graffe bilanciate. Stringa vuota se non esiste.
 *
 * Serve perché diversi file non dichiarano l'autorizzazione nella catena ma la
 * controllano imperativamente nell'handler (`context.RequireAdminSession()`).
 */
export function methodBody(source: string, name: string): string {
  const decl = new RegExp(`static[\\w\\s<>?\\[\\],.]*\\b${name}\\s*\\(`).exec(source);
  if (!decl) return '';

  const open = source.indexOf('{', decl.index + decl[0].length);
  if (open === -1) return '';

  let depth = 0;
  for (let i = open; i < source.length; i++) {
    if (source[i] === '{') depth++;
    else if (source[i] === '}' && --depth === 0) return source.slice(open, i + 1);
  }
  return source.slice(open);
}

/**
 * Livello di protezione di un endpoint, per precedenza decrescente.
 *
 * Ordine: catena dell'endpoint -> corpo dell'handler riferito per nome -> gruppo.
 * Quando la catena non nomina un handler NON si interroga `methodBody`: con un
 * nome vuoto la sua espressione regolare combacia con il primo metodo statico
 * del file, e l'endpoint erediterebbe l'autorizzazione di codice che non c'entra.
 * Se nessuno dei tre parla, il livello va letto a mano e finisce nelle note.
 */
export function authOf(
  source: string,
  chain: string,
  group: GroupInfo | undefined
): EndpointEntry['auth'] {
  const handler = chain.match(HANDLER_REF)?.[1];
  return (
    authFromChain(chain) ??
    (handler ? authFromChain(methodBody(source, handler)) : null) ??
    group?.auth ??
    'unknown'
  );
}

/** Mappa variabile di gruppo → prefisso risolto e autorizzazione ereditata. */
export function parseGroupPrefixes(source: string): Map<string, GroupInfo> {
  const groups = new Map<string, GroupInfo>();
  for (const m of source.matchAll(GROUP_DECL)) {
    const [, name, receiver, groupPath] = m;
    const index = m.index ?? 0;
    const decl = statementFrom(source, index);
    const parent = groups.get(receiver);
    groups.set(name, {
      prefix: `${parent?.prefix ?? ''}${groupPath}`,
      auth: authFromChain(decl) ?? parent?.auth ?? null,
    });
  }
  return groups;
}

/** Costruisce la mappa metodoDiRegistrazione → prefisso completo leggendo Program.cs. */
export function parseProgramPrefixes(source: string): Map<string, string> {
  const rootMatch = source.match(/var\s+(\w+)\s*=\s*app\.MapGroup\(\s*"([^"]+)"\s*\)/);
  const rootVar = rootMatch?.[1] ?? 'app';
  const rootPrefix = rootMatch?.[2] ?? '';
  const prefixes = new Map<string, string>();

  for (const m of source.matchAll(PROGRAM_GROUP)) {
    const [, varName, groupPath, method] = m;
    prefixes.set(method, `${varName === rootVar ? rootPrefix : ''}${groupPath}`);
  }
  for (const m of source.matchAll(PROGRAM_DIRECT)) {
    const [, varName, method] = m;
    if (!prefixes.has(method)) prefixes.set(method, varName === rootVar ? rootPrefix : '');
  }
  return prefixes;
}

/**
 * Maschera del sorgente C#: `true` per i caratteri di codice, `false` per stringhe, caratteri e commenti.
 *
 * Serve a trovare i confini dei metodi e delle parentesi senza contare le graffe di `"/{id:guid}"`, di
 * `'{'` o di `$"…{string.Join(", ", x)}…"`: in una stringa interpolata il buco è codice, e può contenere
 * altre stringhe.
 */
export function csharpCodeMask(source: string): Uint8Array {
  const n = source.length;
  const code = new Uint8Array(n);

  const skipRegular = (start: number, interpolated: boolean): number => {
    let j = start;
    while (j < n && source[j] !== '"' && source[j] !== '\n') {
      if (source[j] === '\\') j += 2;
      else if (interpolated && source[j] === '{' && source[j + 1] === '{') j += 2;
      else if (interpolated && source[j] === '{') j = scan(j + 1, true);
      else j++;
    }
    return Math.min(n, j + 1);
  };

  const skipVerbatim = (start: number, interpolated: boolean): number => {
    let j = start;
    while (j < n) {
      if (source[j] === '"' && source[j + 1] === '"') j += 2;
      else if (source[j] === '"') return j + 1;
      else if (interpolated && source[j] === '{' && source[j + 1] === '{') j += 2;
      else if (interpolated && source[j] === '{') j = scan(j + 1, true);
      else j++;
    }
    return n;
  };

  // Codice da `start`; con `untilBrace`, fino alla `}` che chiude il buco di un'interpolazione.
  const scan = (start: number, untilBrace: boolean): number => {
    let j = start;
    let depth = 0;
    while (j < n) {
      const ch = source[j];
      const next = source[j + 1];
      if (ch === '/' && next === '/') {
        const eol = source.indexOf('\n', j);
        j = eol === -1 ? n : eol;
      } else if (ch === '/' && next === '*') {
        const close = source.indexOf('*/', j + 2);
        j = close === -1 ? n : close + 2;
      } else if (source.startsWith('"""', j) || source.startsWith('$"""', j)) {
        const open = source.indexOf('"""', j);
        const close = source.indexOf('"""', open + 3);
        j = close === -1 ? n : close + 3;
      } else if (/^(\$@|@\$)"/.test(source.slice(j, j + 3))) {
        j = skipVerbatim(j + 3, true);
      } else if (ch === '@' && next === '"') {
        j = skipVerbatim(j + 2, false);
      } else if (ch === '$' && next === '"') {
        j = skipRegular(j + 2, true);
      } else if (ch === '"') {
        j = skipRegular(j + 1, false);
      } else if (ch === "'") {
        let k = j + 1;
        if (source[k] === '\\') k += 2;
        else k++;
        while (k < n && source[k] !== "'" && source[k] !== '\n') k++;
        j = Math.min(n, k + 1);
      } else if (untilBrace && ch === '}' && depth === 0) {
        return j + 1;
      } else {
        if (untilBrace && ch === '{') depth++;
        if (untilBrace && ch === '}') depth--;
        if (!untilBrace) code[j] = 1;
        j++;
      }
    }
    return j;
  };

  scan(0, false);
  return code;
}

/** Indice della chiusa che bilancia l'apertura in `open` (solo caratteri di codice), o -1. */
function matchingClose(source: string, mask: Uint8Array, open: number): number {
  const openCh = source[open];
  const closeCh = openCh === '{' ? '}' : openCh === '(' ? ')' : openCh === '<' ? '>' : ']';
  let depth = 0;
  for (let i = open; i < source.length; i++) {
    if (!mask[i]) continue;
    if (source[i] === openCh) depth++;
    else if (source[i] === closeCh && --depth === 0) return i;
  }
  return -1;
}

/** Indice dell'apertura che bilancia la chiusa in `close`, andando all'indietro, o -1. */
function matchingOpen(source: string, mask: Uint8Array, close: number): number {
  const closeCh = source[close];
  const openCh = closeCh === ')' ? '(' : closeCh === '>' ? '<' : closeCh === ']' ? '[' : '{';
  let depth = 0;
  for (let i = close; i >= 0; i--) {
    if (!mask[i]) continue;
    if (source[i] === closeCh) depth++;
    else if (source[i] === openCh && --depth === 0) return i;
  }
  return -1;
}

/** Spezza alle virgole di primo livello (parentesi tonde, quadre, graffe e angolari). */
function splitTopLevel(text: string): string[] {
  const parts: string[] = [];
  let depth = 0;
  let current = '';
  for (const ch of text) {
    if ('([{<'.includes(ch)) depth++;
    else if (')]}>'.includes(ch)) depth--;
    if (ch === ',' && depth === 0) {
      parts.push(current);
      current = '';
    } else {
      current += ch;
    }
  }
  if (current.trim()) parts.push(current);
  return parts.map(p => p.trim());
}

const BUILDER_TYPE =
  /^(?:this\s+)?(?:RouteGroupBuilder|IEndpointRouteBuilder|WebApplication)\s+(\w+)$/;
const METHOD_DECL = /\bstatic\s+[\w<>?[\],.\s]*?\b(\w+)\s*\(([^()]*)\)\s*\{/g;

/** Un metodo che riceve un costruttore di rotte: i nomi dei parametri, per posizione (null se non lo sono). */
type BuilderMethod = { name: string; params: (string | null)[]; open: number; close: number };

/** Un gruppo per nome di variabile, dentro un metodo e per una delle sue chiamate. */
type Scope = Map<string, GroupInfo>;

const ROOT_GROUP: GroupInfo = { prefix: '', auth: null };

function builderMethods(source: string, mask: Uint8Array): BuilderMethod[] {
  const methods: BuilderMethod[] = [];
  for (const m of source.matchAll(METHOD_DECL)) {
    const index = m.index ?? 0;
    if (!mask[index]) continue;
    const params = splitTopLevel(m[2]).map(p => BUILDER_TYPE.exec(p)?.[1] ?? null);
    if (!params.some(Boolean)) continue;
    const open = index + m[0].length - 1;
    const close = matchingClose(source, mask, open);
    if (close === -1) continue;
    methods.push({ name: m[1], params, open, close });
  }
  return methods;
}

/** Il metodo più interno che contiene `index`. */
function ownerOf(methods: BuilderMethod[], index: number): BuilderMethod | undefined {
  return methods
    .filter(m => m.open < index && index < m.close)
    .reduce<BuilderMethod | undefined>((a, b) => (!a || b.open > a.open ? b : a), undefined);
}

/**
 * Una catena che finisce in `.MapX(` o `.MapGroup(` all'indice `dot` (il punto): la variabile da cui parte,
 * i gruppi dichiarati in linea lungo la catena e il testo dei modificatori fra la variabile e il punto.
 */
type Chain = { root: string; rootIndex: number; inlineGroups: string[]; before: string };

function chainBefore(source: string, mask: Uint8Array, dot: number): Chain | null {
  const inlineGroups: string[] = [];
  const skipBack = (from: number): number => {
    let k = from;
    while (k >= 0 && (!mask[k] || /\s/.test(source[k]))) k--;
    return k;
  };

  let i = skipBack(dot - 1);
  for (;;) {
    if (i < 0) return null;
    // Un anello della catena: `nome`, `nome(…)` o `nome<…>(…)`.
    let args: string | null = null;
    if (source[i] === ')') {
      const open = matchingOpen(source, mask, i);
      if (open === -1) return null;
      args = source.slice(open + 1, i);
      i = skipBack(open - 1);
      if (source[i] === '>') {
        const lt = matchingOpen(source, mask, i);
        if (lt === -1) return null;
        i = skipBack(lt - 1);
      }
    }
    const end = i + 1;
    while (i >= 0 && /\w/.test(source[i])) i--;
    const start = i + 1;
    const identifier = source.slice(start, end);
    if (!identifier) return null;
    if (args !== null && identifier === 'MapGroup') {
      const path = /^\s*"([^"]*)"\s*$/.exec(args)?.[1];
      if (path === undefined) return null;
      inlineGroups.unshift(path);
    }

    const previous = skipBack(i);
    if (previous >= 0 && source[previous] === '.') {
      i = skipBack(previous - 1);
      continue;
    }
    // La catena deve partire da una variabile: `Foo().MapGet(…)` non ha un gruppo da leggere.
    if (args !== null) return null;
    return { root: identifier, rootIndex: start, inlineGroups, before: source.slice(start, dot) };
  }
}

// `before` finisce sulla `)` dell'ultimo modificatore: il `;` chiude la catena come la statement.
const groupPath = (parent: GroupInfo, inline: string[], before: string): GroupInfo => ({
  prefix: `${parent.prefix}${inline.join('')}`,
  auth: (inline.length > 0 ? authFromChain(`${before};`) : null) ?? parent.auth,
});

/** I gruppi locali del metodo, risolti a partire dai gruppi che riceve come parametri. */
function localScope(source: string, mask: Uint8Array, method: BuilderMethod, params: Scope): Scope {
  const scope: Scope = new Map(params);
  const body = source.slice(method.open, method.close);
  for (const m of body.matchAll(GROUP_DECL)) {
    const index = method.open + (m.index ?? 0);
    if (!mask[index]) continue;
    const [, name, receiver, path] = m;
    const parent = scope.get(receiver) ?? ROOT_GROUP;
    scope.set(name, {
      prefix: `${parent.prefix}${path}`,
      auth: authFromChain(statementFrom(source, index)) ?? parent.auth,
    });
  }
  return scope;
}

const scopeKey = (scope: Scope): string =>
  JSON.stringify([...scope].sort(([a], [b]) => a.localeCompare(b)));

/**
 * I contesti di ogni metodo: per ogni modo in cui il file lo chiama, quale gruppo riceve ciascun
 * parametro. Un metodo che nessun altro chiama (il registrar, o uno chiamato da fuori) riceve il gruppo
 * radice; il prefisso di Program.cs si aggiunge dopo, a tutto il file.
 */
function methodScopes(
  source: string,
  mask: Uint8Array,
  methods: BuilderMethod[]
): Map<BuilderMethod, Scope[]> {
  const byName = new Map(methods.map(m => [m.name, m]));
  const callPattern = new RegExp(`(?<![\\w.])(${[...byName.keys()].join('|')})\\s*\\(`, 'g');
  const scopes = new Map<BuilderMethod, Scope[]>(methods.map(m => [m, []]));
  const seen = new Set<string>();
  const called = new Set<BuilderMethod>();

  type Call = { callee: BuilderMethod; args: string[] };
  const callsIn = (method: BuilderMethod): Call[] => {
    if (byName.size === 0) return [];
    const calls: Call[] = [];
    const body = source.slice(method.open, method.close);
    for (const m of body.matchAll(callPattern)) {
      const open = method.open + (m.index ?? 0) + m[0].length - 1;
      if (!mask[open] || ownerOf(methods, open) !== method) continue;
      const close = matchingClose(source, mask, open);
      if (close === -1) continue;
      calls.push({ callee: byName.get(m[1])!, args: splitTopLevel(source.slice(open + 1, close)) });
    }
    return calls;
  };
  for (const method of methods) for (const c of callsIn(method)) called.add(c.callee);

  const enqueue = (method: BuilderMethod, scope: Scope, queue: [BuilderMethod, Scope][]): void => {
    const key = `${method.name}|${scopeKey(scope)}`;
    if (seen.has(key) || seen.size > 5000) return;
    seen.add(key);
    scopes.get(method)!.push(scope);
    queue.push([method, scope]);
  };
  const rootScope = (method: BuilderMethod): Scope =>
    new Map(method.params.filter((p): p is string => p !== null).map(p => [p, ROOT_GROUP]));

  const queue: [BuilderMethod, Scope][] = [];
  for (const method of methods) if (!called.has(method)) enqueue(method, rootScope(method), queue);
  while (queue.length > 0) {
    const [method, params] = queue.shift()!;
    const scope = localScope(source, mask, method, params);
    for (const { callee, args } of callsIn(method)) {
      const received: Scope = new Map();
      callee.params.forEach((param, position) => {
        if (param === null) return;
        const arg = args[position] ?? '';
        // `MapX(group.MapGroup("/y"))`: il sottogruppo dichiarato nell'argomento.
        const inline = /^(\w+)\s*\.\s*MapGroup\(\s*"([^"]*)"\s*\)$/.exec(arg);
        const parent = scope.get(inline ? inline[1] : arg) ?? ROOT_GROUP;
        received.set(
          param,
          inline ? { ...parent, prefix: `${parent.prefix}${inline[2]}` } : parent
        );
      });
      enqueue(callee, received, queue);
    }
  }
  // Un metodo chiamato solo in modi che il file non lascia leggere: come prima, gruppo radice.
  for (const method of methods)
    if (scopes.get(method)!.length === 0) scopes.get(method)!.push(rootScope(method));
  return scopes;
}

const MAP_VERB = /\.\s*Map(Get|Post|Put|Delete|Patch)\(\s*"([^"]*)"/g;

/**
 * Estrae gli endpoint di un file, risolvendo il prefisso del gruppo ricevente.
 *
 * Il ricevente si risolve dentro il metodo che contiene la registrazione: i suoi gruppi locali e quelli
 * che riceve come parametri, seguendo le chiamate fra i metodi del file (`MapCompareEndpoint(execGroup)`).
 * Fuori da un metodo (gli snippet dei test) vale la tabella dei gruppi di tutto il file. La catena prima
 * di `.MapX(` può dichiarare altri gruppi in linea (`group.MapGroup("/x").AddEndpointFilter<…>().MapPost(…)`).
 */
export function parseRoutingFile(
  source: string,
  file: string,
  groupPrefix: string
): EndpointEntry[] {
  if (!/\.\s*Map(?:Get|Post|Put|Delete|Patch)\(/.test(source)) return [];
  const mask = csharpCodeMask(source);
  const fileGroups = parseGroupPrefixes(source);
  const methods = builderMethods(source, mask);
  const scopes = methodScopes(source, mask, methods);
  const localScopes = new Map<BuilderMethod, Scope[]>(
    methods.map(m => [m, scopes.get(m)!.map(s => localScope(source, mask, m, s))])
  );
  const found: EndpointEntry[] = [];
  const emitted = new Set<string>();

  for (const m of source.matchAll(MAP_VERB)) {
    const [, verb, routePath] = m;
    const dot = m.index ?? 0;
    if (!mask[dot]) continue;
    const chainFrom = chainBefore(source, mask, dot);
    if (!chainFrom) continue;
    const owner = ownerOf(methods, dot);
    const candidates: Scope[] = owner ? localScopes.get(owner)! : [fileGroups];
    // La catena arriva fino alla fine della statement, oltre il lambda inline.
    const chain = statementFrom(source, dot);
    const line = source.slice(0, chainFrom.rootIndex).split('\n').length;

    for (const scope of candidates) {
      const group = groupPath(
        scope.get(chainFrom.root) ?? ROOT_GROUP,
        chainFrom.inlineGroups,
        chainFrom.before
      );
      // ASP.NET inserisce la '/' fra il prefisso del gruppo e un pattern relativo: `MapGet("{id:guid}")`
      // sotto `/evaluations` è `/evaluations/{id:guid}`, non `/evaluations{id:guid}`.
      const path =
        `${groupPrefix}${group.prefix}${routePath === '' || routePath.startsWith('/') ? routePath : `/${routePath}`}`.replace(
          /\/{2,}/g,
          '/'
        );
      const key = `${verb} ${path} ${line}`;
      if (emitted.has(key)) continue;
      emitted.add(key);
      found.push({
        method: verb.toUpperCase(),
        path,
        // Precedenza: catena dell'endpoint → corpo dell'handler → gruppo. Se
        // nessuno dei tre parla, il livello di protezione va letto a mano e
        // finisce nelle note del tracker.
        auth: authOf(source, chain, group),
        tags: [...chain.matchAll(/\.WithTags\(\s*"([^"]+)"/g)].map(t => t[1]),
        file,
        line,
      });
    }
  }
  return found;
}

/**
 * Nome del metodo che registra gli endpoint del file.
 *
 * Deve accettare `internal static` oltre a `public static`: diversi file
 * (AdminBulkImportEndpoints, AdminGameImportWizardEndpoints, …) usano `internal`
 * e dichiarano il prefisso `/api/v1/...` per intero al proprio interno. Non
 * riconoscerli fa applicare il prefisso di default e produce `/api/v1/api/v1/...`.
 */
export function registrarName(source: string): string {
  return (
    source.match(/(?:public|internal)\s+static\s+[\w<>?[\],. ]+?\s*\b(Map\w+)\s*\(/)?.[1] ?? ''
  );
}

/**
 * Percorre le radici indicate (default: solo `Routing/`, come l'audit) applicando i prefissi dedotti da
 * Program.cs. Altre rotte vere stanno in `BoundedContexts/*\/Routing`: chi confronta le chiamate dei
 * client con le rotte passa anche `BoundedContexts`, altrimenti vede come «sconosciute» rotte che esistono.
 */
export function extractApiEndpoints(
  apiDir: string,
  roots: readonly string[] = ['Routing']
): EndpointEntry[] {
  const prefixes = parseProgramPrefixes(readFileSync(path.join(apiDir, 'Program.cs'), 'utf8'));
  const found: EndpointEntry[] = [];

  const walk = (dir: string): void => {
    for (const name of readdirSync(dir).sort()) {
      const full = path.join(dir, name);
      if (statSync(full).isDirectory()) {
        walk(full);
        continue;
      }
      if (!name.endsWith('.cs')) continue;
      const source = readFileSync(full, 'utf8');
      const registrar = registrarName(source);
      const rel = path.relative(apiDir, full).split(path.sep).join('/');
      found.push(...parseRoutingFile(source, rel, prefixes.get(registrar) ?? '/api/v1'));
    }
  };

  for (const root of roots) walk(path.join(apiDir, root));
  return found.sort((a, b) => a.file.localeCompare(b.file) || a.line - b.line);
}
