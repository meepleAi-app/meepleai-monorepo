/**
 * #5278 — `/gamebook` simulava l'acquisto di crediti: pacchetti a €5/€20/€35, «Stripe powered», «Paga €…»,
 * «Crediti aggiunti!» dopo un timer, senza salvare niente. L'API non ha pagamenti né crediti, e la quota delle
 * traduzioni non blocca.
 *
 * Questi test montano la vista con il catalogo vero (italiano e inglese), non con un dizionario scritto a mano:
 * le etichette dell'acquisto stavano anche nel componente, fuori dai locales, e un test sui soli locales non le
 * vedeva.
 */

import { fireEvent, render } from '@testing-library/react';
import type { ComponentType, ReactNode } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { gamebookIndexFixtures } from '@/lib/gamebook-index';
import { EnglishIntl, ItalianIntl } from '@/test-utils/intl-wrapper';

const routerPush = vi.fn();

vi.mock('next/navigation', () => ({
  useSearchParams: () => ({ get: () => null, toString: () => '' }),
  useRouter: () => ({ push: routerPush, replace: vi.fn() }),
}));

const useGamebooksMock = vi.fn();
const useQuotaInfoMock = vi.fn();

vi.mock('@/hooks/queries/useGamebooks', () => ({
  useGamebooks: () => useGamebooksMock(),
  useQuotaInfo: () => useQuotaInfoMock(),
}));

import { GamebookIndexView } from '../GamebookIndexView';

const PURCHASE = /€|stripe|\bpaga\b|\bpay\b|credit|acquist|\bbuy\b|purchase|checkout/i;

type Kind = 'quota-soft' | 'quota-hard';

function success<T>(data: T) {
  return { data, isPending: false, isLoading: false, isError: false, isSuccess: true, error: null };
}

function renderAt(kind: Kind, wrapper: ComponentType<{ children: ReactNode }>): void {
  useGamebooksMock.mockReturnValue(success(gamebookIndexFixtures[kind].gamebooks));
  useQuotaInfoMock.mockReturnValue(success(gamebookIndexFixtures[kind].quota));
  render(<GamebookIndexView />, { wrapper });
}

beforeEach(() => {
  routerPush.mockClear();
  // The 90% warning remembered its dismissal here: a clean store is the first visit of the month.
  window.sessionStorage.clear();
  window.localStorage.clear();
});

describe.each([
  ['it', ItalianIntl],
  ['en', EnglishIntl],
] as const)('/gamebook offers no purchase (%s, #5278)', (_locale, wrapper) => {
  it.each(['quota-soft', 'quota-hard'] as const)(
    'at %s no dialog opens and nothing shows a price, a payment or credits',
    kind => {
      renderAt(kind, wrapper);

      expect(document.querySelector('[role="dialog"]')).toBeNull();
      expect(document.querySelector('[data-slot="quota-widget-upgrade-cta"]')).toBeNull();
      expect(document.body.textContent).not.toMatch(PURCHASE);
    }
  );

  it('at quota-hard the banner does not announce a block, because translating is not blocked', () => {
    renderAt('quota-hard', wrapper);

    const banner = document.querySelector('[data-slot="quota-widget-hard-banner"]');
    expect(banner).not.toBeNull();
    expect(banner).not.toHaveAttribute('role', 'alert');
  });

  it('at quota-hard «add manual» still goes to the upload', () => {
    renderAt('quota-hard', wrapper);

    fireEvent.click(document.querySelector('[data-slot="gamebook-hero-cta"]')!);

    expect(routerPush).toHaveBeenCalledWith('/gamebook/upload');
  });
});
