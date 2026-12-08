/**
 * #5249 — le FAQ sul costo e sull'alpha dicono solo ciò che è vero oggi.
 *
 * `q13` («MeepleAI è gratuito?») prometteva 50 domande al giorno, un piano «Pro» a circa €5 al mese e «3 mesi Pro
 * gratis» ai membri alpha: un altro nome, un altro prezzo e altri numeri rispetto a `/pricing`, che li legge dai piani
 * applicati. `q1` e `q14` davano il go-live per il secondo trimestre del 2026, una data già passata. Ora `q13` non
 * scrive numeri, prezzi né nomi di piano e rimanda a `/pricing`; nessuna delle tre ha una data stimata.
 */

import { describe, expect, it } from 'vitest';

import en from '@/locales/en.json';
import it_ from '@/locales/it.json';

type FaqItem = { question: string; short: string; long: string };

const LOCALES = { it: it_, en } as const;

function item(locale: keyof typeof LOCALES, id: string): FaqItem {
  const items = (
    LOCALES[locale] as unknown as { pages: { faq: { items: Record<string, FaqItem> } } }
  ).pages.faq.items;
  return items[id];
}

function text(faq: FaqItem): string {
  return `${faq.question}\n${faq.short}\n${faq.long}`;
}

describe.each(['it', 'en'] as const)('FAQ in %s (#5249)', locale => {
  it('q13 writes no number, price or plan name: the plans and their limits are on /pricing', () => {
    const q13 = text(item(locale, 'q13'));

    expect(q13).not.toMatch(/\d/);
    expect(q13).not.toMatch(/[€$£]/);
    expect(q13).not.toMatch(/\b(pro|premium|team|free tier)\b/i);
    expect(item(locale, 'q13').long).toContain('`/pricing`');
  });

  it('q13 promises neither toolkits, private agents nor free months', () => {
    const q13 = text(item(locale, 'q13'));

    expect(q13).not.toMatch(/toolkit|agent[ei]?\s+priv|private\s+agent|mesi|months/i);
  });

  it.each(['q1', 'q13', 'q14'])('%s gives no estimated date', id => {
    expect(text(item(locale, id))).not.toMatch(/\bQ[1-4]\s*20\d\d\b|stimat|estimat/i);
  });
});
