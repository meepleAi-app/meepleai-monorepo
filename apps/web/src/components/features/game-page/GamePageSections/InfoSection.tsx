'use client';

/**
 * #5315 (tappa 2 di #5297): «Informazioni» della pagina del gioco (mockup `page-game-and-who-plays.html`,
 * state-01-default). La descrizione e i dati del gioco (giocatori, durata, età, anno), «Vedi nel catalogo ›» per un gioco
 * del catalogo, e la modifica della copertina personale di oggi (`CustomCoverDialog`, che stava sull'eroe della pagina
 * vecchia). La copertina si cambia solo per un gioco del catalogo nella libreria: per un gioco privato la rotta risponde
 * 403, e la pagina non offre il pulsante.
 */

import { useState, type JSX } from 'react';

import Link from 'next/link';

import { CustomCoverDialog } from '@/components/features/library/custom-cover/CustomCoverDialog';
import { Button } from '@/components/ui/primitives/button';

import { GamePageSection, SectionCard } from './GamePageSection';

import type { GamePageModel } from '../game-page-model';

export interface InfoSectionProps {
  readonly game: Pick<GamePageModel, 'id' | 'description' | 'specs' | 'cover'> & {
    readonly links: Pick<GamePageModel['links'], 'catalog'>;
  };
}

export function InfoSection({ game }: InfoSectionProps): JSX.Element {
  const [coverDialogOpen, setCoverDialogOpen] = useState(false);
  const hasActions = !!game.links.catalog || !!game.cover;
  const isEmpty = !game.description && game.specs.length === 0;

  return (
    <GamePageSection title="Informazioni">
      <SectionCard>
        {isEmpty ? (
          <p className="text-muted-foreground">Nessuna informazione su questo gioco.</p>
        ) : null}
        {game.description ? (
          <p className="whitespace-pre-line text-muted-foreground">{game.description}</p>
        ) : null}
        {game.specs.length > 0 ? (
          <dl className="mt-2 grid grid-cols-2 gap-2">
            {game.specs.map(spec => (
              // `bg-background`, not `bg-muted`: the label is `muted-foreground`, 6.90:1 there in the dark theme. On
              // the dark muted it was 4.43:1 (under AA) until #5396, and it is 5.01:1 now: a thin margin.
              <div key={spec.label} className="rounded-md bg-background p-2">
                <dt className="text-xs font-bold text-muted-foreground">{spec.label}</dt>
                <dd className="font-bold text-foreground">{spec.value}</dd>
              </div>
            ))}
          </dl>
        ) : null}
        {hasActions ? (
          <div className="mt-3 flex items-center gap-2">
            {game.links.catalog ? (
              <Link
                href={game.links.catalog}
                className="flex-1 rounded-sm font-extrabold text-foreground underline-offset-4 hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
              >
                Vedi nel catalogo <span aria-hidden="true">›</span>
              </Link>
            ) : (
              <span className="flex-1" />
            )}
            {game.cover ? (
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={() => setCoverDialogOpen(true)}
              >
                Cambia copertina
              </Button>
            ) : null}
          </div>
        ) : null}
      </SectionCard>
      {game.cover ? (
        <CustomCoverDialog
          gameId={game.id}
          open={coverDialogOpen}
          onClose={() => setCoverDialogOpen(false)}
          hasCustomCover={game.cover.custom}
        />
      ) : null}
    </GamePageSection>
  );
}
