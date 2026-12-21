import { describe, it, expect } from 'vitest';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { AA_NORMAL_TEXT, contrastRatio, parseCssColor, relativeLuminance } from '@/test-utils/wcag';

// #5396: in the dark theme --muted-foreground (0 0% 60%, #999999) on bg-muted (0 0% 20%) gave 4.43:1, under AA. It is
// the pair of the inactive tabs (tabs.tsx), of the counters on a muted chip and of the pressed chips of the game chat.
// Decision of 2026-12-16 (option A): the text gets lighter, 0 0% 64% (#a3a3a3); --muted stays lighter than --card, so
// a muted surface still reads as raised on a dark card. The cut of the blocks, the page and over() are those of
// destructive-text-5133.test.ts.
const STYLES = resolve(__dirname, '..', '..', 'styles');
const CSS = readFileSync(resolve(STYLES, 'globals.css'), 'utf8');
const CANONICAL = readFileSync(resolve(STYLES, 'design-tokens-canonical.css'), 'utf8');

const DARK_START = CSS.indexOf('\n:is(.dark, [data-theme="dark"]) {');
const LIGHT = CSS.slice(CSS.indexOf('\n:root {'), DARK_START);
const DARK = CSS.slice(DARK_START, CSS.indexOf('\n}', DARK_START));

function triplet(block: string, name: string): string {
  const m = block.match(new RegExp(`\\n\\s*${name}:\\s*([\\d.]+\\s+[\\d.]+%\\s+[\\d.]+%)\\s*;`));
  if (!m) throw new Error(`${name} not found as an HSL triplet`);
  return m[1].replace(/\s+/g, ' ');
}

const hsl = (block: string, name: string) => `hsl(${triplet(block, name)})`;

function page(theme: 'light' | 'dark'): string {
  const darkAt = CANONICAL.indexOf(':root[data-theme="dark"]');
  const block = theme === 'light' ? CANONICAL.slice(0, darkAt) : CANONICAL.slice(darkAt);
  const m = block.match(/\n\s*--bg:\s*(#[0-9a-f]{6})\s*;/i);
  if (!m) throw new Error(`--bg not found in the ${theme} block of the canonical tokens`);
  return m[1];
}

/** `top` at `alpha` over the opaque `bottom`, as the browser composites a translucent fill. */
function over(top: string, alpha: number, bottom: string): string {
  const t = parseCssColor(top);
  const b = parseCssColor(bottom);
  const [r, g, bl] = t.map((c, i) => Math.round((c * alpha + b[i] * (1 - alpha)) * 255));
  return `rgb(${r}, ${g}, ${bl})`;
}

const BLOCKS = { light: LIGHT, dark: DARK } as const;

describe('--muted-foreground in the dark theme (#5396)', () => {
  it('is the decided value', () => {
    expect(triplet(DARK, '--muted-foreground')).toBe('0 0% 64%');
  });

  it('keeps --muted lighter than --card, so a muted surface still reads as raised', () => {
    expect(relativeLuminance(hsl(DARK, '--muted'))).toBeGreaterThan(
      relativeLuminance(hsl(DARK, '--card'))
    );
  });
});

describe('--muted-foreground reaches AA on every surface it is written on (#5396)', () => {
  const cases = (['light', 'dark'] as const).flatMap(theme => {
    const block = BLOCKS[theme];
    return [
      [theme, 'the page', () => page(theme)],
      [theme, '--background', () => hsl(block, '--background')],
      [theme, '--card', () => hsl(block, '--card')],
      [theme, '--popover', () => hsl(block, '--popover')],
      [theme, 'bg-muted', () => hsl(block, '--muted')],
      [
        theme,
        'bg-muted/80 over a card',
        () => over(hsl(block, '--muted'), 0.8, hsl(block, '--card')),
      ],
    ] as const;
  });

  it.each(cases)('%s theme, on %s', (theme, _, surface) => {
    const text = hsl(BLOCKS[theme], '--muted-foreground');
    expect(contrastRatio(text, surface())).toBeGreaterThanOrEqual(AA_NORMAL_TEXT);
  });
});
