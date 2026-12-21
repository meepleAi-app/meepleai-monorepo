/**
 * #5278 — la quota delle traduzioni del gamebook prometteva un acquisto che non esiste.
 *
 * `hardLimit` diceva «acquista crediti per continuare» e `upgrade` «Acquista crediti»: in alpha non si compra
 * niente, i crediti non esistono, e la quota non blocca — `TranslateGamebookSegmentQueryHandler` e
 * `TranslateGamebookTextQueryHandler` registrano l'uso dopo una traduzione riuscita, senza controllarlo prima.
 * Il testo descrive ciò che succede davvero: la quota è finita, e per ora si può continuare.
 */

import { describe, expect, it } from 'vitest';

import en from '@/locales/en.json';
import it_ from '@/locales/it.json';

const LOCALES = { it: it_, en } as const;

type Locale = keyof typeof LOCALES;

const PURCHASE =
  /acquist|compra|credit|\bbuy\b|purchase|€|\bpaga\b|\bpay\b|stripe|upgrade|premium/i;

function quota(locale: Locale): Record<string, unknown> {
  return (
    LOCALES[locale] as unknown as {
      gamebook: { index: { quota: Record<string, unknown> } };
    }
  ).gamebook.index.quota;
}

describe.each(['it', 'en'] as const)('gamebook quota texts in %s (#5278)', locale => {
  it('promise no purchase, no credits and no payment', () => {
    for (const [key, value] of Object.entries(quota(locale))) {
      expect(typeof value, key).toBe('string');
      expect(value as string, key).not.toMatch(PURCHASE);
    }
  });

  it('have no upgrade label: nothing on the page offers one', () => {
    expect(quota(locale)).not.toHaveProperty('upgrade');
  });

  it('say that translating goes on after the quota is reached, because nothing blocks it', () => {
    expect(quota(locale).hardLimit).toMatch(
      locale === 'it' ? /continuare a tradurre/ : /keep translating/
    );
  });
});
