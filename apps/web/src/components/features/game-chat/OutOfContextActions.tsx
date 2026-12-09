/**
 * OutOfContextActions — action pill verticali per stato "decline + propose switch".
 * Pure component. Renderizzato solo quando response.outOfContext === true.
 * Spec: §3.2
 *
 * #5300: un'azione che porta altrove è un link (`href`), una che agisce sulla chat un pulsante
 * (`onClick`). «Cerca un agente» non c'è più: l'agente è uno solo (ADR-094).
 */
import type { ReactElement } from 'react';

import clsx from 'clsx';
import Link from 'next/link';

export type OutOfContextActionKind = 'switch-game' | 'stay';

export type OutOfContextAction = {
  readonly kind: OutOfContextActionKind;
  readonly label: string;
} & ({ readonly href: string } | { readonly onClick: () => void });

export interface OutOfContextActionsProps {
  readonly actions: readonly OutOfContextAction[];
  readonly className?: string;
}

const KIND_ICON: Record<OutOfContextActionKind, string> = {
  'switch-game': '🎲',
  stay: '↩️',
};

const PILL_CLASS = clsx(
  'rounded-full border bg-card text-left',
  'border-border px-3 py-2 text-sm font-semibold',
  'flex items-center gap-2 transition-colors',
  'hover:bg-muted hover:border-[hsl(var(--c-chat)/0.4)]',
  'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-[hsl(var(--c-chat))]'
);

export function OutOfContextActions({
  actions,
  className,
}: OutOfContextActionsProps): ReactElement | null {
  if (actions.length === 0) return null;
  return (
    <div data-slot="out-of-context-actions" className={clsx('mt-3 flex flex-col gap-2', className)}>
      {actions.map((a, i) => {
        const content = (
          <>
            <span aria-hidden="true">{KIND_ICON[a.kind]}</span>
            <span>{a.label}</span>
          </>
        );
        return 'href' in a ? (
          <Link key={i} href={a.href} data-action-kind={a.kind} className={PILL_CLASS}>
            {content}
          </Link>
        ) : (
          <button
            key={i}
            type="button"
            onClick={a.onClick}
            data-action-kind={a.kind}
            className={PILL_CLASS}
          >
            {content}
          </button>
        );
      })}
    </div>
  );
}
