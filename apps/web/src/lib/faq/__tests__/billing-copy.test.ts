/**
 * #5249 — le FAQ sul costo e sull'alpha dicono solo ciò che è vero oggi.
 *
 * `q13` («MeepleAI è gratuito?») prometteva 50 domande al giorno, un piano «Pro» a circa €5 al mese e «3 mesi Pro
 * gratis» ai membri alpha: un altro nome, un altro prezzo e altri numeri rispetto a `/pricing`, che li legge dai piani
 * applicati. `q9` scriveva a mano «100 msg/giorno». `q1` e `q14` davano il go-live per il secondo trimestre del 2026,
 * una data già passata; `q1` descriveva inviti fra utenti che il codice non permette, e `q14` rimandava a `/changelog`,
 * che non esiste.
 */

import fs from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import en from '@/locales/en.json';
import it_ from '@/locales/it.json';

type FaqItem = { question: string; short: string; long: string };

const LOCALES = { it: it_, en } as const;

function items(locale: keyof typeof LOCALES): Record<string, FaqItem> {
  return (LOCALES[locale] as unknown as { pages: { faq: { items: Record<string, FaqItem> } } })
    .pages.faq.items;
}

function text(faq: FaqItem): string {
  return `${faq.question}\n${faq.short}\n${faq.long}`;
}

/** The routes of `src/app`, without route groups: `/join`, `/pricing`, `/accept-invite`… */
function appRoutes(): Set<string> {
  const appDir = path.resolve(__dirname, '../../../app');
  const routes = new Set<string>();
  const walk = (dir: string, segments: string[]) => {
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      if (!entry.isDirectory()) {
        if (/^page\.(tsx|ts|jsx|js)$/.test(entry.name)) routes.add('/' + segments.join('/'));
        continue;
      }
      if (entry.name.startsWith('_') || entry.name.startsWith('@') || entry.name === '__tests__')
        continue;
      const isGroup = entry.name.startsWith('(') && entry.name.endsWith(')');
      walk(path.join(dir, entry.name), isGroup ? segments : [...segments, entry.name]);
    }
  };
  walk(appDir, []);
  return routes;
}

describe.each(['it', 'en'] as const)('FAQ in %s (#5249)', locale => {
  it('q13 writes no number, price or plan name: the plans and their limits are on /pricing', () => {
    const q13 = text(items(locale).q13);

    expect(q13).not.toMatch(/\d/);
    expect(q13).not.toMatch(/[€$£]/);
    expect(q13).not.toMatch(/\b(pro|premium|team|normal|free tier)\b/i);
    expect(items(locale).q13.long).toContain('`/pricing`');
  });

  it('q13 promises neither toolkits, private agents nor free months', () => {
    expect(text(items(locale).q13)).not.toMatch(
      /toolkit|agent[ei]?\s+priv|private\s+agent|mesi|months/i
    );
  });

  it('q9 writes no daily limit by hand: it is the plan’s, on /pricing', () => {
    const q9 = text(items(locale).q9);

    expect(q9).not.toMatch(/\d+\s*(msg|messag|domand|question)/i);
    expect(items(locale).q9.long).toContain('`/pricing`');
  });

  it.each(['q1', 'q13'])('%s names no year', id => {
    expect(text(items(locale)[id])).not.toMatch(/20\d\d/);
  });

  it('q14 names only the start of the alpha, and estimates no go-live', () => {
    const start = locale === 'it' ? 'gennaio 2026' : 'January 2026';
    const q14 = text(items(locale).q14);

    expect(q14).toContain(start);
    const rest = q14.split(start).join('');
    expect(rest).not.toMatch(/20\d\d/);
    expect(rest).not.toMatch(/\bQ[1-4]\b|stim|estimat|expect|prevedi/i);
  });

  // Only the answers of this issue: q8 also names a route that does not exist (`/shared-chats`), outside #5249.
  it('every path q1, q9, q13 and q14 write as code is a page of the app', () => {
    const routes = appRoutes();
    const written = ['q1', 'q9', 'q13', 'q14']
      .map(id => items(locale)[id])
      .flatMap(faq => [...text(faq).matchAll(/`(\/[^`\s]*)`/g)].map(match => match[1]))
      .map(route => route.replace(/\/+$/, '') || '/');

    expect(written.length).toBeGreaterThan(0);
    expect(written.filter(route => !routes.has(route))).toEqual([]);
  });
});
