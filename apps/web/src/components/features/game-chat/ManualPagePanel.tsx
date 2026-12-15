'use client';

/**
 * #5367 (tappa 3 di #5297, compito C14): dove si apre la pagina del manuale. Mockup approvato:
 * `admin-mockups/design_files/page-game-chat.html`, state-05-manual-page.
 *
 * Un solo contenitore per larghezza, mai due montati e uno nascosto con il CSS:
 * - da 1024 px un `<aside>` accanto alla risposta, **non modale**: la conversazione resta raggiungibile mentre la
 *   pagina è aperta, e Esc la chiude. Riempie la cella che gli dà la pagina (nel mockup la colonna di destra,
 *   `.dmain.split`);
 * - sotto, una finestra a tutto schermo (Radix Dialog: tiene il fuoco dentro, chiude con Esc e lo restituisce a chi era
 *   prima).
 *
 * Il visore è lo stesso (`ManualPageViewer`); qui si sceglie il contenitore. Passando da una larghezza all'altra a
 * pagina aperta il visore si rimonta e rilegge il PDF: capita ruotando una tavoletta, ed è accettato.
 */

import { useEffect, useId, type JSX } from 'react';

import * as Dialog from '@radix-ui/react-dialog';

import { useMediaQuery } from '@/hooks/useMediaQuery';

import { ManualPageViewer, type ManualPageTarget } from './ManualPageViewer';

/** Da qui in su la pagina si apre accanto alla risposta; sotto, a tutto schermo. */
export const MANUAL_PANEL_DESKTOP_QUERY = '(min-width: 1024px)';

export interface ManualPagePanelProps {
  /** Il riferimento aperto; `null`: niente da mostrare. */
  readonly target: ManualPageTarget | null;
  /** Il titolo del gioco: su telefono la testata della pagina lo nomina. */
  readonly gameTitle: string;
  readonly onClose: () => void;
}

export function ManualPagePanel({
  target,
  gameTitle,
  onClose,
}: ManualPagePanelProps): JSX.Element | null {
  const headingId = useId();
  const desktop = useMediaQuery(MANUAL_PANEL_DESKTOP_QUERY);
  const asideOpen = desktop && target !== null;

  // Il riquadro non è modale e il fuoco può stare nel campo della domanda: Esc si ascolta sul documento. Un Esc che un
  // altro livello ha già preso (un menu aperto, una finestra) è suo, non del riquadro.
  useEffect(() => {
    if (!asideOpen) return;
    const closeOnEscape = (event: KeyboardEvent): void => {
      if (event.key === 'Escape' && !event.defaultPrevented) onClose();
    };
    document.addEventListener('keydown', closeOnEscape);
    return () => document.removeEventListener('keydown', closeOnEscape);
  }, [asideOpen, onClose]);

  if (target === null) return null;

  if (desktop) {
    return (
      <aside
        aria-labelledby={headingId}
        className="flex min-h-0 flex-col border-l border-border-strong bg-muted"
      >
        {/* Accanto alla risposta il gioco si legge già dalla testata della chat: qui non si ripete. */}
        <ManualPageViewer
          key={target.pdfId}
          target={target}
          gameTitle={null}
          headingId={headingId}
          onClose={onClose}
        />
      </aside>
    );
  }

  return (
    <Dialog.Root
      open
      onOpenChange={open => {
        if (!open) onClose();
      }}
    >
      <Dialog.Portal>
        {/* A tutto schermo: niente scrim, la pagina copre la chat. Il nome è quello del titolo del visore. */}
        <Dialog.Content
          aria-labelledby={headingId}
          aria-describedby={undefined}
          className="fixed inset-0 z-50 flex flex-col bg-muted text-foreground outline-none"
        >
          <ManualPageViewer
            key={target.pdfId}
            target={target}
            gameTitle={gameTitle}
            headingId={headingId}
            onClose={onClose}
          />
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
