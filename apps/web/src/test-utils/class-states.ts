/**
 * Il colore che una combinazione di classi di Tailwind dipinge, nei quattro stati che i test di contrasto guardano
 * (#4562): riposo e hover nel tema chiaro, riposo e hover nel tema scuro.
 *
 * - La palette viene dal `theme.css` di Tailwind installato, i token dei due temi da `globals.css`, il fondo della
 *   pagina dal `--bg` dei token canonici (il `body` dipinge `var(--bg)`).
 * - In ogni stato vince, fra le classi che valgono, quella con la specificità più alta: un modificatore `hover:` o
 *   `dark:` aggiunge un selettore, quindi vince chi ne ha di più. A pari modificatori decide l'ordine del foglio, in
 *   cui le regole `dark:` stanno dopo quelle `hover:`; fra due classi con gli stessi modificatori resta l'ultima, come
 *   fa tailwind-merge.
 * - Una classe con un modificatore che il modello non conosce (`focus:`, `disabled:`, `aria-*:`, `peer-*:`, …) non
 *   entra nel calcolo. I modificatori di larghezza (`sm:`, `md:`, …) si leggono come sempre attivi.
 */
import fs from 'node:fs';
import { createRequire } from 'node:module';
import path from 'node:path';

import { modifiersOf, utilityOf } from '@/test-utils/class-scopes';
import { parseCssColor } from '@/test-utils/wcag';

const STYLES = path.resolve(__dirname, '..', 'styles');

/**
 * La palette di Tailwind, `amber-500` → `oklch(…)`. Le tinte senza croma hanno la tonalità `none`, che vale come 0:
 * senza croma la tonalità non sposta il colore.
 */
export const PALETTE: ReadonlyMap<string, string> = new Map(
  [
    ...fs
      .readFileSync(createRequire(__filename).resolve('tailwindcss/theme.css'), 'utf8')
      .matchAll(/--color-([a-z]+-\d{2,3}):\s*(oklch\([^)]*\))\s*;/g),
  ].map(m => [m[1]!, m[2]!.replace(/\bnone\b/g, '0')])
);

export type Theme = 'light' | 'dark';

const GLOBALS = fs.readFileSync(path.join(STYLES, 'globals.css'), 'utf8');
const CANONICAL = fs.readFileSync(path.join(STYLES, 'design-tokens-canonical.css'), 'utf8');
const DARK_START = GLOBALS.indexOf('\n:is(.dark, [data-theme="dark"]) {');
const TOKEN_BLOCK: Record<Theme, string> = {
  light: GLOBALS.slice(GLOBALS.indexOf('\n:root {'), DARK_START),
  dark: GLOBALS.slice(DARK_START, GLOBALS.indexOf('\n}', DARK_START)),
};

/** Il valore di un token di `globals.css` in un tema, come colore, o `undefined` se non è una terna HSL. */
export function tokenColour(theme: Theme, name: string): string | undefined {
  const m = TOKEN_BLOCK[theme].match(
    new RegExp(`\\n\\s*--${name}:\\s*([\\d.]+)\\s+([\\d.]+)%\\s+([\\d.]+)%\\s*;`)
  );
  return m ? `hsl(${m[1]}, ${m[2]}%, ${m[3]}%)` : undefined;
}

const CANONICAL_DARK_AT = CANONICAL.indexOf(':root[data-theme="dark"]');
const CANONICAL_BLOCK: Record<Theme, string> = {
  light: CANONICAL.slice(0, CANONICAL_DARK_AT),
  dark: CANONICAL.slice(CANONICAL_DARK_AT),
};

/** Il colore di entità `--c-<nome>` dei token canonici in un tema (`event`, `event-text`), o `undefined`. */
export function entityColour(theme: Theme, name: string): string | undefined {
  const m = CANONICAL_BLOCK[theme].match(
    new RegExp(`\\n\\s*--c-${name}:\\s*([\\d.]+)\\s+([\\d.]+)%\\s+([\\d.]+)%\\s*;`)
  );
  return m ? `hsl(${m[1]}, ${m[2]}%, ${m[3]}%)` : undefined;
}

function canonicalBg(theme: Theme): string {
  const m = CANONICAL_BLOCK[theme].match(/\n\s*--bg:\s*(#[0-9a-f]{6})\s*;/i);
  if (!m) throw new Error(`--bg non trovato nel blocco ${theme} dei token canonici`);
  return m[1]!;
}

/** Le superfici su cui può stare un elemento senza un fondo suo: la pagina e una card. */
export const SURFACES: Record<Theme, readonly string[]> = {
  light: [canonicalBg('light'), tokenColour('light', 'card')!],
  dark: [canonicalBg('dark'), tokenColour('dark', 'card')!],
};

type Rgb = readonly [number, number, number];
const toHex = (rgb: Rgb): string =>
  `#${rgb
    .map(c =>
      Math.round(Math.min(1, Math.max(0, c)) * 255)
        .toString(16)
        .padStart(2, '0')
    )
    .join('')}`;

/** `top` con opacità `alpha` sopra il colore opaco `bottom`, come il browser compone un colore traslucido. */
export function over(top: string, alpha: number, bottom: string): string {
  if (alpha >= 1) return top;
  const t = parseCssColor(top);
  const b = parseCssColor(bottom);
  return toHex(t.map((c, i) => c * alpha + b[i]! * (1 - alpha)) as unknown as Rgb);
}

/** Un colore con la sua opacità. */
export interface Paint {
  readonly colour: string;
  readonly alpha: number;
}

const alphaOf = (suffix: string | undefined): number => (suffix ? Number(suffix) / 100 : 1);

/**
 * Il colore fisso di un'utility `text-*` o `bg-*`, o `undefined` se non è fisso: una tinta della palette (anche con
 * `/alfa`), `white`, `black`, o un colore arbitrario fra parentesi quadre (un esadecimale, `hsl()`/`hsla()`,
 * `rgb()`/`rgba()`).
 */
export function fixedPaint(utility: string, prefix: 'text-' | 'bg-'): Paint | undefined {
  if (!utility.startsWith(prefix)) return undefined;
  const rest = utility.slice(prefix.length);
  const tint = /^([a-z]+-\d{2,3})(?:\/(\d+))?$/.exec(rest);
  if (tint) {
    const colour = PALETTE.get(tint[1]!);
    return colour ? { colour, alpha: alphaOf(tint[2]) } : undefined;
  }
  const plain = /^(white|black)(?:\/(\d+))?$/.exec(rest);
  if (plain)
    return { colour: plain[1] === 'white' ? '#ffffff' : '#000000', alpha: alphaOf(plain[2]) };
  const hex = /^\[(#[\da-f]{6})\]$/i.exec(rest);
  if (hex) return { colour: hex[1]!, alpha: 1 };
  const hsl =
    /^\[hsla?\((\d+(?:\.\d+)?)[,_ ]+(\d+(?:\.\d+)?)%[,_ ]+(\d+(?:\.\d+)?)%(?:[,_ ]+(?:\/[_ ]*)?(\d*\.?\d+)(%?))?\)\]$/.exec(
      rest
    );
  if (hsl) {
    const alpha = hsl[4] === undefined ? 1 : Number(hsl[4]) / (hsl[5] ? 100 : 1);
    return { colour: `hsl(${hsl[1]}, ${hsl[2]}%, ${hsl[3]}%)`, alpha };
  }
  const rgb =
    /^\[rgba?\((\d+)[,_ ]+(\d+)[,_ ]+(\d+)(?:[,_ ]+(?:\/[_ ]*)?(\d*\.?\d+)(%?))?\)\]$/.exec(rest);
  if (rgb) {
    const alpha = rgb[4] === undefined ? 1 : Number(rgb[4]) / (rgb[5] ? 100 : 1);
    return { colour: `rgb(${rgb[1]}, ${rgb[2]}, ${rgb[3]})`, alpha };
  }
  return undefined;
}

/**
 * Il colore di un'utility di token in un tema, o `undefined`: un token di `globals.css` (`text-muted-foreground`,
 * `bg-muted/70`) o un colore di entità (`text-entity-event`, `bg-entity-game/10`).
 */
export function tokenPaint(
  utility: string,
  prefix: 'text-' | 'bg-',
  theme: Theme
): Paint | undefined {
  if (!utility.startsWith(prefix)) return undefined;
  const m = /^([a-z]+(?:-[a-z]+)*)(?:\/(\d+))?$/.exec(utility.slice(prefix.length));
  if (!m) return undefined;
  const name = m[1]!;
  const colour = name.startsWith('entity-')
    ? entityColour(theme, name.slice('entity-'.length))
    : tokenColour(theme, name);
  return colour ? { colour, alpha: alphaOf(m[2]) } : undefined;
}

/** Le utility `text-*` che non sono un colore. */
const TEXT_NOT_COLOUR =
  /^text-(?:xs|sm|base|lg|[2-9]?xl|\[\d[^\]]*\]|left|center|right|start|end|justify|ellipsis|clip|wrap|nowrap|balance|pretty)$/;

/** Le utility `bg-*` che non toccano il colore né l'immagine di fondo: posizione, ripetizione, ritaglio, fusione. */
const BG_NOT_PAINT =
  /^bg-(?:auto|cover|contain|center|top|bottom|left|right|(?:left|right)-(?:top|bottom)|no-repeat|repeat(?:-x|-y|-round|-space)?|fixed|local|scroll|clip-[a-z]+|origin-[a-z]+|blend-[a-z-]+)$/;

export const isTextColour = (u: string): boolean =>
  u.startsWith('text-') && !TEXT_NOT_COLOUR.test(u);
/** Un'utility che dipinge il fondo: un colore, o un'immagine come un gradiente. */
export const isBackground = (u: string): boolean => u.startsWith('bg-') && !BG_NOT_PAINT.test(u);
/** L'opacità che l'elemento prende in uno stato (`opacity-90`, `hover:opacity-90`). */
export const isOpacity = (u: string): boolean => /^opacity-\d+$/.test(u);

const RESPONSIVE = new Set(['sm', 'md', 'lg', 'xl', '2xl']);

/** I modificatori di stato di una classe, o `undefined` se ne ha uno che il modello non conosce. */
export function stateOf(className: string): ReadonlySet<string> | undefined {
  const state = new Set<string>();
  for (const modifier of modifiersOf(className)) {
    if (RESPONSIVE.has(modifier)) continue;
    if (modifier === 'hover' || modifier === 'group-hover') state.add('hover');
    else if (modifier === 'dark') state.add('dark');
    else return undefined;
  }
  return state;
}

export interface State {
  readonly name: string;
  readonly mods: ReadonlySet<string>;
  readonly theme: Theme;
}

export const STATES: readonly State[] = [
  { name: 'riposo', mods: new Set<string>(), theme: 'light' },
  { name: 'hover', mods: new Set(['hover']), theme: 'light' },
  { name: 'scuro', mods: new Set(['dark']), theme: 'dark' },
  { name: 'scuro, hover', mods: new Set(['dark', 'hover']), theme: 'dark' },
];

/** La classe che vince nello stato fra quelle accettate, o `undefined`: vedi la cascata in testa al modulo. */
export function winner(
  classes: readonly string[],
  mods: ReadonlySet<string>,
  accept: (utility: string) => boolean
): string | undefined {
  let best: { cls: string; rank: number } | undefined;
  for (const cls of classes) {
    if (!accept(utilityOf(cls))) continue;
    const state = stateOf(cls);
    if (!state || ![...state].every(m => mods.has(m))) continue;
    // Più modificatori vincono; a pari numero `dark:` sta dopo `hover:` nel foglio.
    const rank = state.size * 2 + (state.has('dark') ? 1 : 0);
    if (!best || rank >= best.rank) best = { cls, rank };
  }
  return best?.cls;
}
