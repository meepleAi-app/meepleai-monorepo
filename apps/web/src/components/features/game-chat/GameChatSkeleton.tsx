/**
 * GameChatSkeleton — la cornice della chat del gioco e la sua forma mentre si carica (#5367, tappa 3 di #5297).
 *
 * La usano la pagina della chat, mentre legge lo stato delle regole, e i `loading.tsx` delle due rotte: chi arriva da
 * «Chiedi alle regole» vede una sola forma di attesa, non due.
 */

import type { JSX } from 'react';

import { Skeleton } from '@/components/ui/feedback/skeleton';

/**
 * La pagina occupa l'altezza che resta sotto le barre dell'app e i banner, così la conversazione scorre dentro e il
 * campo della domanda resta in vista. La geometria la dà la shell (#5406): sulle rotte della chat (`fillsViewport`)
 * `main` è una colonna flex alta quanto il resto della finestra, e la pagina ne prende il posto (`flex-1`, `min-h-0`
 * perché la conversazione possa scorrere dentro invece di allungarla). Prima la pagina sottraeva da sé le barre
 * (`calc(100dvh - 8rem)`), e ogni banner sopra `main` la spingeva fuori dalla finestra. È larga quanto la finestra: la
 * colonna della conversazione si stringe da sé, e accanto c'è posto per la pagina del manuale.
 */
export const GAME_CHAT_PAGE = 'flex min-h-0 w-full flex-1 flex-col';

export function GameChatSkeleton(): JSX.Element {
  return (
    <div aria-busy="true" className={GAME_CHAT_PAGE}>
      <p role="status" className="sr-only">
        Caricamento della chat…
      </p>
      <div className="flex flex-col gap-2 border-b border-border px-4 py-3">
        <Skeleton className="h-4 w-32" />
        <Skeleton className="h-6 w-64" />
      </div>
      <div className="flex flex-1 flex-col gap-3 p-4">
        <Skeleton className="h-12 w-2/3" />
        <Skeleton className="h-12 w-1/2 self-end" />
      </div>
    </div>
  );
}
