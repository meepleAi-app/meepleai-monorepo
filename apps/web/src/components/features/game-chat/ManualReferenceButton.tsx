'use client';

/**
 * #5367 (tappa 3 di #5297, compito C16): un riferimento al manuale sotto una risposta, «Regolamento (IT) · p. 9». Un
 * tocco apre quella pagina. Mockup approvato: `admin-mockups/design_files/page-game-chat.html` (`.ref`; state-01,
 * state-05 il riferimento aperto e premuto, state-09 quello senza pagina).
 *
 * Il nome viene dai PDF del gioco (D7): l'id che non si risolve (PDF tolto, id dell'indice, scheda meccanica) dice
 * «Manuale». Senza pagina (#4819) il riferimento ha solo il nome, e il visore apre la prima.
 *
 * Il nome accessibile è il testo che si legge (K8, WCAG 2.5.3): nessun `aria-label`. Il nome si accorcia coi puntini
 * se è lungo, la pagina resta intera. Fra i due c'è uno spazio che non si disegna (i pezzi sono elementi flessibili, e
 * la distanza la fa `gap`) ma entra nel nome accessibile: così è quello di `manualReferenceLabel`.
 *
 * La pagina è attenuata (`text-muted-foreground`) a riposo e prende il colore del testo da premuto: il fondo premuto,
 * `bg-muted`, con la pagina attenuata nel tema scuro non arriva a 4,5:1 (`e2e/a11y/game-chat.spec.ts`).
 */

import type { JSX } from 'react';

import type { ManualReference } from '@/lib/api/schemas/chat.schemas';
import { cn } from '@/lib/utils';

import type { ManualPageTarget } from './ManualPageViewer';

/** Il nome di un riferimento il cui PDF non è fra quelli del gioco. */
const UNKNOWN_MANUAL = 'Manuale';

function shownName(name: string | null): string {
  return name ?? UNKNOWN_MANUAL;
}

function pageText(page: number): string {
  return `· p. ${page}`;
}

/** Il testo del riferimento, che ne è anche il nome accessibile (K8). */
export function manualReferenceLabel(name: string | null, page: number | null): string {
  return page === null ? shownName(name) : `${shownName(name)} ${pageText(page)}`;
}

export interface ManualReferenceButtonProps {
  readonly reference: ManualReference;
  /** Il `fileName` del PDF; `null` se l'id non si risolve fra i PDF del gioco. */
  readonly name: string | null;
  /** La sua pagina è aperta accanto alla risposta. */
  readonly pressed: boolean;
  /** Apre la pagina; `opener` è il pulsante, a cui torna il fuoco quando la pagina si chiude. */
  readonly onOpen: (target: ManualPageTarget, opener: HTMLButtonElement) => void;
}

export function ManualReferenceButton({
  reference,
  name,
  pressed,
  onOpen,
}: ManualReferenceButtonProps): JSX.Element {
  const label = shownName(name);
  return (
    <button
      type="button"
      aria-pressed={pressed}
      onClick={event =>
        onOpen({ pdfId: reference.pdfId, page: reference.page, name: label }, event.currentTarget)
      }
      className={cn(
        'inline-flex min-h-11 max-w-full items-center gap-1.5 rounded-md border px-3 text-left text-sm font-extrabold text-foreground',
        'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2',
        pressed ? 'border-foreground bg-muted' : 'border-border-strong bg-background'
      )}
    >
      <span aria-hidden="true" className="shrink-0">
        📄
      </span>
      <span className="min-w-0 truncate">{label}</span>
      {reference.page !== null ? (
        <>
          {' '}
          {/* Premuto il fondo è `bg-muted`, e `text-muted-foreground` lì, nel tema scuro, è 4,43:1 (axe, WCAG 1.4.3). */}
          <span
            className={cn(
              'shrink-0 whitespace-nowrap',
              pressed ? 'text-foreground' : 'text-muted-foreground'
            )}
          >
            {pageText(reference.page)}
          </span>
        </>
      ) : null}
    </button>
  );
}
