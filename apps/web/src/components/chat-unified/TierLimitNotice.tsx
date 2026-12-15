/**
 * TierLimitNotice — #4168 (5g-b), #5286, #5367.
 *
 * Il backend ha fermato la domanda con `TIER_LIMIT_EXCEEDED`: il piano dell'utente prevede un
 * numero di domande al giorno, e per oggi sono finite. Non è un guasto, quindi non usa il banner
 * d'errore: dice cosa è successo e a che ora riparte il conteggio, e basta. Nessun rimando ai
 * piani e nessuna offerta (#5286): `upgradeUrl` arriva col limite, ma qui non si mostra.
 *
 * I campi sono gli stessi del 403 `tier_limit_exceeded` (`limitType`, `current`, `max`,
 * `upgradeUrl`) più `resetsAt`, che qui arrivano dentro l'evento Error dello stream.
 */

'use client';

import React from 'react';

import { TIER_LIMIT_TITLE, tierLimitMessage, type TierLimit } from '@/lib/tier-limit';

// Chi leggeva la quota da qui continua a trovarla: la lettura sta in lib, la usano anche gli hook.
export {
  readTierLimit,
  TIER_LIMIT_EXCEEDED,
  tierLimitMessage,
  type TierLimit,
} from '@/lib/tier-limit';

export interface TierLimitNoticeProps {
  limit: TierLimit;
}

export function TierLimitNotice({ limit }: TierLimitNoticeProps): React.JSX.Element {
  return (
    <div
      data-testid="tier-limit-exceeded"
      className="flex items-start gap-2 rounded-lg border border-border-strong bg-muted p-3 text-sm text-foreground"
    >
      <span aria-hidden="true">⏳</span>
      <div>
        <p className="font-semibold">{TIER_LIMIT_TITLE}</p>
        <p>{tierLimitMessage(limit)}</p>
      </div>
    </div>
  );
}

export interface TierLimitRegionProps {
  /** Il limite da spiegare, o `null` finché non c'è niente da dire. */
  limit: TierLimit | null;
  /** I margini che la vista dà all'avviso. Valgono solo quando l'avviso c'è. */
  className?: string;
}

/**
 * Il posto in cui l'avviso compare. È nella pagina da subito, vuoto: l'avviso arriva dopo l'invio
 * e senza che il fuoco si sposti, e una regione viva montata già piena non viene annunciata da
 * tutti gli screen reader. Una che c'è da prima e poi si riempie, sì.
 */
export function TierLimitRegion({ limit, className }: TierLimitRegionProps): React.JSX.Element {
  return (
    <div role="status" data-testid="tier-limit-region" className={limit ? className : undefined}>
      {limit && <TierLimitNotice limit={limit} />}
    </div>
  );
}
