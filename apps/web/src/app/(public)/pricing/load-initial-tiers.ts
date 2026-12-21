/**
 * La lettura dei piani per la resa server di `/pricing` (#4387).
 *
 * Sta fuori da `page.tsx` perché una pagina di Next può esportare solo i nomi che Next conosce, e
 * questa funzione si prova da sola.
 *
 * **Quando un errore si tollera.** La pagina è ISR (`revalidate = 60`). A runtime ogni rigenerazione
 * ha già una pagina precedente, almeno quella della build: se la lettura fallisce e l'errore risale,
 * Next tiene quella e riprova. Se l'errore venisse ingoiato, la resa «riuscirebbe» senza piani e Next
 * metterebbe in cache, al posto della pagina buona, una pagina senza le card di Free e Premium: per
 * almeno un minuto, e con poco traffico per molto di più. Quindi l'errore si tollera solo dove una
 * pagina precedente non c'è: durante la build (`next build` imposta `NEXT_PHASE` prima del
 * prerender), quando l'API di solito non è raggiungibile, e in sviluppo. In quei casi il corpo client
 * non riceve piani e li chiede il browser.
 *
 * **Il timeout** vale per la build e per una lettura senza voce nella cache dei dati di Next. Nelle
 * rigenerazioni ISR, secondo il codice di Next 16.4.1, il `signal` non arriva alla fetch.
 */

import { getPublicTiers } from '@/lib/api/public-tiers';
import type { PublicTierLimits } from '@/lib/api/schemas/tier.schemas';

/** Quanto la resa aspetta la rotta prima di rinunciare. */
export const SSR_TIMEOUT_MS = 2000;

export interface InitialTiers {
  readonly tiers: PublicTierLimits[];
  /** Quando il server ha letto i piani, in millisecondi dall'epoca. */
  readonly fetchedAt: number;
}

type Env = Readonly<Record<string, string | undefined>>;

function toleratesReadFailure(env: Env): boolean {
  return env.NEXT_PHASE === 'phase-production-build' || env.NODE_ENV !== 'production';
}

/**
 * @param env L'ambiente da cui leggere la fase di Next: `process.env`, tranne nei test.
 * @returns I piani e l'ora della lettura, oppure `null` se la lettura è fallita dove si tollera.
 * @throws L'errore della lettura, a runtime in produzione.
 */
export async function loadInitialTiers(env: Env = process.env): Promise<InitialTiers | null> {
  try {
    const tiers = await getPublicTiers({
      next: { revalidate: 60 },
      signal: AbortSignal.timeout(SSR_TIMEOUT_MS),
    });
    return { tiers, fetchedAt: Date.now() };
  } catch (error) {
    if (!toleratesReadFailure(env)) throw error;

    // Backend irraggiungibile, lento o con una risposta che lo schema rifiuta: niente numeri dal
    // server, li legge il browser. Il motivo resta nel log della build o del server di sviluppo.
    console.warn(
      `[pricing] lettura dei piani sul server non riuscita, li leggerà il browser: ${String(error)}`
    );
    return null;
  }
}
