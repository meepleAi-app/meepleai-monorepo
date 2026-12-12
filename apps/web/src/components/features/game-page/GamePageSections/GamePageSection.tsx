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
        {action ? <div className="ml-auto">{action}</div> : null}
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

/** Il link piccolo accanto al titolo di una sezione («Gestisci ›»). */
export const SECTION_ACTION_CLASS =
  'rounded-sm text-xs font-bold text-muted-foreground hover:text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring';
