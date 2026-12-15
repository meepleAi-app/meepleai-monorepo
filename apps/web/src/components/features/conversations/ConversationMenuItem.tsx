/**
 * Le voci dei menu di una conversazione (#5367, tappa 3 di #5297).
 *
 * Due menu hanno le stesse voci, «Rinomina» e «Cancella»: il «⋯» della testata della chat (`game-chat/ThreadMenu`) e
 * quello di una riga di «Le tue conversazioni» (`ConversationsPage`). La misura di una voce e la sua etichetta stanno
 * qui, in un posto solo (K15), così i due menu non divergono: si cambiano qui, e cambiano entrambi.
 */
import type { JSX, ReactNode } from 'react';

/** La classe di una voce del menu: alta almeno 44 px, l'icona e il testo in grassetto. */
export const CONVERSATION_MENU_ITEM_CLASS = 'min-h-11 gap-3 rounded-md px-3 text-base font-bold';

/** L'etichetta di una voce: l'icona, che lo screen reader salta, e il testo, che dà il nome alla voce. */
export function ConversationMenuItemLabel({
  icon,
  children,
}: {
  readonly icon: string;
  readonly children: ReactNode;
}): JSX.Element {
  return (
    <>
      <span aria-hidden="true" className="w-5 shrink-0 text-center">
        {icon}
      </span>
      <span className="flex-1">{children}</span>
    </>
  );
}
