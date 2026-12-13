'use client';

/**
 * #5315 (tappa 2 di #5297): ciò che le pagine del gioco (`/library/[gameId]` e la sua chat, `/library/private/[id]`)
 * dicono quando non mostrano il gioco. Un id che non c'è (né nella libreria, né nel catalogo, né fra i giochi privati
 * dell'utente), una lettura che non è riuscita, e una pagina che si è rotta mentre si disegnava (l'error boundary della
 * rotta). Ognuno ha il suo titolo, in un `<h1>`: è il titolo della pagina.
 *
 * La strada per tornare indietro è la libreria; per un gioco privato è l'elenco dei giochi privati
 * (`PRIVATE_GAMES_BACK`), perché l'hub di `/library` non li elenca.
 */

import type { JSX, ReactNode } from 'react';

import { ArrowLeft, RefreshCcw } from 'lucide-react';
import Link from 'next/link';

import { Alert, AlertDescription } from '@/components/ui/feedback/alert';
import { Button } from '@/components/ui/primitives/button';

/** Dove porta il pulsante per tornare indietro, e cosa dice. */
export interface LibraryGameBack {
  readonly href: string;
  readonly label: string;
}

const LIBRARY_BACK: LibraryGameBack = { href: '/library', label: 'Torna alla libreria' };

/** Le pagine di un gioco privato: l'hub di `/library` non elenca i giochi privati, il loro elenco sì. */
export const PRIVATE_GAMES_BACK: LibraryGameBack = {
  href: '/library/private',
  label: 'Torna ai giochi privati',
};

function BackLink({ back }: { readonly back: LibraryGameBack }): JSX.Element {
  return (
    <Button asChild variant="outline">
      <Link href={back.href}>
        <ArrowLeft className="mr-2 h-4 w-4" aria-hidden="true" />
        {back.label}
      </Link>
    </Button>
  );
}

function StateTitle({ children }: { readonly children: ReactNode }): JSX.Element {
  return <h1 className="mb-1 text-base font-bold leading-tight">{children}</h1>;
}

export function LibraryGameNotFound({
  back = LIBRARY_BACK,
}: {
  readonly back?: LibraryGameBack;
} = {}): JSX.Element {
  return (
    <div className="mx-auto max-w-6xl px-4 py-8" data-testid="not-found-state">
      <Alert>
        <StateTitle>Gioco non trovato</StateTitle>
        <AlertDescription>Questo gioco non esiste, o non è nella tua libreria.</AlertDescription>
      </Alert>
      <div className="mt-4">
        <BackLink back={back} />
      </div>
    </div>
  );
}

function ErrorState({
  title,
  description,
  onRetry,
  back,
}: {
  readonly title: string;
  readonly description: string;
  readonly onRetry: () => void;
  readonly back: LibraryGameBack;
}): JSX.Element {
  return (
    <div className="mx-auto max-w-6xl px-4 py-8" data-testid="error-state">
      <Alert variant="destructive">
        <StateTitle>{title}</StateTitle>
        <AlertDescription>{description}</AlertDescription>
      </Alert>
      <div className="mt-4 flex flex-wrap gap-2">
        <Button variant="outline" onClick={onRetry}>
          <RefreshCcw className="mr-2 h-4 w-4" aria-hidden="true" />
          Riprova
        </Button>
        <BackLink back={back} />
      </div>
    </div>
  );
}

/** La lettura del gioco non è riuscita (un guasto, la rete): «Riprova» rilegge. */
export function LibraryGameError({
  onRetry,
  back = LIBRARY_BACK,
}: {
  readonly onRetry: () => void;
  readonly back?: LibraryGameBack;
}): JSX.Element {
  return (
    <ErrorState
      title="Il gioco non si è caricato"
      description="Non siamo riusciti a leggere il gioco. Riprova tra poco."
      onRetry={onRetry}
      back={back}
    />
  );
}

/**
 * Una pagina sotto `/library/[gameId]` si è rotta mentre si disegnava (`error.tsx`): il gioco può essersi letto bene,
 * quindi non si dice che non si è caricato. «Riprova» ridisegna la pagina.
 */
export function LibraryGamePageError({
  onRetry,
  back = LIBRARY_BACK,
}: {
  readonly onRetry: () => void;
  readonly back?: LibraryGameBack;
}): JSX.Element {
  return (
    <ErrorState
      title="Qualcosa non ha funzionato"
      description="La pagina si è interrotta. Riprova, o torna indietro."
      onRetry={onRetry}
      back={back}
    />
  );
}
