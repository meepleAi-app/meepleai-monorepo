/**
 * #5464 (tappa 4 di #5297): la griglia della libreria come home (mockup `page-library-home-and-nav.html`,
 * state-01-default e state-02-filters). Una scheda per gioco, del catalogo e privato, che porta alla pagina del gioco:
 * `/library/<id>` o, per un gioco privato, `/library/private/<id>`.
 *
 * La scheda è un `Link` che contiene una `MeepleCard` senza `href`: l'ancora è una sola, e porta il nome accessibile
 * («Wingspan, 1–5 giocatori, regole pronte, gioco privato») e il `data-slot` che gli e2e cercano. Un `aria-label` su un
 * link **sostituisce** il nome che verrebbe dal contenuto: per questo contiene anche il sottotitolo che la scheda
 * disegna («in corso», il giorno dell'ultima partita, i giocatori), o chi usa uno screen reader non lo sentirebbe mai.
 * Il pallino verde («regole pronte», lo stesso criterio della fascia della pagina del gioco) e il chip «privato» sono
 * sopra la copertina, fuori dalla `MeepleCard`: nessuna variante disegna `coverLabels`, e un chip passato lì non si
 * vedrebbe. Sono decorativi (`aria-hidden`): il nome accessibile della scheda dice già le due cose.
 *
 * Il titolo è quello che manda il server: un gioco della libreria non ha traduzioni da scegliere con `useGameTitle`
 * (quelle sono del `SharedGame`).
 *
 * Il sottotitolo è «2–4 giocatori»; con «Giocati di recente» dice invece «in corso» o il giorno dell'ultima partita,
 * lo stesso di «Ultima partita» della pagina del gioco.
 */

import type { JSX } from 'react';

import Link from 'next/link';

import { MeepleCard } from '@/components/ui/data-display/meeple-card';
import { parseLastCompleted, type LibraryHomeGame } from '@/lib/api/schemas/library-home.schemas';
import { formatPlayedOn } from '@/lib/games/played-on';
import { cn } from '@/lib/utils';

import type { LibraryHomeFilter } from './library-home-filters';

export interface LibraryHomeGridProps {
  readonly games: readonly LibraryHomeGame[];
  readonly filter: LibraryHomeFilter;
  /** «Adesso», per decidere se l'anno della data si scrive: lo passa la pagina, così un test lo ferma. */
  readonly now: Date;
}

function gameHref(game: LibraryHomeGame): string {
  return game.isPrivate ? `/library/private/${game.gameId}` : `/library/${game.gameId}`;
}

/**
 * Il titolo, il sottotitolo che la scheda disegna, e «, regole pronte» e «, gioco privato» quando valgono: il nome
 * accessibile dice tutto ciò che la scheda dice, e le due cose che dice solo a colori (il pallino, il chip).
 */
function cardLabel(game: LibraryHomeGame, sub: string | undefined): string {
  return `${game.title}${sub ? `, ${sub}` : ''}${game.rulesReady ? ', regole pronte' : ''}${game.isPrivate ? ', gioco privato' : ''}`;
}

/** «2–4 giocatori», «2 giocatori» se sono uguali, «1 giocatore»; niente se il gioco non li dice. */
function playersLabel(game: LibraryHomeGame): string | undefined {
  // Un estremo solo (il gioco dice «da 2» e non «a quanti»): vale per entrambi.
  const low = game.minPlayers ?? game.maxPlayers;
  const high = game.maxPlayers ?? game.minPlayers;
  if (low === null || high === null) return undefined;
  if (low !== high) return `${low}–${high} giocatori`;
  return `${low} ${low === 1 ? 'giocatore' : 'giocatori'}`;
}

function subtitle(game: LibraryHomeGame, filter: LibraryHomeFilter, now: Date): string | undefined {
  if (filter !== 'recent') return playersLabel(game);
  if (game.inProgress) return 'in corso';
  const playedOn = parseLastCompleted(game.lastCompletedAt);
  return playedOn ? formatPlayedOn(playedOn, now) : undefined;
}

export function LibraryHomeGrid({ games, filter, now }: LibraryHomeGridProps): JSX.Element {
  return (
    <ul
      data-slot="library-home-grid"
      className="grid list-none grid-cols-2 gap-3 p-0 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-5 xl:grid-cols-6 xl:gap-5"
    >
      {games.map(entry => {
        const sub = subtitle(entry, filter, now);
        return (
          <li
            key={`${entry.isPrivate ? 'private' : 'catalog'}-${entry.gameId}`}
            className="min-w-0"
          >
            <Link
              href={gameHref(entry)}
              aria-label={cardLabel(entry, sub)}
              data-slot="library-grid-card"
              // Lo scope della tinta: dentro la scheda, `bg-tint` è il colore di QUESTO gioco (vedi sotto).
              data-tint={entry.tint}
              // Due ritocchi alla `MeepleCard` per `data-slot`, senza toccarla:
              // - senza `href` disegna in alto a destra un «⋯» che compare al passaggio e non fa niente
              //   (`MenuPlaceholder`, decorativo e `aria-hidden`): qui lì sta il pallino «regole pronte», e il
              //   mockup non ha alcun menu sulla card. Si nasconde.
              // - senza copertina (o con una che non si carica, o di un host che non si disegna) la scheda mostra la
              //   fascia con l'emoji, e il mockup dice «un gioco senza copertina usa la sua tinta»: la fascia
              //   prende `bg-tint` dallo scope qui sopra e riempie l'area della copertina, invece di restare un
              //   nastro di 100px sul colore dell'entità. Con una copertina quella fascia non c'è e la regola non
              //   scatta. Si fa qui e non con un blocco sopra la scheda perché la scheda è un contesto di
              //   sovrapposizione suo: un blocco sopra coprirebbe anche il badge «Gioco».
              className={cn(
                'relative block rounded-2xl no-underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring',
                '[&_[data-slot=menu-placeholder]]:hidden',
                '[&_[data-slot=cover-emoji-band]]:h-full! [&_[data-slot=cover-emoji-band]]:bg-none! [&_[data-slot=cover-emoji-band]]:bg-tint!'
              )}
            >
              <MeepleCard
                entity="game"
                variant="grid"
                headingLevel={2}
                title={entry.title}
                subtitle={sub}
                imageUrl={entry.coverUrl ?? undefined}
              />
              {entry.isPrivate ? (
                // Sotto il badge «Gioco» della copertina, dove la `MeepleCard` mette le sue etichette.
                <span
                  aria-hidden="true"
                  className="absolute left-2.5 top-9 z-10 rounded-full border border-border bg-card/90 px-1.5 py-px text-[10px] font-extrabold leading-4 text-foreground"
                >
                  privato
                </span>
              ) : null}
              {entry.rulesReady ? (
                <span
                  aria-hidden="true"
                  data-slot="rules-ready-dot"
                  className="absolute right-2.5 top-2.5 z-20 size-[13px] rounded-full border-2 border-white bg-[hsl(var(--c-success))] shadow-sm"
                />
              ) : null}
            </Link>
          </li>
        );
      })}
    </ul>
  );
}
