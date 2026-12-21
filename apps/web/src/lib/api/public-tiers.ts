/**
 * I limiti pubblici dei piani — `GET /api/v1/tiers` (#4387).
 *
 * La rotta è anonima e restituisce solo free e premium (D1-a), con le domande al giorno, i giochi
 * in libreria e i giochi privati; un limite illimitato è `null`. La legge `/pricing`.
 *
 * Un fetch diretto, e non `httpClient`, per due ragioni:
 *  - lo chiama anche il server, che rende `/pricing` con i numeri già nell'HTML: sul server lo
 *    stato globale di `httpClient` (circuit breaker, deduplica delle GET) sarebbe condiviso fra le
 *    richieste di tutti;
 *  - `credentials: 'omit'`, imposto e non sovrascrivibile: la risposta non dipende dalla sessione,
 *    e il cookie di una sessione che il backend ferma o rifiuta (email non verificata a grazia
 *    scaduta → 403, impersonificazione scaduta → 401) faceva di una pagina pubblica un errore.
 */

import { getApiBase } from './core/httpClient';
import { PublicTierListResponseSchema, type PublicTierLimits } from './schemas/tier.schemas';

export const PUBLIC_TIERS_PATH = '/api/v1/tiers';

export async function getPublicTiers(init?: RequestInit): Promise<PublicTierLimits[]> {
  const response = await fetch(`${getApiBase()}${PUBLIC_TIERS_PATH}`, {
    method: 'GET',
    headers: { Accept: 'application/json' },
    ...init,
    credentials: 'omit',
  });

  if (!response.ok) {
    throw new Error(`GET ${PUBLIC_TIERS_PATH} failed with status ${response.status}`);
  }

  return PublicTierListResponseSchema.parse(await response.json());
}
