/**
 * GameDetailCommunityGate - Unit tests (Issue #1465).
 *
 * Pure presentational empty-state for the community variant of /games/[id].
 * Test matrix (Crispin):
 *   T1. Renders default icon + title + description + cta.
 *   T2. Custom icon override.
 *   T3. onAdd fires on CTA click.
 *   T4. data-slot attributes.
 *   T5. DS-15 entity-game token (icon circle).
 *   T6. className composition.
 *   T7. The CTA is readable in both themes (#5315).
 */

import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { resolve } from 'node:path';

import { fireEvent, render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { AA_NORMAL_TEXT, contrastRatio, parseCssColor } from '@/test-utils/wcag';

import { GameDetailCommunityGate } from '../GameDetailCommunityGate';

const CANONICAL = readFileSync(
  resolve(__dirname, '..', '..', '..', '..', 'styles', 'design-tokens-canonical.css'),
  'utf8'
);
const TAILWIND_THEME = readFileSync(
  createRequire(import.meta.url).resolve('tailwindcss/theme.css'),
  'utf8'
);
const DARK_AT = CANONICAL.indexOf(':root[data-theme="dark"]');

/** The colour a `bg-*` utility paints, in one theme: an entity token of the canonical file, or Tailwind's palette. */
function fill(utility: string, theme: 'light' | 'dark'): string {
  const entity = /^bg-entity-([a-z]+)$/.exec(utility);
  if (entity) {
    const block = theme === 'light' ? CANONICAL.slice(0, DARK_AT) : CANONICAL.slice(DARK_AT);
    const m = new RegExp(`\\n\\s*--c-${entity[1]}:\\s*([\\d.]+\\s+[\\d.]+%\\s+[\\d.]+%)\\s*;`).exec(
      block
    );
    if (!m) throw new Error(`--c-${entity[1]} not found in the ${theme} block`);
    return `hsl(${m[1]})`;
  }
  const palette = /^bg-([a-z]+-\d+)$/.exec(utility);
  if (palette) {
    const m = new RegExp(`--color-${palette[1]}:\\s*([^;]+);`).exec(TAILWIND_THEME);
    if (!m) throw new Error(`--color-${palette[1]} not found in Tailwind's theme`);
    return m[1]!.trim();
  }
  throw new Error(`fill: cannot read ${utility}`);
}

const baseProps = {
  title: 'Aggiungi alla libreria',
  description: 'Aggiungi questo gioco per sbloccare sessioni e statistiche.',
  ctaLabel: '+ Aggiungi a libreria',
  onAdd: () => {},
};

describe('GameDetailCommunityGate (Issue #1465)', () => {
  // T1
  it('renders default icon, title, description and cta', () => {
    render(<GameDetailCommunityGate {...baseProps} />);
    expect(screen.getByText('📘')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Aggiungi alla libreria' })).toBeInTheDocument();
    expect(
      screen.getByText('Aggiungi questo gioco per sbloccare sessioni e statistiche.')
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: '+ Aggiungi a libreria' })).toBeInTheDocument();
  });

  // T2
  it('honors a custom icon', () => {
    render(<GameDetailCommunityGate {...baseProps} icon="🌐" />);
    expect(screen.getByText('🌐')).toBeInTheDocument();
    expect(screen.queryByText('📘')).not.toBeInTheDocument();
  });

  // T3
  it('fires onAdd when the CTA is clicked', () => {
    const onAdd = vi.fn();
    render(<GameDetailCommunityGate {...baseProps} onAdd={onAdd} />);
    fireEvent.click(screen.getByRole('button', { name: '+ Aggiungi a libreria' }));
    expect(onAdd).toHaveBeenCalledTimes(1);
  });

  // T4
  it('exposes data-slot for the card and cta', () => {
    const { container } = render(<GameDetailCommunityGate {...baseProps} />);
    expect(container.querySelector('[data-slot="game-detail-community-gate"]')).toBeInTheDocument();
    expect(
      container.querySelector('[data-slot="game-detail-community-gate-cta"]')
    ).toBeInTheDocument();
  });

  // T5
  it('uses DS-15 entity-game tokens for the tinted icon circle', () => {
    const { container } = render(<GameDetailCommunityGate {...baseProps} />);
    // Icon circle: tinted background + entity foreground.
    const circle = container.querySelector('[aria-hidden="true"]');
    expect(circle).toHaveClass('bg-entity-game/12');
    expect(circle).toHaveClass('text-entity-game');
  });

  // T7 — #5315: the chat tab of /games/[id] shows this gate to every user who does not have the game. The CTA used to
  // be white on bg-entity-game, which the dark theme lightens to hsl(28 95% 58%): 2.36:1.
  it('the CTA is readable in both themes', () => {
    // The conversion of Tailwind's palette, checked on a colour with a known value: CSS Color 4's red.
    expect(parseCssColor('oklch(62.8% 0.2577 29.23)').map(c => Math.round(c * 255))).toEqual([
      255, 0, 0,
    ]);

    render(<GameDetailCommunityGate {...baseProps} />);
    const classes = screen.getByRole('button', { name: baseProps.ctaLabel }).className.split(/\s+/);
    expect(classes).toContain('text-white');
    // No `dark:` override: the same fill in both themes, unless a class says otherwise.
    expect(classes.filter(c => c.startsWith('dark:'))).toEqual([]);
    const utility = classes.find(c => /^bg-[a-z]+-[a-z0-9]+$/.test(c));
    expect(utility, 'the CTA has a solid fill').toBeDefined();

    for (const theme of ['light', 'dark'] as const) {
      expect(contrastRatio('#ffffff', fill(utility!, theme)), theme).toBeGreaterThanOrEqual(
        AA_NORMAL_TEXT
      );
    }
  });

  // T6
  it('composes custom className with base classes', () => {
    const { container } = render(<GameDetailCommunityGate {...baseProps} className="extra" />);
    const card = container.querySelector('[data-slot="game-detail-community-gate"]');
    expect(card).toHaveClass('extra');
    expect(card).toHaveClass('bg-card');
    expect(card).toHaveClass('border-dashed');
  });
});
