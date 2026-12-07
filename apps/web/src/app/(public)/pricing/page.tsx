/**
 * /pricing — il guscio server (#4387).
 *
 * Legge i limiti di Free e Premium dalla rotta pubblica `GET /api/v1/tiers` e li passa al corpo
 * client (`./page-client.tsx`), così l'HTML del server ha già le card con i numeri e i nomi dei
 * piani. Prima i piani li leggeva solo il browser, e il server rendeva al loro posto due skeleton:
 * chi non esegue JavaScript (anteprime dei link, crawler, rete lenta) vedeva una pagina prezzi con
 * il solo piano Team e nessun link per registrarsi.
 *
 * ISR `revalidate = 60`, quanto la cache della risposta nel backend (`GetPublicTierLimitsQueryHandler`)
 * e lo `staleTime` del client: lo stesso schema di `(public)/shared-games/page.tsx`. Una lettura
 * fallita non rompe la pagina: il corpo client non riceve piani e li chiede dal browser, come prima.
 * Il timeout tiene la resa al riparo da un backend lento, anche durante la build.
 */

import type { JSX } from 'react';

import { getPublicTiers } from '@/lib/api/public-tiers';
import type { PublicTierLimits } from '@/lib/api/schemas/tier.schemas';

import { PricingPageClient } from './page-client';

export const revalidate = 60;

const SSR_TIMEOUT_MS = 2000;

interface InitialTiers {
  readonly tiers: PublicTierLimits[];
  readonly fetchedAt: number;
}

async function loadInitialTiers(): Promise<InitialTiers | null> {
  try {
    const tiers = await getPublicTiers({
      next: { revalidate: 60 },
      signal: AbortSignal.timeout(SSR_TIMEOUT_MS),
    });
    return { tiers, fetchedAt: Date.now() };
  } catch {
    // Backend irraggiungibile, lento o con una risposta che lo schema rifiuta: niente numeri
    // dal server, li legge il browser.
    return null;
  }
}

export default async function PricingPage(): Promise<JSX.Element> {
  const initial = await loadInitialTiers();

  return (
    <PricingPageClient initialTiers={initial?.tiers} initialTiersFetchedAt={initial?.fetchedAt} />
  );
}
