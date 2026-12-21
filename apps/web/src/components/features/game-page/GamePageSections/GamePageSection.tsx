/**
 * #5315 (tappa 2 di #5297): l'involucro comune delle sezioni della pagina del gioco, come nel mockup
 * (`page-game-and-who-plays.html`, `.sec`): un titolo di secondo livello, un'azione piccola a destra («Gestisci ›»,
 * «Aggiungi ›»), poi una o più schede. Una sezione con un titolo è una regione con quel nome.
 *
 * `SectionData` è lo stato di ciò che una sezione mostra: in lettura, fallita, o arrivata. Una sezione in lettura non
 * dice «vuota»: un elenco vuoto è una risposta, non l'assenza di una risposta.
 */

import { useId, type JSX, type ReactNode } from 'react';

import { Skeleton } from '@/components/ui/feedback/skeleton';
import { cn } from '@/lib/utils';

export type SectionData<T> =
  | { readonly status: 'loading' }
  | { readonly status: 'error' }
  | { readonly status: 'ready'; readonly data: T };

/**
 * Da una query di React Query allo stato di una sezione. Dati già arrivati restano mostrati anche se una rilettura
 * fallisce: la sezione dice un errore solo quando non ha niente da mostrare.
 */
export function sectionData<T>(query: {
  readonly data: T | undefined;
  readonly isError: boolean;
}): SectionData<T> {
  if (query.data !== undefined) return { status: 'ready', data: query.data };
  return query.isError ? { status: 'error' } : { status: 'loading' };
}

export interface GamePageSectionProps {
  readonly title: string;
  /** L'azione piccola accanto al titolo, per esempio un link «Gestisci ›». */
  readonly action?: ReactNode;
  /** La sezione sta leggendo ciò che mostra (`aria-busy`). */
  readonly busy?: boolean;
  readonly children: ReactNode;
  readonly className?: string;
}

export function GamePageSection({
  title,
  action,
  busy = false,
  children,
  className,
}: GamePageSectionProps): JSX.Element {
  const headingId = useId();
  return (
    <section
      aria-labelledby={headingId}
      aria-busy={busy || undefined}
      className={cn('flex flex-col gap-2', className)}
    >
      <div className="flex items-center gap-2">
        <h2 id={headingId} className="text-base font-extrabold text-foreground">
          {title}
        </h2>
        {action ? <div className="ml-auto flex">{action}</div> : null}
      </div>
      {children}
    </section>
  );
}

/** La scheda di una sezione (`.card` del mockup). */
export function SectionCard({
  children,
  className,
}: {
  readonly children: ReactNode;
  readonly className?: string;
}): JSX.Element {
  return (
    <div
      className={cn(
        'rounded-lg border border-border bg-card p-3 text-sm text-card-foreground',
        className
      )}
    >
      {children}
    </div>
  );
}

/** Il posto di una scheda mentre la sezione legge. */
export function SectionLoading(): JSX.Element {
  return (
    <SectionCard>
      <Skeleton className="h-4 w-2/3" />
      <Skeleton className="mt-2 h-3 w-1/2" />
    </SectionCard>
  );
}

/** La scheda di una lettura fallita, con la frase che dice cosa non si è potuto leggere. */
export function SectionError({ children }: { readonly children: ReactNode }): JSX.Element {
  return (
    <SectionCard>
      <p className="text-muted-foreground">{children}</p>
    </SectionCard>
  );
}

/**
 * Il link piccolo accanto al titolo di una sezione («Gestisci ›»). #5409: il testo resta piccolo, ma il bersaglio è
 * da 44 × 44 px (WCAG 2.5.5). I margini negativi riprendono i 20 px in più rispetto ai 24 della riga del titolo, così
 * la riga non cresce: 12 sopra e 8 sotto, perché sotto la riga c'è il `gap-2` della sezione e poi la prima scheda. Con
 * margini uguali (10 + 10) il bersaglio coprirebbe la scheda per 2 px. In un `inline-flex` lo spazio prima di «›»
 * cade, perché il testo diventa un elemento flex: lo rimette `gap-1`. I margini asimmetrici spostano il centro del
 * bersaglio 2 px sopra il centro della riga, e l'etichetta lo seguirebbe: `pt-1` la riporta al centro del titolo, come
 * nel mockup (`.sec h3`, `align-items: center`), e il bersaglio resta da 44 perché `min-h-11` conta il padding. Lo spec
 * `e2e/flows/game-page-section-actions.spec.ts` misura tutto questo nel browser.
 */
export const SECTION_ACTION_CLASS =
  '-mt-3 -mb-2 inline-flex min-h-11 min-w-11 items-center justify-end gap-1 rounded-sm pt-1 text-xs font-bold text-muted-foreground hover:text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring';
