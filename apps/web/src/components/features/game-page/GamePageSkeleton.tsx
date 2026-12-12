/**
 * #5315 (tappa 2 di #5297): la pagina del gioco mentre il gioco si legge. Ha la forma della pagina (`GamePage`): la
 * fascia a tutta larghezza, poi le sezioni, in una colonna su telefono e in due da `lg`. La usano `/library/[gameId]`
 * (anche nel suo `loading.tsx`) mentre decide dove portare.
 */

import type { JSX } from 'react';

import { Skeleton } from '@/components/ui/feedback/skeleton';

const COLUMNS = [
  ['h-28', 'h-24', 'h-32'],
  ['h-32', 'h-24', 'h-28'],
] as const;

export function GamePageSkeleton(): JSX.Element {
  return (
    <div aria-busy="true" className="pb-10">
      <p role="status" className="sr-only">
        Caricamento del gioco…
      </p>
      <div
        aria-hidden="true"
        className="flex flex-col items-center gap-3 bg-muted px-4 pb-5 pt-4 lg:flex-row lg:gap-6 lg:px-8 lg:py-6"
      >
        <Skeleton className="h-28 w-28 shrink-0 rounded-[18px] lg:h-[168px] lg:w-[168px]" />
        <div className="flex w-full flex-col items-center gap-2 lg:items-start">
          <Skeleton className="h-7 w-48 lg:h-9 lg:w-72" />
          <Skeleton className="h-4 w-36" />
          <Skeleton className="h-5 w-28 rounded-full" />
        </div>
      </div>
      <div
        aria-hidden="true"
        className="mx-auto grid w-full max-w-6xl gap-4 px-4 pt-4 lg:grid-cols-2 lg:gap-6 lg:px-8 lg:pt-6"
      >
        {COLUMNS.map((heights, column) => (
          <div key={column} className="flex min-w-0 flex-col gap-4">
            {heights.map((height, row) => (
              <Skeleton key={row} className={`${height} w-full rounded-xl`} />
            ))}
          </div>
        ))}
      </div>
    </div>
  );
}
