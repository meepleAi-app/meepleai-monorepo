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
 * fallita in build o in sviluppo lascia i piani al browser; a runtime l'errore risale, così Next
 * tiene l'ultima pagina buona invece di metterne in cache una senza piani (`./load-initial-tiers.ts`).
 */

import type { JSX } from 'react';

import { loadInitialTiers } from './load-initial-tiers';
import { PricingPageClient } from './page-client';

import type { Metadata } from 'next';

export const metadata: Metadata = {
  title: 'Prezzi · MeepleAI',
};

export const revalidate = 60;

export default async function PricingPage(): Promise<JSX.Element> {
  const initial = await loadInitialTiers();

  return (
    <PricingPageClient initialTiers={initial?.tiers} initialTiersFetchedAt={initial?.fetchedAt} />
  );
}
