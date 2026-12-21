/**
 * Cosa dice la creazione di una campagna quando il server la rifiuta (#5367).
 *
 * Una campagna crea una partita, quindi passa dalla quota delle partite in corso: oltre, il server risponde 400
 * `quota_exceeded`, lo stesso codice delle partite dal vivo (`isSessionQuotaError`). Il suo messaggio è in inglese e
 * scritto per un altro schermo, e la frase qui è quella che l'app dice già per quella quota (`WhoPlaysSheet`), senza
 * piani né offerte d'acquisto (#5286).
 */

import {
  CLOSE_ONE_TO_START_ANOTHER,
  isSessionQuotaError,
} from '@/components/features/play/who-plays';

export const CAMPAIGN_QUOTA_MESSAGE = `Hai raggiunto il limite di partite in corso. ${CLOSE_ONE_TO_START_ANOTHER}`;

const CAMPAIGN_CREATE_FAILED = 'Errore creazione campagna';

export function createCampaignErrorMessage(error: unknown): string {
  if (isSessionQuotaError(error)) return CAMPAIGN_QUOTA_MESSAGE;
  return error instanceof Error ? error.message : CAMPAIGN_CREATE_FAILED;
}
