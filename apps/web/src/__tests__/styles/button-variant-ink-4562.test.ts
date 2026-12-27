/**
 * #4562, fetta 4 (punto 6): il testo di ogni variante del `Button` primitivo si legge in AA sul fondo della variante
 * stessa, in tutti e due i temi, a riposo e al passaggio del mouse.
 *
 * Il fondo di una variante è una sola classe, `bg-<token>/(--btn-fill)` o `bg-(--btn-tone)/(--btn-fill)`, e `hover:`,
 * `dark:` e `dark:hover:` cambiano solo le variabili (#4548); lo stesso fa `link` col suo testo e `--btn-ink`. Il test
 * legge le classi che `buttonVariants` produce, risolve in ogni stato il valore vincente di `--btn-tone`,
 * `--btn-fill` e `--btn-ink` con la cascata di `class-states`, compone il fondo sulla pagina e su una card, e misura
 * il testo della variante. `link` non ha fondo: il suo testo sta sulla pagina o sulla card.
 *
 * Un tono è un token (`hsl(var(--card))`), `transparent`, o un token scurito col nero, `color-mix(in oklab, …, black
 * N%)`: il test mescola in oklab, come il browser.
 *
 * Fuori dal test: `tint` e `tint-secondary`, i cui colori vengono dalla tinta del gioco, calcolata a runtime dentro
 * uno scope `[data-tint]`; e i colori che un consumatore passa al pulsante, che misurano i test delle fette 1–3.
 */
import { describe, expect, it } from 'vitest';

import { buttonVariants } from '@/components/ui/primitives/button';
import { utilityOf } from '@/test-utils/class-scopes';
import {
  SURFACES,
  STATES,
  over,
  tokenColour,
  winner,
  type State,
  type Theme,
} from '@/test-utils/class-states';
import { AA_NORMAL_TEXT, contrastRatio, parseCssColor } from '@/test-utils/wcag';

const VARIANTS = ['default', 'destructive', 'outline', 'secondary', 'ghost', 'link'] as const;

const toLinear = (c: number): number => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
const toSrgb = (c: number): number => {
  const v = Math.min(1, Math.max(0, c));
  return v <= 0.0031308 ? 12.92 * v : 1.055 * v ** (1 / 2.4) - 0.055;
};
const hex = (channels: readonly number[]): string =>
  `#${channels
    .map(c =>
      Math.round(c * 255)
        .toString(16)
        .padStart(2, '0')
    )
    .join('')}`;

/** `color-mix(in oklab, <colore>, black <frazione>)`: in oklab il nero è zero, quindi il mix scala le tre coordinate. */
function mixWithBlack(css: string, black: number): string {
  const [r, g, b] = parseCssColor(css).map(toLinear) as [number, number, number];
  const l = Math.cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
  const m = Math.cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
  const s = Math.cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
  const k = 1 - black;
  const L = (0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s) * k;
  const A = (1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s) * k;
  const B = (0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s) * k;
  const l3 = (L + 0.3963377774 * A + 0.2158037573 * B) ** 3;
  const m3 = (L - 0.1055613458 * A - 0.0638541728 * B) ** 3;
  const s3 = (L - 0.0894841775 * A - 1.291485548 * B) ** 3;
  return hex(
    [
      4.0767416621 * l3 - 3.3077115913 * m3 + 0.2309699292 * s3,
      -1.2684380046 * l3 + 2.6097574011 * m3 - 0.3413193965 * s3,
      -0.0041960863 * l3 - 0.7034186147 * m3 + 1.707614701 * s3,
    ].map(toSrgb)
  );
}

/** Il valore vincente di `--btn-<name>` nello stato, con gli `_` di Tailwind tornati spazi. */
function variable(classes: readonly string[], name: string, state: State): string | undefined {
  const prefix = `[--btn-${name}:`;
  const cls = winner(classes, state.mods, u => u.startsWith(prefix));
  return cls === undefined ? undefined : utilityOf(cls).slice(prefix.length, -1).replace(/_/g, ' ');
}

const fraction = (value: string | undefined): number =>
  value === undefined ? 1 : Number(value.replace('%', '')) / 100;

function token(theme: Theme, name: string): string {
  const colour = tokenColour(theme, name);
  if (colour === undefined) throw new Error(`token sconosciuto: --${name}`);
  return colour;
}

/** Un tono: un token, `transparent`, o un token scurito col nero in oklab. */
function toneOf(value: string, theme: Theme): { colour: string; alpha: number } {
  if (value === 'transparent') return { colour: '#000000', alpha: 0 };
  const plain = /^hsl\(var\(--([a-z-]+)\)\)$/.exec(value);
  if (plain) return { colour: token(theme, plain[1]!), alpha: 1 };
  const mixed = /^color-mix\(in oklab,\s*hsl\(var\(--([a-z-]+)\)\),\s*black (\d+)%\)$/.exec(value);
  if (mixed)
    return { colour: mixWithBlack(token(theme, mixed[1]!), Number(mixed[2]) / 100), alpha: 1 };
  throw new Error(`tono che il test non sa leggere: ${value}`);
}

/** I casi in cui il testo di una variante, date le sue classi, sta sotto 4,5:1. */
function variantInkFailures(classes: readonly string[]): string[] {
  const base = classes.filter(c => !c.includes(':') || c.startsWith('['));
  const fill = base.find(c => c.startsWith('bg-'));
  const ink = base.find(
    c => /^text-[a-z-]+(\/\(--btn-ink\))?$/.test(c) && !/^text-(xs|sm|base|lg|xl)$/.test(c)
  );
  if (!ink) throw new Error(`nessun testo fra le classi: ${classes.join(' ')}`);
  const inkToken = ink.slice('text-'.length).replace('/(--btn-ink)', '');
  const out: string[] = [];
  for (const state of STATES) {
    for (const ground of SURFACES[state.theme]) {
      let back = ground;
      if (fill === 'bg-(--btn-tone)/(--btn-fill)') {
        const tone = toneOf(variable(classes, 'tone', state) ?? 'transparent', state.theme);
        back = over(tone.colour, tone.alpha * fraction(variable(classes, 'fill', state)), ground);
      } else if (fill) {
        const name = /^bg-([a-z-]+)\/\(--btn-fill\)$/.exec(fill)?.[1];
        if (!name) throw new Error(`fondo che il test non sa leggere: ${fill}`);
        back = over(token(state.theme, name), fraction(variable(classes, 'fill', state)), ground);
      }
      const inkAlpha = ink.endsWith('/(--btn-ink)') ? fraction(variable(classes, 'ink', state)) : 1;
      const ratio = contrastRatio(over(token(state.theme, inkToken), inkAlpha, back), back);
      if (ratio < AA_NORMAL_TEXT) out.push(`${state.name} su ${ground}: ${ratio.toFixed(2)}`);
    }
  }
  return [...new Set(out)];
}

describe('#4562 fetta 4 — il rilevatore del testo delle varianti', () => {
  it('mescola col nero in oklab come il browser', () => {
    // oklab L = 0,5 su un grigio è #636363; il nero al 100% è il nero.
    expect(mixWithBlack('#ffffff', 0.5)).toBe('#636363');
    expect(mixWithBlack('#ffffff', 1)).toBe('#000000');
    expect(mixWithBlack('#3366cc', 0)).toBe('#3366cc');
  });

  it('trova uno hover che schiarisce il fondo sotto un testo bianco, e non uno che lo scurisce', () => {
    const secondary = (hover: string): string[] => [
      'bg-(--btn-tone)/(--btn-fill)',
      'text-secondary-foreground',
      '[--btn-tone:hsl(var(--secondary))]',
      '[--btn-fill:100%]',
      hover,
      'dark:[--btn-fill:90%]',
      'dark:hover:[--btn-tone:hsl(var(--secondary))]',
      'dark:hover:[--btn-fill:100%]',
    ];
    expect(variantInkFailures(secondary('hover:[--btn-fill:85%]')).join()).toContain('hover');
    expect(
      variantInkFailures(
        secondary('hover:[--btn-tone:color-mix(in_oklab,hsl(var(--secondary)),black_15%)]')
      )
    ).toEqual([]);
  });

  it('trova un testo di link che si attenua in hover', () => {
    const link = (hover: string): string[] => [
      'text-primary/(--btn-ink)',
      '[--btn-ink:100%]',
      hover,
    ];
    expect(variantInkFailures(link('hover:[--btn-ink:80%]')).join()).toContain('hover');
    expect(variantInkFailures(link('hover:decoration-2'))).toEqual([]);
  });
});

describe('#4562 fetta 4 — le varianti del Button', () => {
  it.each(VARIANTS)('%s: il testo sta sopra 4,5:1 in ogni tema e stato', variant => {
    expect(variantInkFailures(buttonVariants({ variant }).split(/\s+/))).toEqual([]);
  });
});
