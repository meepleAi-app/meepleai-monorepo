/**
 * usePublicTiers — i limiti dei piani per `/pricing` (#4387).
 *
 * Backend: `GET /api/v1/tiers`, anonima. Restituisce solo free e premium (D1-a), con le domande
 * al giorno, i giochi in libreria e i giochi privati; un limite illimitato è `null`.
 *
 * `staleTime` di un minuto, quanto la cache del backend: una modifica dell'admin si vede al
 * massimo un minuto dopo anche navigando nel sito senza ricaricare la pagina.
 *
 * `initialData` è la lettura fatta dal server per la prima resa: così l'HTML di `/pricing` ha già
 * le card. `initialDataUpdatedAt` dice quando il server l'ha fatta: con l'ISR la pagina servita può
 * essere più vecchia di `staleTime`, e in quel caso la query la rilegge appena montata.
 *
 * `refetchOnMount: true` è necessario: il client dell'app (`lib/queryClient.ts`) lo ha a `false`, e
 * senza questa riga una lettura vecchia non si rilegge al montaggio, né dall'HTML ISR né da una
 * query già nella cache del browser (dove `initialData` non conta). `true` rilegge solo i dati
 * scaduti: una lettura del server fresca non parte di nuovo.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { getPublicTiers } from '@/lib/api/public-tiers';
import type { PublicTierLimits } from '@/lib/api/schemas/tier.schemas';

export const PUBLIC_TIERS_STALE_TIME_MS = 60_000;

export const publicTiersKeys = {
  all: ['tiers', 'public'] as const,
};

export interface UsePublicTiersArgs {
  /** I piani letti dal server; assenti se la lettura sul server non è riuscita. */
  readonly initialData?: PublicTierLimits[];
  /** Quando il server li ha letti, in millisecondi dall'epoca. */
  readonly initialDataUpdatedAt?: number;
}

export function usePublicTiers(
  args: UsePublicTiersArgs = {}
): UseQueryResult<PublicTierLimits[], Error> {
  return useQuery<PublicTierLimits[], Error>({
    queryKey: publicTiersKeys.all,
    queryFn: ({ signal }) => getPublicTiers({ signal }),
    staleTime: PUBLIC_TIERS_STALE_TIME_MS,
    refetchOnMount: true,
    initialData: args.initialData,
    initialDataUpdatedAt: args.initialDataUpdatedAt,
  });
}
