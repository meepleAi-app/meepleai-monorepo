/**
 * usePublicTiers — i limiti dei piani per `/pricing` (#4387).
 *
 * Backend: `GET /api/v1/tiers`, anonima. Restituisce solo free e premium (D1-a), con le domande
 * al giorno, i giochi in libreria e i giochi privati; un limite illimitato è `null`.
 *
 * `staleTime` di un minuto, quanto la cache del backend: una modifica dell'admin si vede al
 * massimo un minuto dopo anche navigando nel sito senza ricaricare la pagina.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { PublicTierLimits } from '@/lib/api/schemas/tier.schemas';

export const PUBLIC_TIERS_STALE_TIME_MS = 60_000;

export const publicTiersKeys = {
  all: ['tiers', 'public'] as const,
};

export function usePublicTiers(): UseQueryResult<PublicTierLimits[], Error> {
  return useQuery<PublicTierLimits[], Error>({
    queryKey: publicTiersKeys.all,
    queryFn: () => api.tiers.getPublicTiers(),
    staleTime: PUBLIC_TIERS_STALE_TIME_MS,
  });
}
