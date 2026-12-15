/**
 * GameChatSkeleton — la cornice della chat del gioco e la sua forma mentre si carica (#5367, tappa 3 di #5297).
 *
 * La usano la pagina della chat, mentre legge lo stato delle regole, e i `loading.tsx` delle due rotte: chi arriva da
 * «Chiedi alle regole» vede una sola forma di attesa, non due.
 */

import type { JSX } from 'react';

import { Skeleton } from '@/components/ui/feedback/skeleton';

/**
 * La pagina occupa l'altezza della finestra sotto le barre dell'app, così la conversazione scorre dentro e il campo
 * della domanda resta in vista. Sotto `md` ci sono la barra in alto e quella in basso (`MobileTopBar`,
 * `MobileBottomBar`); da `md` solo quella in alto (`AppTopBar`, alta 3,5rem come quella del telefono). È larga quanto la
 * finestra: la colonna della conversazione si stringe da sé, e accanto c'è posto per la pagina del manuale.
 */
export const GAME_CHAT_PAGE = 'flex w-full flex-col h-[calc(100dvh-8rem)] md:h-[calc(100dvh-4rem)]';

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
