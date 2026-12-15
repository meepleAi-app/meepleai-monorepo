/**
 * ThreadMenu — il menu «⋯» della testata della chat (#5367, tappa 3 di #5297).
 *
 * «Nuova conversazione», «Rinomina» e «Cancella» agiscono sulla conversazione; sotto una riga, «Tutte le conversazioni»
 * porta all'elenco (`/chat`). Il menu non apre finestre: chiama i gestori che gli si danno, e le finestre di rinomina e
 * di cancellazione (`features/conversations`) le monta la pagina. È il menu di Radix, quindi tasti freccia, Invio, Esc
 * e il fuoco di ritorno sono già suoi.
 *
 * - `canEditThread` falso (nessun thread salvato: la conversazione è nuova): «Rinomina» e «Cancella» sono spenti.
 * - `disabled` (una risposta in corso): spente anche «Nuova conversazione», o l'invio e la cancellazione si
 *   incrocerebbero con lo stream. «Tutte le conversazioni» resta, perché lascia la pagina e non tocca la conversazione.
 * - `actions` nullo (la chat non si apre, per esempio senza regole pronte): resta solo «Tutte le conversazioni».
 *
 * Il pulsante sta sulla tinta del gioco e prende il colore dalla testata che lo ospita; il menu aperto è fuori dalla
 * tinta, coi colori del tema.
 *
 * Mockup approvato: admin-mockups/design_files/page-game-chat.html (state-03-thread-controls).
 */
'use client';

import type { JSX, ReactNode } from 'react';

import Link from 'next/link';

import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/navigation/dropdown-menu';

export interface ThreadMenuActions {
  readonly onNew: () => void;
  readonly onRename: () => void;
  readonly onDelete: () => void;
  /** C'è un thread salvato su cui agire. */
  readonly canEditThread: boolean;
  /** Tutte le azioni sulla conversazione spente, per esempio mentre una risposta è in corso. */
  readonly disabled: boolean;
}

export interface ThreadMenuProps {
  /** `null`: solo «Tutte le conversazioni». */
  readonly actions: ThreadMenuActions | null;
}

const ITEM_CLASS = 'min-h-11 gap-3 rounded-md px-3 text-base font-bold';

function ItemLabel({ icon, children }: { icon: string; children: ReactNode }): JSX.Element {
  return (
    <>
      <span aria-hidden="true" className="w-5 shrink-0 text-center">
        {icon}
      </span>
      <span className="flex-1">{children}</span>
    </>
  );
}

export function ThreadMenu({ actions }: ThreadMenuProps): JSX.Element {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        aria-label="Menu della conversazione"
        className="inline-flex h-11 w-11 shrink-0 items-center justify-center rounded-full text-xl font-extrabold outline-none hover:bg-tint-chip focus-visible:ring-2 focus-visible:ring-tint-fg data-[state=open]:bg-tint-chip"
      >
        <span aria-hidden="true">⋯</span>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-60 max-w-[calc(100vw-1rem)]">
        {actions ? (
          <>
            <DropdownMenuItem
              className={ITEM_CLASS}
              disabled={actions.disabled}
              onSelect={actions.onNew}
            >
              <ItemLabel icon="＋">Nuova conversazione</ItemLabel>
            </DropdownMenuItem>
            <DropdownMenuItem
              className={ITEM_CLASS}
              disabled={actions.disabled || !actions.canEditThread}
              onSelect={actions.onRename}
            >
              <ItemLabel icon="✎">Rinomina</ItemLabel>
            </DropdownMenuItem>
            <DropdownMenuItem
              className={ITEM_CLASS}
              disabled={actions.disabled || !actions.canEditThread}
              onSelect={actions.onDelete}
            >
              <ItemLabel icon="🗑">Cancella</ItemLabel>
            </DropdownMenuItem>
            <DropdownMenuSeparator />
          </>
        ) : null}
        <DropdownMenuItem asChild className={ITEM_CLASS}>
          <Link href="/chat">
            <ItemLabel icon="☰">Tutte le conversazioni</ItemLabel>
          </Link>
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
