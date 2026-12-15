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

import type { JSX } from 'react';

import Link from 'next/link';

import {
  CONVERSATION_MENU_ITEM_CLASS,
  ConversationMenuItemLabel,
} from '@/components/features/conversations/ConversationMenuItem';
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
              className={CONVERSATION_MENU_ITEM_CLASS}
              disabled={actions.disabled}
              onSelect={actions.onNew}
            >
              <ConversationMenuItemLabel icon="＋">Nuova conversazione</ConversationMenuItemLabel>
            </DropdownMenuItem>
            <DropdownMenuItem
              className={CONVERSATION_MENU_ITEM_CLASS}
              disabled={actions.disabled || !actions.canEditThread}
              onSelect={actions.onRename}
            >
              <ConversationMenuItemLabel icon="✎">Rinomina</ConversationMenuItemLabel>
            </DropdownMenuItem>
            <DropdownMenuItem
              className={CONVERSATION_MENU_ITEM_CLASS}
              disabled={actions.disabled || !actions.canEditThread}
              onSelect={actions.onDelete}
            >
              <ConversationMenuItemLabel icon="🗑">Cancella</ConversationMenuItemLabel>
            </DropdownMenuItem>
            <DropdownMenuSeparator />
          </>
        ) : null}
        <DropdownMenuItem asChild className={CONVERSATION_MENU_ITEM_CLASS}>
          <Link href="/chat">
            <ConversationMenuItemLabel icon="☰">Tutte le conversazioni</ConversationMenuItemLabel>
          </Link>
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
