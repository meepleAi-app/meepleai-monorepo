/**
 * #5315 (tappa 2 di #5297): «Strumenti» della pagina del gioco (mockup `page-game-and-who-plays.html`,
 * state-01-default e state-04-private).
 *
 * - Gioco del catalogo: la vista toolkit della partita in corso (`/library/[id]/toolkit/[sessionId]`, decisione 13 del
 *   piano), il segnapunti della partita. Senza una partita in corso non c'è niente da aprire: lo dice.
 * - Gioco privato: la configurazione del suo toolkit (`/library/private/[id]/toolkit/configure`), che c'è sempre.
 */

import type { JSX, ReactNode } from 'react';

import { Calculator, Wrench } from 'lucide-react';
import Link from 'next/link';

import type { GamePlayActiveSessionDto } from '@/lib/api/schemas/live-sessions.schemas';

import { toolkitSessionHref, type GamePageLinks, type GamePageModel } from '../game-page-model';
import {
  GamePageSection,
  SectionCard,
  SectionError,
  SectionLoading,
  type SectionData,
} from './GamePageSection';

export interface ToolsSectionProps {
  readonly game: Pick<GamePageModel, 'kind' | 'id'> & {
    readonly links: Pick<GamePageLinks, 'toolkitSetup'>;
  };
  /** La partita in corso del gioco; `data` null: nessuna. */
  readonly active: SectionData<GamePlayActiveSessionDto | null>;
}

function ToolLink({
  href,
  icon,
  title,
  subtitle,
}: {
  readonly href: string;
  readonly icon: ReactNode;
  readonly title: string;
  readonly subtitle: string;
}) {
  return (
    <SectionCard className="p-0">
      <Link
        href={href}
        // `hover:bg-background`, not `bg-muted`: the subtitle stays `muted-foreground`, 6.90:1 there in the dark theme
        // (on the dark muted 5.01:1 since #5396, 4.43:1 before).
        className="flex items-center gap-2 rounded-lg p-3 hover:bg-background focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring"
      >
        {icon}
        <span className="min-w-0 flex-1">
          <span className="block font-bold text-foreground">{title}</span>
          <span className="block text-muted-foreground">{subtitle}</span>
        </span>
        <span aria-hidden="true" className="text-muted-foreground">
          ›
        </span>
      </Link>
    </SectionCard>
  );
}

const ICON_CLASS = 'h-4 w-4 shrink-0 text-muted-foreground';

export function ToolsSection({ game, active }: ToolsSectionProps): JSX.Element {
  if (game.kind === 'private' && game.links.toolkitSetup) {
    return (
      <GamePageSection title="Strumenti">
        <ToolLink
          href={game.links.toolkitSetup}
          icon={<Wrench aria-hidden="true" className={ICON_CLASS} />}
          title="Configura il toolkit"
          subtitle="Segnapunti, dadi, carte"
        />
      </GamePageSection>
    );
  }

  const sessionHref =
    active.status === 'ready' && active.data ? toolkitSessionHref(game, active.data.id) : null;

  return (
    <GamePageSection title="Strumenti" busy={active.status === 'loading'}>
      {active.status === 'loading' ? (
        <SectionLoading />
      ) : active.status === 'error' ? (
        <SectionError>Non è stato possibile leggere la partita in corso.</SectionError>
      ) : sessionHref ? (
        <ToolLink
          href={sessionHref}
          icon={<Calculator aria-hidden="true" className={ICON_CLASS} />}
          title="Segnapunti della partita in corso"
          subtitle="Punteggi e giocatori della partita"
        />
      ) : (
        <SectionCard>
          <p className="text-muted-foreground">
            Gli strumenti si usano durante una partita: iniziala con «Gioca adesso».
          </p>
        </SectionCard>
      )}
    </GamePageSection>
  );
}
