/**
 * La quota del piano — #4168 (5g-b), #5286, #5367.
 *
 * Il backend ferma una domanda oltre la quota con il codice `TIER_LIMIT_EXCEEDED`: nello stream è
 * un evento Error, fuori dallo stream il 403 `tier_limit_exceeded`. I campi sono gli stessi
 * (`limitType`, `current`, `max`, `upgradeUrl`); nello stream c'è anche `resetsAt`, la fine della
 * finestra del contatore. Qui sta come si leggono e come si dicono in una frase; lo usano tutti i
 * punti del frontend che ricevono quello stream.
 */

import { assertSafeRelativeOrFallback } from '@/lib/url-safety';

/** Il codice dell'evento Error con cui il backend ferma una domanda oltre la quota del piano. */
export const TIER_LIMIT_EXCEEDED = 'TIER_LIMIT_EXCEEDED';

/** Il titolo dell'avviso, come nel mockup: la frase che segue dice quante e quando riparte. */
export const TIER_LIMIT_TITLE = 'Per oggi le domande sono finite';

/** Il valore di `upgradeUrl` se il backend non lo dice, o non dice un percorso del sito. */
const PLANS_PAGE = '/pricing';

export interface TierLimit {
  /** Le domande usate oggi. Assente se il backend non l'ha mandato insieme al massimo. */
  current?: number;
  /** Le domande al giorno del piano. */
  max?: number;
  /**
   * Un percorso di questo sito. Resta nel tipo perché lo manda il backend, ma nessun avviso lo
   * mostra: la quota esaurita non porta ai piani (#5286).
   */
  upgradeUrl: string;
  /**
   * Quando il contatore riparte, come lo scrive il backend (ISO 8601, con il fuso). C'è solo se è
   * una data valida: lo garantisce `readTierLimit`.
   */
  resetsAt?: string;
}

function isCount(value: unknown): value is number {
  return typeof value === 'number' && Number.isSafeInteger(value) && value >= 0;
}

/** Comincia come una data e un'ora scritte per esteso (`2026-12-15T00:00`), non come un numero. */
const STARTS_AS_DATE_TIME = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/;
/** Il fuso dichiarato in coda, `Z` o `±hh:mm`. */
const ENDS_WITH_ZONE = /(?:Z|[+-]\d{2}:\d{2})$/;

/**
 * Una data e un'ora col fuso dichiarato. Senza il fuso l'ora si leggerebbe in quello del browser,
 * e `Date.parse` accetta anche stringhe che non sono date (`'15'`): da sola non basta.
 */
function isMomentWithZone(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    STARTS_AS_DATE_TIME.test(value) &&
    ENDS_WITH_ZONE.test(value) &&
    !Number.isNaN(Date.parse(value))
  );
}

/**
 * Legge il limite dai dati dell'evento. I due numeri valgono solo insieme e solo se sono numeri
 * veri: un «0 su 0» costruito su un campo mancante sarebbe una bugia.
 */
export function readTierLimit(data: unknown): TierLimit {
  const fields = (typeof data === 'object' && data !== null ? data : {}) as {
    current?: unknown;
    max?: unknown;
    upgradeUrl?: unknown;
    resetsAt?: unknown;
  };
  const upgradeUrl = assertSafeRelativeOrFallback(
    typeof fields.upgradeUrl === 'string' ? fields.upgradeUrl : null,
    PLANS_PAGE
  );

  // Una data che non si legge non diventa un'ora sbagliata: senza, vale la mezzanotte UTC.
  const resetsAt = isMomentWithZone(fields.resetsAt) ? { resetsAt: fields.resetsAt } : {};

  if (isCount(fields.current) && isCount(fields.max) && fields.max > 0) {
    return { current: fields.current, max: fields.max, upgradeUrl, ...resetsAt };
  }

  return { upgradeUrl, ...resetsAt };
}

/**
 * Il momento in cui riparte il conteggio: quello che dice il backend, la fine della finestra del
 * contatore. Se non lo dice, la prossima mezzanotte UTC, perché la quota conta per giorno UTC.
 *
 * @param now Da quando contare la prossima mezzanotte, se il backend non ha detto il momento.
 */
export function quotaResetsAt(limit: TierLimit, now: Date = new Date()): Date {
  if (limit.resetsAt !== undefined) return new Date(limit.resetsAt);

  return new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate() + 1));
}

/**
 * L'ora di un momento nel fuso di chi legge, «01:00». Dire solo «mezzanotte UTC» lascia il conto a
 * chi legge, che in Italia la trova all'una o alle due di notte.
 *
 * @param timeZone Il fuso in cui dire l'ora. Per difetto quello del browser.
 */
export function localTimeOf(at: Date, timeZone?: string): string {
  return new Intl.DateTimeFormat('it-IT', {
    hour: '2-digit',
    minute: '2-digit',
    hourCycle: 'h23',
    timeZone,
  }).format(at);
}

/**
 * La spiegazione in una frase: quante domande, e a che ora riparte il conteggio. Non rimanda ai
 * piani (#5286).
 *
 * @param resetsAtLocal L'ora già detta, `01:00`. Per difetto quella di `quotaResetsAt(limit)`,
 *   nel fuso del browser.
 */
export function tierLimitMessage(
  limit: TierLimit,
  resetsAtLocal: string = localTimeOf(quotaResetsAt(limit))
): string {
  const used =
    limit.current !== undefined && limit.max !== undefined
      ? `${limit.current} domande su ${limit.max}`
      : 'tutte le domande di oggi';

  return `Hai usato ${used} del tuo piano. Il conteggio riparte alle ${resetsAtLocal}.`;
}
