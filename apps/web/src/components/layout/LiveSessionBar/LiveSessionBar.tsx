'use client';

/**
 * #5464 (tappa 4 di #5297): la barra della partita in corso. Sta in cima a ogni pagina della shell, nel flusso (non
 * sopra il contenuto), con il gioco, da quanto è in corso e «Riprendi»: «Wingspan · In corso da 45 min · 3 giocatori».
 * #5487: resta in vista mentre la pagina scorre, come la canzone su Spotify (decisione del 2026-12-25). È `sticky`
 * subito sotto le barre in alto, che sono alte 14 (`top-14`) e le stanno sopra (`z-40` contro `z-30`, così i loro menu
 * la coprono). Ha il fondo della pagina, pieno: senza, quello che scorre sotto si vedrebbe attraverso il suo margine e
 * la sua tinta, che è trasparente al 93%. A riposo la pagina è quella di prima: la barra occupa lo stesso spazio.
 * Sul telefono (sotto `sm`) la riga di stato è una sola e senza i giocatori in vista, come nel telaio del telefono del
 * mockup; restano per gli screen reader (`sr-only`), che sentono «… · 3 giocatori» anche lì.
 * Mockup approvato: `admin-mockups/design_files/page-library-home-and-nav.html`, state-03-live-bar.
 *
 * Legge il server (`GET /api/v1/live-sessions/in-progress`), non uno store del client: c'è anche dopo un ricaricamento
 * e su un altro dispositivo. Prende il posto della pillola della barra in alto, dello slot «Live» della barra in basso,
 * del bottone «Torna alla partita» e della mano della partita, la barra fissa in fondo al telefono.
 *
 * Non c'è:
 * - mentre carica, se la prima lettura fallisce, e quando non c'è una partita: una partita che non si sa se esista non
 *   si annuncia. Una rilettura che fallisce dopo una lettura riuscita non la spegne: resta l'ultimo dato buono, e la
 *   rilettura successiva lo corregge;
 * - sulle rotte immersive ({@link isImmersiveRoute}): la pagina live ha la sua barra, e le altre il loro fondo;
 * - sulla pagina del gioco di quella partita (`/library/{id}`, per un privato `/library/private/{id}`), che ha già la
 *   sua «Partita in corso». Le sottopagine (la chat del gioco, `/library/{id}/agent`) la mostrano.
 *
 * Il colore del gioco sta solo nella miniatura e in «Riprendi»; il resto della barra usa i token del tema. Il testo si
 * ridisegna ogni 30 secondi: «da 45 min» diventa «da 46 min» senza chiedere niente al server.
 *
 * «Riprendi» è un bersaglio da 44 px (WCAG 2.5.5) con la pillola da 36 del mockup: il link è alto 44 e largo almeno 44,
 * e i margini verticali negativi (4 + 4) gli fanno prendere il posto del padding della barra, che resta alta quanto
 * con la pillola sola. La pillola sta dentro, e l'anello del fuoco la segue.
 */

import { useEffect, useState, type JSX } from 'react';

import Link from 'next/link';
import { usePathname } from 'next/navigation';

import { isImmersiveRoute } from '@/components/layout/AppNav/immersive-routes';
import { SafeImg } from '@/components/ui/data-display/safe-img';
import { GameTintScope } from '@/components/ui/game-tint';
import { useInProgressLiveSession } from '@/hooks/queries/useInProgressLiveSession';
import type { InProgressGame } from '@/lib/api/schemas/in-progress-live-session.schemas';
import { liveSessionBarLabel, playersLabel } from '@/lib/live-sessions/live-session-bar-label';

const REDRAW_EVERY_MS = 30_000;

const CATALOG_GAME_PAGE = /^\/library\/([^/]+)\/?$/;
const PRIVATE_GAME_PAGE = /^\/library\/private\/([^/]+)\/?$/;

/** La pagina del gioco della partita: quella del catalogo o quella del gioco privato, secondo il gioco. */
function isGamePageOf(pathname: string, game: InProgressGame): boolean {
  if (game.id === null) return false;
  const match = (game.isPrivate ? PRIVATE_GAME_PAGE : CATALOG_GAME_PAGE).exec(pathname);
  return match?.[1]?.toLowerCase() === game.id.toLowerCase();
}

export function LiveSessionBar(): JSX.Element | null {
  const pathname = usePathname();
  const { data: session } = useInProgressLiveSession();
  const [nowMs, setNowMs] = useState<number>(() => Date.now());

  useEffect(() => {
    const id = setInterval(() => setNowMs(Date.now()), REDRAW_EVERY_MS);
    return () => clearInterval(id);
  }, []);

  if (!session || isImmersiveRoute(pathname) || isGamePageOf(pathname, session.game)) return null;

  const { game } = session;
  // The title is the server's, already the game's or the session's own name: this DTO carries no translations for
  // `useGameTitle` to choose from.
  const title = game.title;
  const paused = session.status === 'Paused';

  return (
    <GameTintScope
      tint={game.tint}
      className="sticky top-14 z-30 bg-[var(--bg)] px-4 pt-2 md:px-7 md:pt-3"
    >
      <aside
        aria-label="Partita in corso"
        data-slot="live-session-bar"
        className="flex min-h-11 items-center gap-2 rounded-lg border border-entity-session/45 bg-entity-session/7 py-2 pl-3 pr-2 text-sm text-card-foreground"
      >
        <span
          data-slot="live-session-bar-thumb"
          className="relative size-[30px] shrink-0 overflow-hidden rounded-md border-2 border-tint bg-tint"
        >
          <SafeImg src={game.coverUrl} alt="" className="size-full object-cover" />
        </span>
        <span className="min-w-0 flex-1 leading-tight">
          <span className="block truncate font-extrabold text-foreground">{title}</span>
          {/* Una riga sola: sul telefono (390 px) «In pausa da 1 h 10 min · 3 giocatori» andava a capo, e spezzava
              «3 / giocatori». Come nel telaio del telefono del mockup, i giocatori si vedono solo da `sm` in su (con il
              loro « · »), e la riga, se non ci sta, finisce con i puntini. Sotto `sm` il segmento è `sr-only`, non
              `hidden`: un `display: none` lo toglierebbe anche a chi usa uno screen reader. `max-sm:sr-only` e non
              `sr-only sm:not-sr-only`, perché `not-sr-only` rimette `white-space: normal` e la riga potrebbe andare a
              capo. */}
          <span className="block truncate text-xs font-bold text-muted-foreground">
            {paused ? (
              <span
                aria-hidden="true"
                className="mr-1 inline-block size-2 rounded-sm border-2 border-muted-foreground align-baseline"
              />
            ) : (
              <span
                aria-hidden="true"
                className="mr-1 inline-block size-2 rounded-full bg-destructive align-[1px] ring-[3px] ring-destructive/20"
              />
            )}
            {liveSessionBarLabel(session, new Date(nowMs))}
            <span data-slot="live-session-bar-players" className="max-sm:sr-only">
              {` · ${playersLabel(session.playerCount)}`}
            </span>
          </span>
        </span>
        <Link
          href={`/sessions/${session.id}/live`}
          data-slot="live-session-bar-resume"
          className="group -my-1 inline-flex min-h-11 min-w-11 shrink-0 items-center justify-center rounded-full focus-visible:outline-none"
        >
          <span
            data-slot="live-session-bar-resume-pill"
            className="inline-flex min-h-9 items-center gap-1 whitespace-nowrap rounded-full bg-tint-cta px-3 text-xs font-extrabold text-tint-cta-fg group-focus-visible:ring-2 group-focus-visible:ring-ring group-focus-visible:ring-offset-2"
          >
            <span aria-hidden="true">▶</span> Riprendi
          </span>
        </Link>
      </aside>
    </GameTintScope>
  );
}
