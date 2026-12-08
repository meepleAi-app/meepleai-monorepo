/**
 * #5268 — testi che promettevano piani, nomi o limiti che il codice non applica.
 *
 * - La sezione 3 dei termini prometteva funzioni Premium «a pagamento», «query illimitate» ed «elaborazione
 *   prioritaria»: non c'è un modo di pagare, il piano Premium ha un limite di domande al giorno (che l'admin cambia)
 *   e la priorità dei PDF è un controllo dei soli admin. Il testo nuovo è stato approvato nella issue.
 * - Il pannello RAPTOR chiedeva un «piano Pro» che non esiste, ed è bloccato per tutti: nessun piano lo sblocca.
 * - La data dei termini mostrata e `TermsVersion.Current` del backend vanno cambiate insieme (#2954 F1).
 */

import fs from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import en from '@/locales/en.json';
import it_ from '@/locales/it.json';

const LOCALES = { it: it_, en } as const;

type Locale = keyof typeof LOCALES;

const PLAN_NAME = /\b(pro|premium|team|normal|enterprise|free tier)\b/i;

function freemiumModel(locale: Locale): { title: string; content: string } {
  return (
    LOCALES[locale] as unknown as {
      legal: { terms: { sections: { freemiumModel: { title: string; content: string } } } };
    }
  ).legal.terms.sections.freemiumModel;
}

function raptor(locale: Locale): Record<string, unknown> {
  return (
    LOCALES[locale] as unknown as {
      pages: { library: { gameDetail: { kb: { raptor: Record<string, unknown> } } } };
    }
  ).pages.library.gameDetail.kb.raptor;
}

function strings(value: unknown): string[] {
  if (typeof value === 'string') return [value];
  if (value && typeof value === 'object') return Object.values(value).flatMap(strings);
  return [];
}

describe.each(['it', 'en'] as const)('plan promises in %s (#5268)', locale => {
  it('terms §3 promise no payment, no unlimited questions and no priority, and point to /pricing', () => {
    const { title, content } = freemiumModel(locale);
    const text = `${title}\n${content}`;

    expect(text).not.toMatch(/freemium|illimitat|unlimited|priorit|a pagamento|\bpaid\b/i);
    // The limits change from /admin/config/tiers: the legal text writes none of them.
    expect(content).not.toMatch(/\d/);
    expect(content).toContain('](/pricing)');
  });

  it('the RAPTOR panel names no plan, no price and no upgrade', () => {
    const all = strings(raptor(locale)).join('\n');

    expect(all).not.toMatch(PLAN_NAME);
    expect(all).not.toMatch(/[€$£]/);
    expect(all).not.toMatch(/upgrade|passa a|scopri piano/i);
    expect(raptor(locale)).not.toHaveProperty('upgradeLink');
    expect(raptor(locale)).not.toHaveProperty('activeBadge');
  });
});

describe('terms version (#2954 F1, #5268)', () => {
  it('the date shown on /terms is TermsVersion.Current of the backend', () => {
    const repo = path.resolve(__dirname, '../../../../..');
    const backend = fs.readFileSync(
      path.join(
        repo,
        'apps/api/src/Api/BoundedContexts/Authentication/Domain/Constants/TermsVersion.cs'
      ),
      'utf8'
    );
    const page = fs.readFileSync(
      path.join(repo, 'apps/web/src/app/(public)/terms/page.tsx'),
      'utf8'
    );

    const current = /Current\s*=\s*"(\d{4}-\d{2}-\d{2})"/.exec(backend)?.[1];
    const shown = /lastUpdated=\{new Date\('(\d{4}-\d{2}-\d{2})'\)\}/.exec(page)?.[1];

    expect(current).toBeDefined();
    expect(shown).toBe(current);
  });
});
