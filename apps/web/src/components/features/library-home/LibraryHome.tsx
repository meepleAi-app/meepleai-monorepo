'use client';

/**
 * #5464 (tappa 4 di #5297): la libreria come home, `/library`. «I miei giochi»: la ricerca, tre filtri e la griglia dei
 * giochi dell'utente, del catalogo e privati; ogni scheda porta alla pagina del gioco. Mockup approvato
 * `admin-mockups/design_files/page-library-home-and-nav.html`, stati 01 (default), 02 (filtri), 06 (vuota),
 * 07 (caricamento) e 08 (errore).
 *
 * Il server manda l'elenco intero (`useLibraryHome`) e il filtro è del client (`filterLibraryHome`). Ricerca e filtro
 * sono stato locale: non finiscono nell'indirizzo, e un ritorno alla pagina riparte da «Tutti».
 *
 * «+ Aggiungi un gioco» apre il drawer di aggiunta (`?action=add`, `AddGameDrawerController`, montato da `_content`).
 */

import { useState, type JSX } from 'react';

import { Search } from 'lucide-react';
import Link from 'next/link';

import { SHOWN_BY_MOBILE_TOP_BAR } from '@/components/layout/AppNav/MobileTopBar';
import { HubPageContainer } from '@/components/layout/PageContainer';
import { MeepleCardSkeleton } from '@/components/ui/data-display/meeple-card';
import { Button } from '@/components/ui/primitives/button';
import { Input } from '@/components/ui/primitives/input';
import { useLibraryHome } from '@/hooks/queries/useLibraryHome';
import { cn } from '@/lib/utils';

import { filterLibraryHome, type LibraryHomeFilter } from './library-home-filters';
import { LibraryHomeGrid } from './LibraryHomeGrid';

const ADD_GAME_HREF = '/library?action=add';
// Il catalogo non legge un parametro di ricerca: il link porta all'indice, non a una ricerca già fatta.
const CATALOG_HREF = '/games';
const SKELETON_COUNT = 6;

const FILTERS: readonly { readonly id: LibraryHomeFilter; readonly label: string }[] = [
  { id: 'all', label: 'Tutti' },
  { id: 'rules-ready', label: 'Regole pronte' },
  { id: 'recent', label: 'Giocati di recente' },
];

const GRID_CLASS =
  'grid grid-cols-2 gap-3 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-5 xl:grid-cols-6 xl:gap-5';

/** Il pallino delle regole pronte nel chip del filtro: lo stesso verde di quello sulle schede. */
function RulesReadyChipDot(): JSX.Element {
  return (
    <span
      aria-hidden="true"
      data-slot="rules-ready-chip-dot"
      className="mr-1.5 size-2.5 shrink-0 rounded-full border-[1.5px] border-white bg-[hsl(var(--c-success))]"
    />
  );
}

interface MessageProps {
  readonly icon: string;
  readonly title: string;
  readonly children: string;
}

/** «Vuoto» e «nessun risultato»: un cerchio con un'icona, un titolo e una riga. */
function Message({ icon, title, children }: MessageProps): JSX.Element {
  return (
    <div className="flex flex-col items-center px-4 pt-8 text-center sm:pt-12">
      <div
        aria-hidden="true"
        className="flex size-[88px] items-center justify-center rounded-full bg-muted text-4xl"
      >
        {icon}
      </div>
      <h2 className="mb-1 mt-4 font-heading text-lg font-extrabold text-foreground">{title}</h2>
      <p className="max-w-md text-sm text-muted-foreground">{children}</p>
    </div>
  );
}

/**
 * Cosa dice la regione di stato quando ricerca e filtro non lasciano nulla (#5487): non cita la ricerca, che cambia a
 * ogni tasto, e con lei il testo, e uno screen reader poteva annunciarlo ogni volta. La ricerca la cita il messaggio
 * visibile, fuori dalla regione.
 */
function noResultStatus(filter: LibraryHomeFilter, searching: boolean): string {
  if (!searching) return `Nessun gioco trovato. ${noResultMessage(filter, '')}`;
  return filter === 'all'
    ? "Nessun gioco trovato. Nella tua libreria non c'è un gioco con questo nome."
    : "Nessun gioco trovato. In questo elenco non c'è un gioco con questo nome.";
}

/** Cosa dire quando ricerca e filtro non lasciano nulla. Con una ricerca, il catalogo è la via d'uscita. */
function noResultMessage(filter: LibraryHomeFilter, query: string): string {
  if (query !== '') {
    return filter === 'all'
      ? `Nella tua libreria non c'è un gioco che si chiama «${query}».`
      : `In questo elenco non c'è un gioco che si chiama «${query}».`;
  }
  return filter === 'rules-ready'
    ? 'Nessuno dei tuoi giochi ha ancora le regole pronte.'
    : 'Non hai ancora giocato nessuno dei tuoi giochi.';
}

/** «I miei giochi», e «+ Aggiungi un gioco» quando la libreria ha già dei giochi. */
function LibraryHomeHeader({ canAdd }: { readonly canAdd: boolean }): JSX.Element {
  return (
    <header className="flex items-center gap-3">
      {/* #5487: on the phone the top bar already names the section; the h1 stays for screen readers. */}
      <h1
        className={cn(
          'font-heading text-2xl font-extrabold text-foreground sm:text-3xl',
          SHOWN_BY_MOBILE_TOP_BAR
        )}
      >
        I miei giochi
      </h1>
      <span className="flex-1" />
      {canAdd ? (
        <Button asChild variant="outline" size="sm" className="font-extrabold">
          <Link href={ADD_GAME_HREF}>+ Aggiungi un gioco</Link>
        </Button>
      ) : null}
    </header>
  );
}

const PAGE_CLASS = 'gap-4 pb-20 sm:pb-8';

interface LibraryHomeGridSkeletonProps {
  /** Cosa annuncia la regione. `library/loading.tsx` serve anche pagine che non sono la libreria, e dice «Caricamento». */
  readonly label?: string;
}

/** Le schede della libreria che si legge, al posto della griglia. Anche `library/loading.tsx` le usa (#5487). */
export function LibraryHomeGridSkeleton({
  label = 'Carico la tua libreria',
}: LibraryHomeGridSkeletonProps): JSX.Element {
  return (
    <div role="status" aria-busy="true" aria-label={label}>
      <div className={GRID_CLASS}>
        {Array.from({ length: SKELETON_COUNT }, (_, index) => (
          <MeepleCardSkeleton key={index} variant="grid" />
        ))}
      </div>
    </div>
  );
}

/**
 * La home della libreria mentre si legge: il fallback di `Suspense` della pagina `/library` (#5487), che prima aveva la
 * forma dell'hub tolto da #5464. È lo stesso markup dello stato di lettura di `LibraryHome`, quindi il passaggio
 * dall'uno all'altro non sposta niente.
 */
export function LibraryHomeSkeleton(): JSX.Element {
  return (
    <HubPageContainer data-slot="library-home" className={PAGE_CLASS}>
      <LibraryHomeHeader canAdd={false} />
      <LibraryHomeGridSkeleton />
    </HubPageContainer>
  );
}

export function LibraryHome(): JSX.Element {
  const { data, isPending, isError, refetch } = useLibraryHome();
  const [filter, setFilter] = useState<LibraryHomeFilter>('all');
  const [query, setQuery] = useState('');
  // «Adesso» una volta per montaggio: serve solo a decidere se l'anno di una data si scrive.
  const [now] = useState(() => new Date());

  const games = data?.games ?? [];
  // L'errore occupa la pagina solo se non c'è nulla da mostrare: una rilettura in secondo piano che fallisce
  // (finestra rimessa a fuoco, «Riprova» dopo un dato già arrivato) lascia la griglia che c'era.
  const failed = isError && data === undefined;
  const isEmpty = !isPending && !failed && data !== undefined && games.length === 0;
  const visible = filterLibraryHome(games, filter, query);
  const trimmedQuery = query.trim();

  return (
    <HubPageContainer data-slot="library-home" className={PAGE_CLASS}>
      <LibraryHomeHeader canAdd={games.length > 0} />

      {isPending ? (
        <LibraryHomeGridSkeleton />
      ) : failed ? (
        <div className="flex flex-col items-start gap-3">
          <div
            role="alert"
            className="flex w-full items-start gap-2 rounded-xl border border-[hsl(var(--c-warning)/0.5)] bg-[hsl(var(--c-warning)/0.12)] p-3 text-sm text-foreground"
          >
            <span aria-hidden="true">⚠️</span>
            <span>
              <strong className="block">Non riesco a caricare la tua libreria</strong>
              Controlla la connessione e riprova.
            </span>
          </div>
          <Button
            type="button"
            variant="outline"
            className="font-extrabold"
            onClick={() => void refetch()}
          >
            Riprova
          </Button>
        </div>
      ) : isEmpty ? (
        <div className="flex flex-col items-center gap-3">
          <Message icon="📚" title="La tua libreria è vuota">
            Aggiungi i giochi che hai: potrai fare domande sulle regole e avviare una partita con un
            tocco.
          </Message>
          <div className="mt-1 flex w-full max-w-sm flex-col gap-3 sm:max-w-none sm:flex-row sm:justify-center">
            <Button asChild size="lg" className="font-extrabold">
              <Link href={ADD_GAME_HREF}>+ Aggiungi un gioco</Link>
            </Button>
            <Button asChild variant="outline" size="lg" className="font-extrabold">
              <Link href={CATALOG_HREF}>Sfoglia il catalogo</Link>
            </Button>
          </div>
        </div>
      ) : (
        <>
          <div className="flex flex-col gap-2 sm:flex-row sm:items-center sm:gap-3">
            <div className="relative sm:w-[340px]">
              <Search
                aria-hidden="true"
                className="pointer-events-none absolute left-3 top-1/2 z-10 size-4 -translate-y-1/2 text-muted-foreground"
              />
              <Input
                type="search"
                aria-label="Cerca un gioco"
                placeholder="Cerca un gioco"
                value={query}
                onChange={event => setQuery(event.target.value)}
                className="pl-9"
              />
            </div>
            <div className="-mx-4 flex gap-1.5 overflow-x-auto px-4 sm:mx-0 sm:px-0">
              {FILTERS.map(({ id, label }) => (
                <button
                  key={id}
                  type="button"
                  aria-pressed={filter === id}
                  onClick={() => setFilter(id)}
                  className={cn(
                    'inline-flex min-h-9 shrink-0 items-center whitespace-nowrap rounded-full border px-2.5 text-xs font-extrabold transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2',
                    filter === id
                      ? 'border-foreground bg-foreground text-background'
                      : 'border-border-strong bg-card text-foreground hover:bg-muted'
                  )}
                >
                  {id === 'rules-ready' ? <RulesReadyChipDot /> : null}
                  {label}
                </button>
              ))}
            </div>
          </div>

          <div data-slot="library-home-results">
            {/* Un messaggio di stato si annuncia solo se la regione è già nel documento quando il testo compare
                (WCAG 4.1.3): chi scrive nella ricerca, o cambia filtro, non vede il cambio. Per questo è sempre
                montata, vuota finché c'è la griglia, e il box non ha altezza né spazio: la griglia sta come prima.
                #5487: il suo testo non cita la ricerca, che cambia a ogni tasto (`noResultStatus`); il messaggio
                visibile, che la cita, sta fuori dalla regione. */}
            <div role="status">
              {visible.length === 0 ? (
                <p className="sr-only">{noResultStatus(filter, trimmedQuery !== '')}</p>
              ) : null}
            </div>
            {visible.length === 0 ? (
              <div className="flex flex-col items-center gap-3">
                <Message icon="🔍" title="Nessun gioco trovato">
                  {noResultMessage(filter, trimmedQuery)}
                </Message>
                {trimmedQuery !== '' && filter === 'all' ? (
                  <Button asChild variant="outline" size="lg" className="mt-1 font-extrabold">
                    <Link href={CATALOG_HREF}>Cercalo nel catalogo</Link>
                  </Button>
                ) : null}
              </div>
            ) : null}
            {visible.length > 0 ? (
              <LibraryHomeGrid games={visible} filter={filter} now={now} />
            ) : null}
          </div>
        </>
      )}
    </HubPageContainer>
  );
}
