/**
 * #5315 (tappa 2 di #5297): la pagina del gioco mentre il gioco si legge. Ha la forma della pagina (`GamePage`): la
 * fascia a tutta larghezza, con la copertina, il titolo e i due pulsanti grandi, poi le sezioni, in una colonna su
 * telefono e in due da `lg`. La usano `/library/[gameId]` (anche nel suo `loading.tsx`) mentre decide dove portare.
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
      {/* The grid of `GameBand`: cover, title, and the two large buttons — under the title on a phone, in a third
          column from `lg` — so the sections do not jump down when the band arrives. */}
      <div
        aria-hidden="true"
        className="flex flex-col items-center gap-2 bg-muted px-4 pb-5 pt-4 lg:grid lg:grid-cols-[168px_1fr_300px] lg:items-center lg:gap-6 lg:px-8 lg:py-6"
      >
        <Skeleton className="h-28 w-28 shrink-0 rounded-[18px] lg:h-[168px] lg:w-[168px]" />
        <div className="flex w-full min-w-0 flex-col items-center gap-2 lg:items-start">
          <Skeleton className="h-7 w-48 lg:h-9 lg:w-72" />
          <Skeleton className="h-4 w-36" />
          <Skeleton className="h-5 w-28 rounded-full" />
        </div>
        <div className="mt-2 flex w-full flex-col gap-3 lg:mt-0">
          <Skeleton className="h-[52px] w-full rounded-2xl" />
          <Skeleton className="h-[52px] w-full rounded-2xl" />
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
