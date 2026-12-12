'use client';

/**
 * #5315 (tappa 2 di #5297): ciò che `/library/[gameId]` e la sua chat dicono quando non mostrano il gioco. Un id che non
 * c'è (né nella libreria, né nel catalogo, né fra i giochi privati dell'utente) e una lettura che non è riuscita.
 */

import type { JSX } from 'react';

import { ArrowLeft, RefreshCcw } from 'lucide-react';
import Link from 'next/link';

import { Alert, AlertDescription, AlertTitle } from '@/components/ui/feedback/alert';
import { Button } from '@/components/ui/primitives/button';

function BackToLibrary(): JSX.Element {
  return (
    <Button asChild variant="outline">
      <Link href="/library">
        <ArrowLeft className="mr-2 h-4 w-4" aria-hidden="true" />
        Torna alla libreria
      </Link>
    </Button>
  );
}

export function LibraryGameNotFound(): JSX.Element {
  return (
    <div className="mx-auto max-w-6xl px-4 py-8" data-testid="not-found-state">
      <Alert>
        <AlertTitle>Gioco non trovato</AlertTitle>
        <AlertDescription>Questo gioco non esiste, o non è nella tua libreria.</AlertDescription>
      </Alert>
      <div className="mt-4">
        <BackToLibrary />
      </div>
    </div>
  );
}

export function LibraryGameError({ onRetry }: { readonly onRetry: () => void }): JSX.Element {
  return (
    <div className="mx-auto max-w-6xl px-4 py-8" data-testid="error-state">
      <Alert variant="destructive">
        <AlertTitle>Il gioco non si è caricato</AlertTitle>
        <AlertDescription>
          Non siamo riusciti a leggere il gioco. Riprova tra poco.
        </AlertDescription>
      </Alert>
      <div className="mt-4 flex flex-wrap gap-2">
        <Button variant="outline" onClick={onRetry}>
          <RefreshCcw className="mr-2 h-4 w-4" aria-hidden="true" />
          Riprova
        </Button>
        <BackToLibrary />
      </div>
    </div>
  );
}
