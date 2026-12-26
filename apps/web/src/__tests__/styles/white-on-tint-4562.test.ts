/**
 * #4562, fetta 2: il testo bianco su una tinta della palette di Tailwind si legge in AA, a riposo e in hover.
 *
 * Le tinte medie col bianco stanno sotto 4,5:1 in qualsiasi tema: la palette non cambia col tema. Col bianco,
 * misurato dalla palette di Tailwind 4.3.3: ambra 2,15 (`-500`) e 3,19 (`-600`), arancio 2,89 e 3,59, verde 2,22
 * e 3,22, smeraldo 2,46 e 3,67, viola 4,12 (`-500`). La regola decisa il 2026-12-26 è quella di #4564: tinta
 * `-700`, hover `-800`, testo bianco. Un hover che schiarisce (`opacity`, `brightness` sopra 100, o una tinta più
 * chiara) riporta il bianco sotto soglia: anche lì, `-800`.
 *
 * Il test legge i sorgenti con `class-scopes` (stringa, chiamata `clsx`/`cn`, array, tag; i rami di un ternario
 * separati) e in ogni combinazione di classi risolve, in quattro stati (riposo, hover, scuro, scuro con hover),
 * il fondo e il colore del testo che vincono: fra le classi che valgono in quello stato, quella con più
 * modificatori. Dove il testo è bianco e il fondo è una tinta della palette, o un colore arbitrario (un `hsl()`
 * o un esadecimale fra parentesi quadre), il rapporto deve essere almeno 4,5:1. Una tinta con alfa si compone sul
 * bianco, la superficie peggiore per un testo bianco.
 *
 * Non chiede contrasto dove le WCAG non lo chiedono o dove non c'è testo da leggere:
 * - un componente inattivo (1.4.3): lo stile con `cursor-not-allowed`;
 * - uno stato in cui l'elemento è invisibile (`opacity-0`).
 *
 * Cosa non vede:
 * - le classi che arrivano da una mappa o da una variabile, e i colori ricevuti come prop;
 * - un fondo dato dallo `style` del tag, che copre quello delle classi: i colori per giocatore
 *   (`hsl(${hue}, 60%, 55%)`), seguiti in #5632. Le classi di quel tag non entrano nel calcolo;
 * - gli stati che non modella: `focus:`, `active:`, `disabled:`, `aria-*:`, `data-*:`, `group-*:` diversi da
 *   `group-hover:`, `peer-*:`. Una classe con uno di quei modificatori non entra nel calcolo;
 * - i colori di entità e i token di tema: li copre `on-entity-ink-4562.test.ts`.
 */
import fs from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import {
  classScopes,
  modifiersOf,
  sourceFiles,
  utilityOf,
  type ClassScope,
} from '@/test-utils/class-scopes';
import { AA_NORMAL_TEXT, contrastRatio, parseCssColor } from '@/test-utils/wcag';

const SRC = path.resolve(__dirname, '../..');

/** La palette di Tailwind, `ambra-500` → `oklch(…)`, dal `theme.css` installato. */
const PALETTE: ReadonlyMap<string, string> = new Map(
  [
    ...fs
      .readFileSync(createRequire(__filename).resolve('tailwindcss/theme.css'), 'utf8')
      .matchAll(/--color-([a-z]+-\d{2,3}):\s*(oklch\([^)]*\))\s*;/g),
  ].map(m => [m[1]!, m[2]!])
);

const WHITE = '#ffffff';

type Rgb = readonly [number, number, number];
const toHex = (rgb: Rgb): string =>
  `#${rgb
    .map(c =>
      Math.round(Math.min(1, Math.max(0, c)) * 255)
        .toString(16)
        .padStart(2, '0')
    )
    .join('')}`;
/** `colour` con opacità `alpha` sopra il bianco. */
const overWhite = (colour: string, alpha: number): string =>
  toHex(parseCssColor(colour).map(c => c * alpha + (1 - alpha)) as unknown as Rgb);

/** Il colore di una classe di fondo, o `undefined` se non è una tinta della palette né un colore arbitrario. */
function fillColour(utility: string): string | undefined {
  const tint = /^bg-([a-z]+-\d{2,3})(?:\/(\d+))?$/.exec(utility);
  if (tint) {
    const colour = PALETTE.get(tint[1]!);
    if (!colour) return undefined;
    return tint[2] ? overWhite(colour, Number(tint[2]) / 100) : colour;
  }
  const hsl = /^bg-\[hsl\((\d+(?:\.\d+)?)[,_ ]+(\d+(?:\.\d+)?)%[,_ ]+(\d+(?:\.\d+)?)%\)\]$/.exec(
    utility
  );
  if (hsl) return `hsl(${hsl[1]}, ${hsl[2]}%, ${hsl[3]}%)`;
  const hex = /^bg-\[(#[\da-f]{6})\]$/i.exec(utility);
  if (hex) return hex[1]!;
  return undefined;
}

/** Le utility `text-*` che non sono un colore. */
const TEXT_NOT_COLOUR =
  /^text-(?:xs|sm|base|lg|[2-9]?xl|\[\d[^\]]*\]|left|center|right|start|end|justify|ellipsis|clip|wrap|nowrap|balance|pretty)$/;

const RESPONSIVE = new Set(['sm', 'md', 'lg', 'xl', '2xl']);

/** I modificatori di stato di una classe, o `undefined` se ne ha uno che il test non modella. */
function stateOf(className: string): ReadonlySet<string> | undefined {
  const state = new Set<string>();
  for (const modifier of modifiersOf(className)) {
    if (RESPONSIVE.has(modifier)) continue;
    if (modifier === 'hover' || modifier === 'group-hover') state.add('hover');
    else if (modifier === 'dark') state.add('dark');
    else return undefined;
  }
  return state;
}

const STATES = [
  { name: 'riposo', mods: new Set<string>() },
  { name: 'hover', mods: new Set(['hover']) },
  { name: 'scuro', mods: new Set(['dark']) },
  { name: 'scuro, hover', mods: new Set(['dark', 'hover']) },
] as const;

/** Fra le classi che valgono nello stato, quella con più modificatori; a pari merito, l'ultima. */
function winner(
  classes: readonly string[],
  mods: ReadonlySet<string>,
  accept: (utility: string) => boolean
): string | undefined {
  let best: { cls: string; weight: number } | undefined;
  for (const cls of classes) {
    if (!accept(utilityOf(cls))) continue;
    const state = stateOf(cls);
    if (!state || ![...state].every(m => mods.has(m))) continue;
    if (!best || state.size >= best.weight) best = { cls, weight: state.size };
  }
  return best?.cls;
}

const isTextColour = (u: string): boolean => u.startsWith('text-') && !TEXT_NOT_COLOUR.test(u);
const isBackground = (u: string): boolean => u.startsWith('bg-');
/** L'opacità che l'elemento prende in uno stato (`opacity-90`, `hover:opacity-90`). */
const isOpacity = (u: string): boolean => /^opacity-\d+$/.test(u);
/** Un filtro che schiarisce (`brightness-110`). */
const LIGHTENING_FILTER = /^brightness-(\d+)$/;

interface TintFinding {
  readonly line: number;
  readonly state: string;
  readonly fill: string;
  readonly ratio: number;
}

/** Le combinazioni bianco su tinta sotto 4,5:1 di un sorgente. */
function findWhiteOnTint(file: string, source: string): TintFinding[] {
  const out: TintFinding[] = [];
  const seen = new Set<string>();
  const scopes = classScopes(file, source);
  // Un tag con un fondo nello `style`: lì il colore delle classi non è quello che si vede.
  const styled = scopes.filter(s => s.kind === 'tag' && s.styleBackground !== '');
  const underStyle = (scope: ClassScope): boolean =>
    styled.some(t => t.start <= scope.start && scope.end <= t.end);
  for (const scope of scopes) {
    if (underStyle(scope)) continue;
    for (const classes of scope.worlds) {
      // WCAG 1.4.3: un componente inattivo non ha requisiti di contrasto.
      if (classes.includes('cursor-not-allowed')) continue;
      for (const { name, mods } of STATES) {
        const ink = winner(classes, mods, isTextColour);
        if (!ink || utilityOf(ink) !== 'text-white') continue;
        const fillClass = winner(classes, mods, isBackground);
        const fill = fillClass && fillColour(utilityOf(fillClass));
        if (!fill || !fillClass) continue;
        const opacityClass = winner(classes, mods, isOpacity);
        const alpha = opacityClass
          ? Number(utilityOf(opacityClass).slice('opacity-'.length)) / 100
          : 1;
        // Invisibile in questo stato: non c'è testo da leggere.
        if (alpha === 0) continue;
        const filterClass = winner(classes, mods, u => LIGHTENING_FILTER.test(u));
        const brightness = filterClass
          ? Number(LIGHTENING_FILTER.exec(utilityOf(filterClass))![1])
          : 100;
        const ratio =
          brightness > 100 ? 0 : contrastRatio(WHITE, alpha < 1 ? overWhite(fill, alpha) : fill);
        if (ratio >= AA_NORMAL_TEXT) continue;
        const key = `${scope.line}|${name}|${fillClass}`;
        if (seen.has(key)) continue;
        seen.add(key);
        const label = [fillClass, opacityClass, filterClass].filter(Boolean).join(' ');
        out.push({ line: scope.line, state: name, fill: label, ratio });
      }
    }
  }
  return out;
}

describe('#4562 fetta 2 — il rilevatore del bianco su una tinta', () => {
  const found = (snippet: string): string[] =>
    findWhiteOnTint('x.tsx', snippet)
      .map(f => `${f.state}:${f.fill}`)
      .sort();

  it('trova la tinta media col bianco, a riposo e in hover', () => {
    expect(found(`const c = 'bg-amber-500 text-white';`)).toContain('riposo:bg-amber-500');
    expect(found(`const c = 'bg-amber-700 text-white hover:bg-amber-600';`)).toContain(
      'hover:hover:bg-amber-600'
    );
    expect(found(`const c = clsx('text-white', on ? 'bg-emerald-600' : 'bg-muted');`)).toContain(
      'riposo:bg-emerald-600'
    );
    expect(found(`const c = 'bg-[hsl(142,70%,45%)] text-white';`)).toContain(
      'riposo:bg-[hsl(142,70%,45%)]'
    );
    expect(found(`const c = 'bg-amber-700 text-white hover:bg-[hsl(25,95%,45%)]';`)).toContain(
      'hover:hover:bg-[hsl(25,95%,45%)]'
    );
  });

  it('trova la tinta che cade solo nel tema scuro', () => {
    expect(
      found(
        `const c = 'bg-blue-600 hover:bg-blue-700 dark:bg-blue-500 dark:hover:bg-blue-700 text-white';`
      )
    ).toEqual(['scuro:dark:bg-blue-500']);
  });

  it('trova l’hover che schiarisce una tinta che reggeva', () => {
    expect(found(`const c = 'bg-amber-700 text-white hover:opacity-90';`)).toContain(
      'hover:bg-amber-700 hover:opacity-90'
    );
    expect(found(`const c = 'bg-amber-700 text-white hover:brightness-110';`)).toContain(
      'hover:bg-amber-700 hover:brightness-110'
    );
    expect(found(`const c = 'bg-amber-700/90 text-white';`)).toContain('riposo:bg-amber-700/90');
  });

  it('non segnala la tinta -700 con hover -800, né il bianco che non vince, né gli altri fondi', () => {
    expect(found(`const c = 'bg-amber-700 text-white hover:bg-amber-800';`)).toEqual([]);
    expect(found(`const c = 'bg-orange-700 hover:bg-orange-800 text-white';`)).toEqual([]);
    expect(found(`const c = 'bg-amber-500 text-amber-950';`)).toEqual([]);
    expect(found(`const c = 'bg-amber-500 text-white dark:text-amber-950';`)).toEqual([
      'hover:bg-amber-500',
      'riposo:bg-amber-500',
    ]);
    expect(found(`const c = 'bg-primary text-white';`)).toEqual([]);
    expect(found(`const c = 'bg-amber-700 text-white disabled:bg-amber-300';`)).toEqual([]);
    expect(
      found(`<b className={on ? 'bg-amber-700 text-white' : 'bg-amber-100 text-amber-900'} />`)
    ).toEqual([]);
  });
  it('non chiede contrasto a ciò che non si vede o non si può usare', () => {
    // WCAG 1.4.3: un componente inattivo non ha requisiti; `cursor-not-allowed` è il suo stile
    expect(found(`const c = 'bg-orange-300 text-white cursor-not-allowed opacity-60';`)).toEqual(
      []
    );
    // invisibile a riposo, compare al passaggio: conta solo lo hover
    expect(found(`const c = 'bg-red-500 text-white opacity-0 group-hover:opacity-100';`)).toEqual([
      'hover:bg-red-500 group-hover:opacity-100',
      'scuro, hover:bg-red-500 group-hover:opacity-100',
    ]);
    // lo style del tag copre il fondo delle classi: quel colore non è il fondo del testo
    expect(
      found(
        `<b className="bg-amber-500 text-white" style={{ background: \`hsl(\${h} 55% 30%)\` }} />`
      )
    ).toEqual([]);
  });
});

describe('#4562 fetta 2 — i sorgenti', () => {
  /** Un prefiltro sul testo: il parser gira solo sui file con un testo bianco. */
  const MAY_MATCH = /text-white/;

  it('nessun testo bianco su una tinta sotto 4,5:1, a riposo, in hover, nel chiaro e nello scuro', () => {
    const offenders = sourceFiles(SRC).flatMap(file => {
      const source = fs.readFileSync(file, 'utf8');
      if (!MAY_MATCH.test(source)) return [];
      const rel = path.relative(SRC, file).replaceAll('\\', '/');
      return findWhiteOnTint(rel, source).map(
        f => `${rel}:${f.line} (${f.state}: ${f.fill}, ${f.ratio.toFixed(2)})`
      );
    });
    expect([...new Set(offenders)].sort()).toEqual([]);
  }, 60_000);
});
