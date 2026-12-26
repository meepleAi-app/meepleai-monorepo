/**
 * Le classi di Tailwind che possono finire sullo stesso elemento, lette dai sorgenti con il parser di TypeScript
 * (#4562). Per i test che cercano coppie di classi, come un fondo e il colore del testo che ci sta sopra.
 *
 * Il parser, non le regex: un commento, o un apostrofo nel testo JSX, non sono classi. Quattro ambiti, perché i
 * componenti compongono le classi in modi diversi e ESLint vede solo il primo:
 * - `stringa`: una stringa o un template, da solo;
 * - `chiamata`: gli argomenti di `clsx`, `cn`, `cx`, `twMerge`, `classNames`;
 * - `array`: un array letterale unito con `.join(…)`;
 * - `tag`: un tag JSX, con le classi di `className` e il testo dei valori di sfondo di `style`.
 *
 * In ogni ambito, i due rami di un ternario (`a ? x : y`) non stanno mai insieme: le classi si leggono per «mondi»,
 * uno per ogni scelta dei ternari. `a && x` invece sì, con quello che c'è intorno.
 *
 * Cosa non vede: una classe che arriva da una mappa o da una variabile definita altrove, e un colore che il
 * componente riceve come prop.
 */
import fs from 'node:fs';
import path from 'node:path';

import ts from 'typescript';

export type ScopeKind = 'stringa' | 'chiamata' | 'array' | 'tag';

export interface ClassScope {
  readonly kind: ScopeKind;
  /** La riga dell'ambito, da 1. */
  readonly line: number;
  /** Dove sta l'ambito nel sorgente, in caratteri: per sapere se uno sta dentro un altro. */
  readonly start: number;
  readonly end: number;
  /** Le combinazioni di classi possibili sull'elemento: una per ogni scelta dei ternari. */
  readonly worlds: readonly (readonly string[])[];
  /** Per un tag: i valori delle proprietà di sfondo di `style`, come testo. Altrimenti vuoto. */
  readonly styleBackground: string;
}

/** L'utility di una classe, senza i modificatori davanti (`dark:hover:text-white` → `text-white`). */
export function utilityOf(className: string): string {
  return className.slice(className.lastIndexOf(':') + 1);
}

/** I modificatori di una classe (`dark:hover:bg-x` → `['dark', 'hover']`). */
export function modifiersOf(className: string): string[] {
  const parts = className.split(':');
  return parts.slice(0, -1);
}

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

const split = (text: string): string[] => text.split(/\s+/).filter(Boolean);

/** Le stringhe dentro `node`, lui compreso. */
function piecesWithin(node: ts.Node): Piece[] {
  const out: Piece[] = [];
  const visit = (n: ts.Node, sides: ReadonlyMap<ts.ConditionalExpression, boolean>): void => {
    const text = literalText(n);
    if (text !== undefined) out.push({ classes: split(text), sides });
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
 * Le classi che possono stare insieme sullo stesso elemento: una per ogni scelta dei ternari. Oltre dieci ternari
 * in un ambito le stringhe si sommano tutte: chi cerca coppie ne trova di più, mai di meno.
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

/** Le proprietà di `style` che dipingono il fondo: un colore in un bordo non è il fondo del testo. */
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

/** Gli ambiti di classi di un sorgente TSX, nell'ordine in cui il parser li incontra. */
export function classScopes(file: string, source: string): ClassScope[] {
  const sf = ts.createSourceFile(file, source, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
  const scopes: ClassScope[] = [];
  const add = (
    node: ts.Node,
    kind: ScopeKind,
    pieces: readonly Piece[],
    styleBackground = ''
  ): void => {
    const start = node.getStart(sf);
    const line = sf.getLineAndCharacterOfPosition(start).line + 1;
    scopes.push({
      kind,
      line,
      start,
      end: node.getEnd(),
      worlds: worldsOf(pieces),
      styleBackground,
    });
  };
  const visit = (node: ts.Node): void => {
    const text = literalText(node);
    if (text !== undefined) add(node, 'stringa', [{ classes: split(text), sides: new Map() }]);
    if (ts.isCallExpression(node)) {
      const callee = node.expression;
      if (ts.isIdentifier(callee) && CLASS_CALLS.has(callee.text)) {
        add(node, 'chiamata', node.arguments.flatMap(piecesWithin));
      }
      if (
        ts.isPropertyAccessExpression(callee) &&
        callee.name.text === 'join' &&
        ts.isArrayLiteralExpression(callee.expression)
      ) {
        add(node, 'array', piecesWithin(callee.expression));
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
      add(node, 'tag', pieces, style);
    }
    node.forEachChild(visit);
  };
  visit(sf);
  return scopes;
}

/** I sorgenti `.ts`/`.tsx` sotto `dir`, senza test, storie, dichiarazioni e cartelle `__tests__`. */
export function sourceFiles(dir: string): string[] {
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
