'use client';

/**
 * #5367 (tappa 3 di #5297): la finestra che condividono «Rinomina la conversazione» e «Cancellare «…»?».
 *
 * Un solo Radix Dialog per finestra e un solo montaggio a ogni larghezza, come `WhoPlaysSheet`: lo stesso DOM è un
 * foglio dal basso su telefono e una finestra centrata da `lg`, cambiano solo le classi. Radix tiene il fuoco dentro e
 * chiude con Esc.
 *
 * Il fuoco, alla chiusura, Radix non lo riporta: la finestra si apre da una voce di un menu, che a finestra aperta non
 * c'è più, e non da un `Dialog.Trigger`, quindi resterebbe sul `body`. Lo porta la finestra dove dice chi la apre
 * (`returnFocus`), se quell'elemento c'è ancora: di solito il pulsante del menu.
 *
 * Il contenuto (`children`) si monta all'apertura e si smonta alla chiusura: ciò che vive nei figli, come il campo del
 * titolo o l'avviso di un errore, riparte da capo a ogni apertura. Mentre una richiesta è in volo (`locked`) la finestra
 * non si chiude: né Esc, né un tocco fuori, né i pulsanti, che spegne chi li disegna.
 */

import type { JSX, ReactNode } from 'react';

import * as Dialog from '@radix-ui/react-dialog';

import { GameTintScope, type GameTint } from '@/components/ui/game-tint';
import { cn } from '@/lib/utils';

export interface ConversationDialogShellProps {
  readonly open: boolean;
  readonly onOpenChange: (open: boolean) => void;
  /** Una richiesta è in volo: la finestra non si chiude. */
  readonly locked: boolean;
  readonly title: string;
  readonly description: string;
  /** La tinta del gioco, per i pulsanti che la prendono; assente: la tinta della casa. */
  readonly tint?: GameTint | null;
  /**
   * Dove torna il fuoco quando la finestra si chiude, chiesto alla chiusura: dopo una cancellazione può essere un altro
   * elemento. `null`, o un elemento che non è più nella pagina: il fuoco resta dov'è.
   */
  readonly returnFocus?: () => HTMLElement | null;
  readonly children: ReactNode;
}

export function ConversationDialogShell({
  open,
  onOpenChange,
  locked,
  title,
  description,
  tint,
  returnFocus,
  children,
}: ConversationDialogShellProps): JSX.Element {
  const handleOpenChange = (next: boolean): void => {
    if (!next && locked) return;
    onOpenChange(next);
  };

  // Radix calls this once the content is gone, also when the whole dialog unmounts with it.
  const handleCloseAutoFocus = (event: Event): void => {
    if (!returnFocus) return;
    event.preventDefault();
    const target = returnFocus();
    if (target?.isConnected) target.focus();
  };

  return (
    <Dialog.Root open={open} onOpenChange={handleOpenChange}>
      <Dialog.Portal>
        {/* The canonical scrim: dark in both themes, where `foreground` would turn light in the dark one. */}
        <Dialog.Overlay className="fixed inset-0 z-50 bg-[hsl(var(--c-overlay-scrim))]" />
        <Dialog.Content
          onCloseAutoFocus={handleCloseAutoFocus}
          className={cn(
            'fixed z-50 flex flex-col bg-card text-foreground shadow-lg outline-none',
            // Telefono: dal basso, a tutta larghezza.
            'inset-x-0 bottom-0 max-h-[92dvh] rounded-t-[22px]',
            // Da lg: una finestra al centro, lo stesso contenuto.
            'lg:inset-x-auto lg:bottom-auto lg:left-1/2 lg:top-1/2 lg:max-h-[calc(100dvh-4rem)] lg:w-[440px] lg:-translate-x-1/2 lg:-translate-y-1/2 lg:rounded-2xl lg:border lg:border-border-strong'
          )}
        >
          <GameTintScope
            tint={tint}
            className="overflow-y-auto px-4 pb-[calc(1.25rem+env(safe-area-inset-bottom))] pt-2 lg:p-6"
          >
            <div
              aria-hidden="true"
              className="mx-auto mb-3 h-[5px] w-[42px] rounded-full bg-border-strong lg:hidden"
            />
            <Dialog.Title className="text-lg font-extrabold leading-tight">{title}</Dialog.Title>
            <Dialog.Description className="mt-2 text-base text-muted-foreground">
              {description}
            </Dialog.Description>
            {children}
          </GameTintScope>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
