/**
 * #5305 (tappa 1 di #5297): le otto tinte del gioco. I valori stanno in un solo posto,
 * `design-tokens-canonical.css` (blocchi `[data-tint="…"]`), e questo test li rilegge da lì.
 *
 * - L'elenco è chiuso: esattamente le otto tinte della spec, con i fondi della spec.
 * - Ogni coppia testo/fondo supera AA (4,5): testo della fascia, pulsante primario, pulsante secondario.
 * - I pulsanti si distinguono dalla fascia (WCAG 1.4.11, ≥ 3): il fondo, oppure il bordo dove il fondo
 *   non basta (il secondario bianco su Sabbia).
 * - La pastiglia dello stato delle regole supera AA in tutti e quattro gli stati (#5315).
 * - La fascia resta nella sua tinta in tema scuro: nessuna `--tint-*` nei blocchi del tema scuro.
 * - I nomi del CSS sono quelli dell'enum del client (`GameTintSchema`).
 *
 * Le misure usano `test-utils/wcag`, indipendente dal codice sotto esame.
 */
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { describe, expect, it } from 'vitest';

import { GAME_TINTS } from '@/components/ui/game-tint';
import { AA_NORMAL_TEXT, contrastRatio, parseCssColor } from '@/test-utils/wcag';

const CANONICAL = readFileSync(
  resolve(__dirname, '..', '..', 'styles', 'design-tokens-canonical.css'),
  'utf8'
);

/** I fondi della spec (§ «Le otto tinte»), copiati da lì: il test fissa l'elenco chiuso. */
const SPEC_BANDS: Record<string, string> = {
  Bosco: '#2f5a3f',
  Notte: '#1f3a5f',
  Petrolio: '#0f5e63',
  Bordeaux: '#6b1f2f',
  Viola: '#4b2a6b',
  Terracotta: '#9a3f1c',
  Grafite: '#33363b',
  Sabbia: '#ecdfc6',
};

const UI_COMPONENT_CONTRAST = 3;

function tintBlocks(css: string): Map<string, Record<string, string>> {
  const blocks = new Map<string, Record<string, string>>();
  for (const m of css.matchAll(/\[data-tint=["']([A-Za-z]+)["']\]\s*\{([^}]*)\}/g)) {
    const vars: Record<string, string> = {};
    for (const v of m[2]!.matchAll(/(--tint-[a-z-]+)\s*:\s*([^;]+);/g)) {
      vars[v[1]!] = v[2]!.trim();
    }
    blocks.set(m[1]!, vars);
  }
  return blocks;
}

/**
 * Un colore `rgba(r, g, b, a)` steso su un fondo opaco, come `rgb(…)`. `contrastRatio` ignora l'alfa: senza questo
 * passo il chip bianco al 16% varrebbe come bianco pieno. Lancia su un colore che non sa leggere.
 */
function composite(top: string, base: string): string {
  const m = /^rgba\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*,\s*([\d.]+)\s*\)$/i.exec(top.trim());
  if (!m) throw new Error(`composite: not an rgba() colour: "${top}"`);
  const alpha = Number(m[4]);
  const under = parseCssColor(base);
  const channels = [m[1], m[2], m[3]].map((c, i) =>
    Math.round(Number(c) * alpha + under[i]! * 255 * (1 - alpha))
  );
  return `rgb(${channels.join(', ')})`;
}

function darkThemeBlocks(css: string): string {
  return [...css.matchAll(/\[data-theme=["']dark["']\][^{]*\{([^}]*)\}/g)]
    .map(m => m[1])
    .join('\n');
}

const blocks = tintBlocks(CANONICAL);

describe('le otto tinte del gioco (#5305)', () => {
  it('sono esattamente quelle della spec, con i fondi della spec', () => {
    expect([...blocks.keys()].sort()).toEqual(Object.keys(SPEC_BANDS).sort());
    for (const [name, band] of Object.entries(SPEC_BANDS)) {
      expect(blocks.get(name)?.['--tint-bg']?.toLowerCase(), name).toBe(band);
    }
  });

  it('hanno gli stessi nomi dell’enum del client', () => {
    expect([...blocks.keys()].sort()).toEqual([...GAME_TINTS].sort());
  });

  it.each(Object.keys(SPEC_BANDS))('%s: testo e pulsanti superano AA', name => {
    const t = blocks.get(name)!;
    expect(
      contrastRatio(t['--tint-fg']!, t['--tint-bg']!),
      'testo della fascia'
    ).toBeGreaterThanOrEqual(AA_NORMAL_TEXT);
    expect(
      contrastRatio(t['--tint-cta-fg']!, t['--tint-cta-bg']!),
      'pulsante primario'
    ).toBeGreaterThanOrEqual(AA_NORMAL_TEXT);
    expect(
      contrastRatio(t['--tint-alt-fg']!, t['--tint-alt-bg']!),
      'pulsante secondario'
    ).toBeGreaterThanOrEqual(AA_NORMAL_TEXT);
  });

  it.each(Object.keys(SPEC_BANDS))('%s: i pulsanti si distinguono dalla fascia', name => {
    const t = blocks.get(name)!;
    expect(contrastRatio(t['--tint-cta-bg']!, t['--tint-bg']!), 'primario').toBeGreaterThanOrEqual(
      UI_COMPONENT_CONTRAST
    );
    const altFill = contrastRatio(t['--tint-alt-bg']!, t['--tint-bg']!);
    const altBorder =
      t['--tint-alt-border'] && t['--tint-alt-border'] !== 'transparent'
        ? contrastRatio(t['--tint-alt-border'], t['--tint-bg']!)
        : 0;
    expect(Math.max(altFill, altBorder), 'secondario: fondo o bordo').toBeGreaterThanOrEqual(
      UI_COMPONENT_CONTRAST
    );
  });

  // #5315: la pastiglia dello stato delle regole. Il testo dei quattro stati («Regole pronte», «Regole in
  // preparazione», «Regole da caricare», «Regole: dichiara di avere il gioco») ha lo stesso colore, quello della
  // fascia; il pallino a cerchio degli ultimi tre è nello stesso colore, quindi la stessa misura copre anche il suo
  // 3:1 (WCAG 1.4.11). Il fondo del chip è trasparente: si misura composto sulla fascia, come lo vede chi guarda. Il
  // pallino pieno di «Regole pronte» (`--c-success`) non si misura: è `aria-hidden` e lo stato lo dice il testo accanto.
  // Questa misura legge solo i token. Che il componente disegni proprio questa coppia lo fissa `GameBand.test.tsx`, in
  // tutti e quattro gli stati: la fascia è `bg-tint text-tint-fg`, la pastiglia è `bg-tint-chip` e né lei né i suoi
  // antenati fino alla fascia hanno un colore del testo proprio, e il pallino a cerchio è `border-current`.
  it.each(Object.keys(SPEC_BANDS))('%s: la pastiglia delle regole supera AA', name => {
    const t = blocks.get(name)!;
    const chip = composite(t['--tint-chip-bg']!, t['--tint-bg']!);
    expect(
      contrastRatio(t['--tint-fg']!, chip),
      'testo e pallino a cerchio'
    ).toBeGreaterThanOrEqual(AA_NORMAL_TEXT);
  });

  it('restano nella loro tinta in tema scuro', () => {
    const dark = darkThemeBlocks(CANONICAL);
    expect(dark.length).toBeGreaterThan(0);
    expect(dark).not.toMatch(/--tint-/);
  });
});
