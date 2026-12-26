/**
 * #4562 (assorbe #4527): il testo sui colori di entità pieni si legge in AA in tutti e due i temi.
 *
 * Il bianco fisso passa nel chiaro e cade nello scuro, dove i colori di entità diventano chiari:
 * da 1,79:1 (`agent`) a 3,26:1 (`session`). Lo stesso colore fa da fondo e da testo
 * (`text-entity-*`), quindi scurirlo non basta. L'inchiostro `text-on-entity` è bianco nel chiaro e
 * il fondo della pagina nello scuro.
 *
 * Tre controlli:
 * - i valori dei token: `--c-on-entity` su ogni fondo pieno, nei due temi;
 * - i sorgenti: niente `text-white` accanto a un fondo di entità, cercato con il parser di
 *   TypeScript e non con le regex, così un commento o un apostrofo nel testo JSX non contano. La
 *   ricerca guarda la stringa di classi, la chiamata `clsx`/`cn` che la compone, l'array unito con
 *   `.join(' ')` e il tag JSX intero, `style` compreso;
 * - gli hover: dove c'è l'inchiostro, l'hover non schiarisce il fondo (`hover:bg-entity-x/90`,
 *   `hover:opacity-90`), perché nel chiaro quel 10% in meno porta il bianco sotto 4,5:1.
 *
 * Cosa non vede:
 * - una classe che arriva da una mappa o da una variabile definita altrove (`ENTITY_BG[entity]`):
 *   quei siti hanno il loro test;
 * - un colore che un componente riceve come prop (`entityColor`, `hsl(${entityColor})`): può essere
 *   il colore di un giocatore o una terna scritta a mano, che nessun token di tema copre. Il
 *   2026-12-26 nessuno di quei componenti è montato (`EmptyStateCard`, `CompactIconButton`,
 *   `MeeplePlayerStateCard`): la fetta 4 di #4562 toglie i file che nessuno importa.
 */
import fs from 'node:fs';
import path from 'node:path';

import ts from 'typescript';
import { describe, expect, it } from 'vitest';

import { AA_NORMAL_TEXT, contrastRatio } from '@/test-utils/wcag';

const SRC = path.resolve(__dirname, '../..');
const STYLES = path.join(SRC, 'styles');

/** I commenti tolti prima di cercare: una dichiarazione commentata non deve contare. */
function readCss(file: string): string {
  return fs.readFileSync(file, 'utf8').replace(/\/\*[\s\S]*?\*\//g, '');
}

/** Il corpo del blocco di primo livello che si apre con `head {` all'inizio di una riga. */
function block(css: string, head: string): string {
  const match = new RegExp(`^${head.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\s*\\{`, 'm').exec(css);
  if (!match) throw new Error(`blocco non trovato: ${head}`);
  const open = match.index + match[0].length - 1;
  let depth = 0;
  for (let i = open; i < css.length; i++) {
    if (css[i] === '{') depth++;
    else if (css[i] === '}' && --depth === 0) return css.slice(open + 1, i);
  }
  throw new Error(`blocco non chiuso: ${head}`);
}

const canonical = readCss(path.join(STYLES, 'design-tokens-canonical.css'));
const THEMES = {
  light: block(canonical, ':root'),
  dark: block(canonical, '[data-theme="dark"]'),
} as const;
type Theme = keyof typeof THEMES;

/** Una terna HSL del tema, come colore. */
function token(theme: Theme, name: string): string {
  const m = new RegExp(
    `(?:^|[;\\s])${name}\\s*:\\s*([\\d.]+)\\s+([\\d.]+)%\\s+([\\d.]+)%\\s*;`
  ).exec(THEMES[theme]);
  if (!m) throw new Error(`${name} non è una terna HSL nel blocco ${theme}`);
  return `hsl(${m[1]} ${m[2]}% ${m[3]}%)`;
}

const ENTITIES = [
  'game',
  'player',
  'session',
  'agent',
  'kb',
  'chat',
  'event',
  'toolkit',
  'tool',
] as const;

/** I fondi pieni che portano l'inchiostro: le entità e i due inchiostri di stato usati come fondo. */
const FILLS = [...ENTITIES, 'success-ink', 'warning-ink'] as const;

describe('#4562 — il token --c-on-entity', () => {
  it.each(FILLS.flatMap(fill => (['light', 'dark'] as const).map(theme => [fill, theme] as const)))(
    'su --c-%s, tema %s: almeno 4,5:1',
    (fill, theme) => {
      const ratio = contrastRatio(token(theme, '--c-on-entity'), token(theme, `--c-${fill}`));
      expect(ratio, `${fill} ${theme}: ${ratio.toFixed(2)}:1`).toBeGreaterThanOrEqual(
        AA_NORMAL_TEXT
      );
    }
  );

  it('esiste come utility di Tailwind: text-on-entity', () => {
    const globals = readCss(path.join(STYLES, 'globals.css'));
    expect(block(globals, '@theme inline')).toMatch(
      /--color-on-entity\s*:\s*hsl\(var\(--c-on-entity\)\)\s*;/
    );
  });
});

// ─── La ricerca nei sorgenti ────────────────────────────────────────────────────────────────

const FILL_NAMES = [...ENTITIES, 'success-ink', 'warning-ink', 'danger'].join('|');

/** Un fondo di entità come classe: `bg-entity-kb`, `bg-entity-kb/90`, `bg-[hsl(var(--c-kb))]`. */
const CLASS_FILL = new RegExp(
  String.raw`^bg-(?:entity-(?:${ENTITIES.join('|')})|\[hsl\(var\(--c-(?:${FILL_NAMES})\)\)\])(?:\/\d+)?$`
);

/**
 * Un fondo di entità in uno `style`, opaco: il token dentro `hsl()` senza alfa, l'utility di
 * Tailwind come variabile (`var(--color-entity-toolkit)`), `entityHsl('x')` senza alfa. Un riflesso
 * trasparente (`hsl(var(--c-session) / 0.55)`) non è il fondo del testo: il fondo è ciò che c'è
 * sotto, e la copertina di `LibroGameDetailView` lo ha scuro in tutti e due i temi.
 */
const STYLE_FILL = new RegExp(
  String.raw`hsl\(var\(--c-(?:${FILL_NAMES})\)\)|var\(--color-entity-(?:${ENTITIES.join('|')})\)|entityHsl\(\s*['"][a-z]+['"]\s*\)|entityHsl\(\s*[\w.]+\s*\)`
);

/** Le proprietà di `style` che dipingono il fondo: un colore di entità in un bordo non conta. */
const BACKGROUND_PROPERTIES = new Set(['background', 'backgroundColor', 'backgroundImage']);

/** Il testo dei valori di sfondo di un attributo `style={{ … }}`. */
function backgroundText(attribute: ts.JsxAttribute, sf: ts.SourceFile): string {
  const expression =
    attribute.initializer && ts.isJsxExpression(attribute.initializer)
      ? attribute.initializer.expression
      : undefined;
  if (!expression || !ts.isObjectLiteralExpression(expression)) return '';
  return expression.properties
    .filter(ts.isPropertyAssignment)
    .filter(p => BACKGROUND_PROPERTIES.has(p.name.getText(sf).replace(/['"]/g, '')))
    .map(p => p.initializer.getText(sf))
    .join(' ');
}

/**
 * L'hover che sposta il fondo verso l'inchiostro: meno opacità al fondo o all'elemento intero, o un
 * filtro di luminosità. Nel chiaro schiariscono un fondo che porta il bianco (`game`, `agent`, `kb`,
 * `toolkit` al 90% scendono fra 4,04 e 4,23:1); `brightness` sotto 100 fa lo stesso nello scuro, dove
 * l'inchiostro è scuro. L'hover resta, come anello: `hover:ring-2 hover:ring-entity-x/40` (#4525).
 */
const LIGHTENING_HOVER =
  /^(?:group-)?hover:(?:bg-entity-[a-z]+\/\d+|bg-\[hsl\(var\(--c-[a-z-]+\)\s*\/\s*[\d.]+\)\]|opacity-[1-9]?\d|brightness-(?!100$)\d+)$/;

const utility = (cls: string): string => cls.slice(cls.lastIndexOf(':') + 1);
const isWhiteInk = (cls: string): boolean => utility(cls) === 'text-white';
const isOnEntityInk = (cls: string): boolean => utility(cls) === 'text-on-entity';
const isFill = (cls: string): boolean => CLASS_FILL.test(utility(cls));

/**
 * `--c-danger` ha un fondo che regge il bianco in nessuno dei due temi (3,69:1 già nel chiaro), quindi
 * neanche `text-on-entity`: lì si usa `bg-destructive text-destructive-foreground`.
 */
const DANGER_FILL = /hsl\(var\(--c-danger\)\)/;

/** Il testo statico di una stringa o di un template: le parti dinamiche diventano uno spazio. */
function literalText(node: ts.Node): string | undefined {
  if (ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node)) return node.text;
  if (ts.isTemplateExpression(node)) {
    return [node.head.text, ...node.templateSpans.map(span => span.literal.text)].join(' ');
  }
  return undefined;
}

/** Le classi di una stringa, e i rami dei ternari che la contengono. */
interface Piece {
  readonly classes: readonly string[];
  readonly sides: ReadonlyMap<ts.ConditionalExpression, boolean>;
}

/** Le stringhe dentro `node`, lui compreso. */
function piecesWithin(node: ts.Node): Piece[] {
  const out: Piece[] = [];
  const visit = (n: ts.Node, sides: ReadonlyMap<ts.ConditionalExpression, boolean>): void => {
    const text = literalText(n);
    if (text !== undefined) out.push({ classes: text.split(/\s+/).filter(Boolean), sides });
    if (ts.isConditionalExpression(n)) {
      visit(n.condition, sides);
      visit(n.whenTrue, new Map(sides).set(n, true));
      visit(n.whenFalse, new Map(sides).set(n, false));
      return;
    }
    n.forEachChild(child => visit(child, sides));
  };
  visit(node, new Map());
  return out;
}

/**
 * Le classi che possono stare insieme sullo stesso elemento: una per ogni scelta dei ternari.
 * I due rami di `a ? x : y` non si applicano mai insieme; `a && x` sì, con quello che c'è
 * intorno. Oltre dieci ternari in un ambito le stringhe si sommano tutte: si segnala di più,
 * mai di meno.
 */
function worldsOf(pieces: readonly Piece[]): string[][] {
  const conditionals = [...new Set(pieces.flatMap(p => [...p.sides.keys()]))];
  if (conditionals.length > 10) return [pieces.flatMap(p => p.classes)];
  const worlds: string[][] = [];
  for (let mask = 0; mask < 1 << conditionals.length; mask++) {
    const side = new Map(conditionals.map((c, i) => [c, (mask & (1 << i)) !== 0]));
    worlds.push(
      pieces
        .filter(p => [...p.sides].every(([c, chosen]) => side.get(c) === chosen))
        .flatMap(p => p.classes)
    );
  }
  return worlds;
}

const CLASS_CALLS = new Set(['clsx', 'cn', 'cx', 'twMerge', 'classNames']);

interface Finding {
  readonly file: string;
  readonly line: number;
  readonly scope: 'stringa' | 'chiamata' | 'array' | 'tag';
  readonly rule: 'bianco' | 'hover' | 'pericolo';
}

/** Le violazioni di un sorgente. */
function findIn(file: string, source: string): Finding[] {
  const sf = ts.createSourceFile(file, source, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
  const findings: Finding[] = [];
  const check = (
    node: ts.Node,
    scope: Finding['scope'],
    pieces: readonly Piece[],
    styleText = ''
  ): void => {
    const rules = new Set<Finding['rule']>();
    for (const classes of worldsOf(pieces)) {
      if (!classes.some(isFill) && !STYLE_FILL.test(styleText)) continue;
      if (classes.some(isWhiteInk)) rules.add('bianco');
      if (classes.some(isOnEntityInk) && classes.some(c => LIGHTENING_HOVER.test(c))) {
        rules.add('hover');
      }
      const danger =
        classes.some(c => isFill(c) && DANGER_FILL.test(c)) || DANGER_FILL.test(styleText);
      if (danger && classes.some(isOnEntityInk)) rules.add('pericolo');
    }
    const line = sf.getLineAndCharacterOfPosition(node.getStart(sf)).line + 1;
    for (const rule of rules) findings.push({ file, line, scope, rule });
  };
  const visit = (node: ts.Node): void => {
    const text = literalText(node);
    if (text !== undefined) {
      check(node, 'stringa', [{ classes: text.split(/\s+/).filter(Boolean), sides: new Map() }]);
    }
    if (ts.isCallExpression(node)) {
      const callee = node.expression;
      if (ts.isIdentifier(callee) && CLASS_CALLS.has(callee.text)) {
        check(node, 'chiamata', node.arguments.flatMap(piecesWithin));
      }
      if (
        ts.isPropertyAccessExpression(callee) &&
        callee.name.text === 'join' &&
        ts.isArrayLiteralExpression(callee.expression)
      ) {
        check(node, 'array', piecesWithin(callee.expression));
      }
    }
    if (ts.isJsxOpeningElement(node) || ts.isJsxSelfClosingElement(node)) {
      const attributes = node.attributes.properties.filter(ts.isJsxAttribute);
      const named = (name: string): ts.JsxAttribute[] =>
        attributes.filter(a => ts.isIdentifier(a.name) && a.name.text === name);
      const pieces = named('className').flatMap(a =>
        a.initializer ? piecesWithin(a.initializer) : []
      );
      const style = named('style')
        .map(a => backgroundText(a, sf))
        .join(' ');
      check(node, 'tag', pieces, style);
    }
    node.forEachChild(visit);
  };
  visit(sf);
  return findings;
}

/** Un prefiltro sul testo: il parser gira solo sui file che nominano un colore di entità. */
const MAY_PAINT_A_FILL = /bg-entity-|--c-|entityHsl|entity/i;

function sourceFiles(dir: string): string[] {
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap(entry => {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      return entry.name === '__tests__' || entry.name === 'node_modules' ? [] : sourceFiles(full);
    }
    return /\.tsx?$/.test(entry.name) && !/\.(?:test|spec|stories)\.|\.d\.ts$/.test(entry.name)
      ? [full]
      : [];
  });
}

describe('#4562 — il rilevatore', () => {
  const findings = (snippet: string): string[] =>
    findIn('x.tsx', snippet)
      .map(f => `${f.scope}:${f.rule}`)
      .sort();

  it('trova il bianco nella stringa, nella chiamata, nell’array e nello style del tag', () => {
    expect(findings(`<b className="bg-entity-game text-white" />`)).toEqual([
      'stringa:bianco',
      'tag:bianco',
    ]);
    expect(findings(`const c = clsx('rounded bg-entity-session', open && 'text-white');`)).toEqual([
      'chiamata:bianco',
    ]);
    expect(
      findings(`const c = ['bg-[hsl(var(--c-success-ink))]', 'text-white'].join(' ');`)
    ).toEqual(['array:bianco']);
    expect(
      findings(`<b className="px-2 text-white" style={{ background: 'hsl(var(--c-game))' }} />`)
    ).toEqual(['tag:bianco']);
    expect(
      findings(`<b className="text-white" style={{ background: entityHsl('game') }} />`)
    ).toEqual(['tag:bianco']);
    expect(
      findings(`<b className="text-white" style={{ background: 'var(--color-entity-toolkit)' }} />`)
    ).toEqual(['tag:bianco']);
  });

  it('trova il bianco che vale in un ramo del ternario insieme al fondo', () => {
    expect(
      findings(`<b className={clsx('px-2 text-white', on ? 'bg-entity-kb' : 'bg-muted')} />`)
    ).toEqual(['chiamata:bianco', 'tag:bianco']);
    expect(
      findings(
        `<b className={on ? 'bg-entity-session' : 'bg-muted'} style={{ color: 'red' }}>{x ? <i className="text-white" /> : null}</b>`
      )
    ).toEqual([]);
  });

  it('trova l’inchiostro su --c-danger, che non lo regge', () => {
    expect(findings(`const c = 'bg-[hsl(var(--c-danger))] text-on-entity';`)).toEqual([
      'stringa:pericolo',
    ]);
    expect(
      findings(`<b className="text-on-entity" style={{ background: 'hsl(var(--c-danger))' }} />`)
    ).toEqual(['tag:pericolo']);
  });

  it('trova l’hover che schiarisce, accanto all’inchiostro', () => {
    expect(findings(`const c = 'bg-entity-kb text-on-entity hover:bg-entity-kb/90';`)).toEqual([
      'stringa:hover',
    ]);
    expect(findings(`const c = 'bg-entity-game text-on-entity hover:opacity-90';`)).toEqual([
      'stringa:hover',
    ]);
    expect(findings(`const c = 'bg-entity-kb text-on-entity hover:brightness-110';`)).toEqual([
      'stringa:hover',
    ]);
    expect(
      findings(
        `const c = 'bg-[hsl(var(--c-warning-ink))] text-on-entity hover:bg-[hsl(var(--c-warning-ink)/0.9)]';`
      )
    ).toEqual(['stringa:hover']);
  });

  it('non segnala l’inchiostro, i commenti, il testo JSX, né il bianco su un altro fondo', () => {
    expect(
      findings(`<b className="bg-entity-kb text-on-entity hover:ring-2 hover:ring-entity-kb/40" />`)
    ).toEqual([]);
    expect(
      findings(`// bg-entity-game text-white\n/* 'bg-entity-kb text-white' */ const a = 1;`)
    ).toEqual([]);
    expect(findings(`<p>L'utente: bg-entity-game text-white</p>`)).toEqual([]);
    expect(findings(`<b className="bg-destructive text-white" />`)).toEqual([]);
    expect(
      findings(`<b className="bg-entity-kb/10 hover:bg-entity-kb/20 text-entity-kb-text" />`)
    ).toEqual([]);
    // un riflesso trasparente su un fondo scuro fisso, e un colore di entità nel solo bordo
    expect(
      findings(
        `<b className="text-white" style={{ background: 'radial-gradient(hsl(var(--c-session) / 0.55), transparent), #111' }} />`
      )
    ).toEqual([]);
    expect(
      findings(
        `<b className="text-white" style={{ background: 'linear-gradient(red, blue)', border: '2px solid var(--color-entity-toolkit)' }} />`
      )
    ).toEqual([]);
    expect(
      findings(`<b className="text-white" style={{ backgroundColor: entityHsl('game', 0.1) }} />`)
    ).toEqual([]);
    // i due rami di un ternario non stanno mai insieme: l'inchiostro è nel ramo pieno, lo hover
    // nel ramo della tinta (HeroSearch)
    expect(
      findings(
        "<b className={`p-2 ${on ? 'bg-entity-kb text-on-entity' : 'bg-entity-kb/10 hover:bg-entity-kb/20'}`} />"
      )
    ).toEqual([]);
    expect(findings(`<b className={on ? 'bg-entity-game' : 'text-white bg-muted'} />`)).toEqual([]);
    // un pulsante che compare al passaggio: l'opacità piena non schiarisce niente
    expect(
      findings(`const c = 'bg-entity-toolkit text-on-entity opacity-0 group-hover:opacity-100';`)
    ).toEqual([]);
  });
});

describe('#4562 — i sorgenti', () => {
  it('nessun text-white su un fondo di entità, nessun hover che schiarisce il fondo dell’inchiostro', () => {
    const offenders = sourceFiles(SRC).flatMap(file => {
      const source = fs.readFileSync(file, 'utf8');
      if (!MAY_PAINT_A_FILL.test(source)) return [];
      const rel = path.relative(SRC, file).replaceAll('\\', '/');
      return findIn(rel, source).map(f => `${f.file}:${f.line} (${f.scope}, ${f.rule})`);
    });
    expect([...new Set(offenders)].sort()).toEqual([]);
  }, 60_000);
});
