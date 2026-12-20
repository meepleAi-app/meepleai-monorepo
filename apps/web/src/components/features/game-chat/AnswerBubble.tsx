'use client';

/**
 * #5367 (tappa 3 di #5297, compito C16; D3, D14): la bolla di una risposta. Mockup approvato:
 * `admin-mockups/design_files/page-game-chat.html` (`.ai`; state-01, state-04, state-08).
 *
 * Dall'alto: il testo (o «Cerco nel manuale…» finché non arriva), «Continua la risposta» per una risposta tagliata,
 * «Nel manuale» coi riferimenti, la valutazione. Mentre scrive c'è solo il testo: riferimenti, valutazione e «Continua»
 * vengono a risposta finita (D3). Sotto la bolla, l'avviso che chi la monta le passa (interrotta, «Continua» rifiutato
 * o non partito).
 *
 * Una risposta finita senza riferimenti ha il bordo tratteggiato (C-7): `GroundingStatus` non si salva, e la mancanza
 * di riferimenti è l'unico segno che si legge uguale dal vivo e riaprendo il thread. Lo dice `data-grounded`, e il
 * bordo lo segue da lì. Mentre scrive o interrotta la risposta non è finita, e il bordo è pieno.
 *
 * Nessun testo del manuale: dei passaggi la bolla sa solo il PDF e la pagina. E nessun segno di pagina nel testo
 * (#5408): il prompt lo vieta, ma il modello ne scrive ancora, e la bolla li toglie (`withoutPageMarkers`).
 */

import type { JSX, ReactNode } from 'react';

import { AssistantMarkdown } from '@/components/chat/shared/AssistantMarkdown';
import { Button } from '@/components/ui/primitives/button';
import type { ManualReference } from '@/lib/api/schemas/chat.schemas';
import { withoutPageMarkers } from '@/lib/chat/page-markers';

import { AnswerRating, type AnswerRatingProps } from './AnswerRating';
import { ManualReferenceButton } from './ManualReferenceButton';

import type { ManualPageTarget } from './ManualPageViewer';

/**
 * Il riquadro della risposta. Dentro un `<article>` con `group` e `data-grounded`: il bordo è tratteggiato quando
 * l'attributo vale `false`. Lo usa anche la risposta che non c'è (NO_RESULTS, `ChatTranscript`).
 */
export const ANSWER_BOX =
  'rounded-[4px_16px_16px_16px] border border-border bg-card p-3 text-base leading-normal text-foreground group-data-[grounded=false]:border-dashed group-data-[grounded=false]:border-border-strong';

export interface AnswerBubbleProps {
  /** Il testo della risposta, in Markdown. */
  readonly content: string;
  readonly references: readonly ManualReference[];
  /**
   * La valutazione del messaggio salvato nel thread; `null`: niente valutazione. Lo stato lo tiene chi monta la bolla
   * (`useAnswerRatings`): la bolla si rimonta, la valutazione no.
   */
  readonly rating: AnswerRatingProps | null;
  /** Dall'id del PDF al suo nome (`referenceNames`, C11). */
  readonly referenceNames: ReadonlyMap<string, string>;
  /** Il riferimento la cui pagina è aperta: il suo pulsante è premuto. */
  readonly openReference: ManualReference | null;
  readonly onOpenReference: (target: ManualPageTarget, opener: HTMLButtonElement) => void;
  /** La risposta è in corso: si cerca nel manuale o arrivano i token. */
  readonly writing: boolean;
  /** Salvata, o turno chiuso: solo allora, senza riferimenti, è tratteggiata (C-7). */
  readonly finished: boolean;
  /** «Continua la risposta», per la risposta tagliata col gettone; `null`: non c'è. */
  readonly continuation: { readonly onContinue: () => void; readonly disabled: boolean } | null;
  /** L'avviso sotto la bolla. */
  readonly notice: ReactNode | null;
}

function sameReference(a: ManualReference, b: ManualReference | null): boolean {
  return b !== null && a.pdfId === b.pdfId && a.page === b.page;
}

/** Prima del primo token: la ricerca nel manuale (l'evento di stato del server) e la forma del testo che verrà. */
function Searching(): JSX.Element {
  return (
    <div>
      <p className="flex items-center gap-2 text-sm font-bold text-muted-foreground">
        <span aria-hidden="true" className="inline-flex gap-[3px] motion-safe:animate-pulse">
          <span className="block h-1.5 w-1.5 rounded-full bg-muted-foreground" />
          <span className="block h-1.5 w-1.5 rounded-full bg-muted-foreground" />
          <span className="block h-1.5 w-1.5 rounded-full bg-muted-foreground" />
        </span>
        Cerco nel manuale…
      </p>
      <div aria-hidden="true" className="mt-2 h-2.5 w-[92%] rounded-full bg-muted" />
      <div aria-hidden="true" className="mt-2 h-2.5 w-[70%] rounded-full bg-muted" />
    </div>
  );
}

export function AnswerBubble({
  content,
  references,
  rating,
  referenceNames,
  openReference,
  onOpenReference,
  writing,
  finished,
  continuation,
  notice,
}: AnswerBubbleProps): JSX.Element {
  const showReferences = !writing && references.length > 0;
  // #5408: i segni di pagina che il modello scrive ancora nel testo; i riferimenti sono sotto. Mentre scrive, anche un
  // segno ancora aperto in fondo, e la bolla aspetta il manuale finché resta solo quello.
  const shown = withoutPageMarkers(content, writing);
  return (
    <article
      aria-label="Risposta"
      data-role="agent"
      data-grounded={finished ? String(references.length > 0) : undefined}
      className="group flex flex-col gap-3"
    >
      <div className={ANSWER_BOX}>
        {writing && shown === '' ? (
          <Searching />
        ) : (
          <AssistantMarkdown content={shown} className="break-words" />
        )}

        {continuation !== null && !writing ? (
          <Button
            type="button"
            variant="outline"
            className="mt-2 border-border-strong font-extrabold"
            disabled={continuation.disabled}
            onClick={continuation.onContinue}
          >
            Continua la risposta <span aria-hidden="true">→</span>
          </Button>
        ) : null}

        {showReferences ? (
          <>
            <p className="mb-1 mt-3 text-sm font-extrabold text-muted-foreground">Nel manuale</p>
            <div className="flex flex-wrap gap-1.5">
              {references.map(reference => (
                <ManualReferenceButton
                  key={`${reference.pdfId}:${reference.page ?? ''}`}
                  reference={reference}
                  name={referenceNames.get(reference.pdfId) ?? null}
                  pressed={sameReference(reference, openReference)}
                  onOpen={onOpenReference}
                />
              ))}
            </div>
          </>
        ) : null}

        {rating !== null && !writing ? (
          <AnswerRating rated={rating.rated} onRate={rating.onRate} />
        ) : null}
      </div>
      {notice}
    </article>
  );
}
