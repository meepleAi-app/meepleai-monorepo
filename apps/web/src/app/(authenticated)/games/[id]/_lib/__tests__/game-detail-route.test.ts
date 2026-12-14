/**
 * `/games/[id]` — dove porta un indirizzo (#5315, tappa 2 di #5297, task C5 del piano, decisioni 11 e 12).
 *
 * La pagina del catalogo resta per chi non ha il gioco. Un gioco nella libreria (anche nella lista dei desideri) ha la
 * sua pagina, `/library/[gameId]`; un gioco privato dell'utente la sua, `/library/private/[id]`. `?vista=catalogo`, il
 * link «Vedi nel catalogo ›» della pagina del gioco, tiene la pagina del catalogo anche a chi ha il gioco.
 *
 * Mandare altrove si decide solo su una risposta letta con la pagina montata. `/library/[gameId]` rimanda qui i giochi
 * che non sono nella libreria: decidere su una risposta vecchia in cache farebbe rimbalzare le due pagine.
 */

import { describe, expect, it } from 'vitest';

import {
  libraryGameRoute,
  type LibraryGameRead,
} from '@/app/(authenticated)/library/[gameId]/_lib/library-game-route';
import type { LibraryGameDetail, LibraryGameDetailSource } from '@/hooks/queries/useLibrary';

import {
  CATALOG_VIEW,
  catalogViewHref,
  gameDetailRoute,
  type GameDetailRead,
} from '../game-detail-route';

const ID = '22222222-2222-4222-8222-222222222222';
const ENTRY_ID = '44444444-4444-4444-8444-444444444444';

function detail(
  source: LibraryGameDetailSource | undefined,
  overrides: Partial<LibraryGameDetail> = {}
): LibraryGameDetail {
  return {
    libraryEntryId: source === 'library' ? ENTRY_ID : '',
    userId: '',
    gameId: ID,
    addedAt: '',
    notes: null,
    isFavorite: false,
    currentState: 'Owned',
    stateChangedAt: null,
    stateNotes: null,
    isAvailableForPlay: true,
    hasCustomPdf: false,
    hasRagAccess: false,
    gameTitle: 'Wingspan',
    gamePublisher: null,
    gameYearPublished: null,
    gameIconUrl: null,
    gameImageUrl: null,
    description: null,
    minPlayers: 1,
    maxPlayers: 5,
    playingTimeMinutes: 70,
    complexityRating: null,
    averageRating: null,
    timesPlayed: 0,
    lastPlayed: null,
    winRate: null,
    avgDuration: null,
    ...(source ? { source } : {}),
    ...overrides,
  };
}

function fresh(data: LibraryGameDetail | null | undefined): GameDetailRead {
  return { data, isError: false, isFresh: true };
}

function cached(data: LibraryGameDetail | null | undefined): GameDetailRead {
  return { data, isError: false, isFresh: false };
}

const catalogView = { vista: CATALOG_VIEW };

describe('gameDetailRoute — un gioco nella libreria', () => {
  it('goes to the game page, on an answer read now', () => {
    expect(gameDetailRoute(ID, fresh(detail('library')))).toEqual({
      kind: 'redirect',
      href: `/library/${ID}`,
    });
  });

  it('a game in the wishlist has a library entry, and /library/[gameId] shows it: the game page', () => {
    expect(gameDetailRoute(ID, fresh(detail('library', { currentState: 'Wishlist' })))).toEqual({
      kind: 'redirect',
      href: `/library/${ID}`,
    });
  });

  it('the libro game in the library goes there too: /library/[gameId] keeps its own view', () => {
    expect(gameDetailRoute(ID, fresh(detail('library', { gameTitle: 'Nanolith' })))).toEqual({
      kind: 'redirect',
      href: `/library/${ID}`,
    });
  });

  it('from the cache of an earlier visit: read again before sending the user away', () => {
    expect(gameDetailRoute(ID, cached(detail('library')))).toEqual({ kind: 'verify' });
  });

  it('a read that failed verifies nothing: the page stays, whatever the cache says', () => {
    expect(gameDetailRoute(ID, { data: detail('library'), isError: true, isFresh: true })).toEqual({
      kind: 'show',
    });
  });

  it('?vista=catalogo, «Vedi nel catalogo ›» of the game page, keeps the catalog page', () => {
    expect(gameDetailRoute(ID, fresh(detail('library')), catalogView)).toEqual({ kind: 'show' });
    expect(gameDetailRoute(ID, cached(detail('library')), catalogView)).toEqual({ kind: 'show' });
  });

  it('the link «Vedi nel catalogo ›» builds (catalogViewHref) is the one this page reads', () => {
    const vista = new URL(catalogViewHref(ID), 'https://meepleai.test').searchParams.get('vista');
    expect(gameDetailRoute(ID, fresh(detail('library')), { vista })).toEqual({ kind: 'show' });
  });

  it('another vista is not the catalog view: the game page', () => {
    expect(gameDetailRoute(ID, fresh(detail('library')), { vista: 'altro' })).toEqual({
      kind: 'redirect',
      href: `/library/${ID}`,
    });
  });
});

describe('gameDetailRoute — un gioco privato dell’utente', () => {
  it('goes to the page of the private game: the catalog does not have it', () => {
    expect(gameDetailRoute(ID, fresh(detail('private')))).toEqual({
      kind: 'redirect',
      href: `/library/private/${ID}`,
    });
  });

  it('from the cache of an earlier visit: read again first', () => {
    expect(gameDetailRoute(ID, cached(detail('private')))).toEqual({ kind: 'verify' });
  });

  it('the private libro game goes to /library/[gameId], which keeps its own view', () => {
    expect(gameDetailRoute(ID, fresh(detail('private', { gameTitle: 'Nanolith' })))).toEqual({
      kind: 'redirect',
      href: `/library/${ID}`,
    });
  });
});

describe('gameDetailRoute — un gioco che non è nella libreria', () => {
  it('stays: the catalog page, with «Aggiungi alla libreria»', () => {
    expect(gameDetailRoute(ID, fresh(detail('catalog')))).toEqual({ kind: 'show' });
  });

  it('from the cache of an earlier visit: read again first, the game may have been added since', () => {
    // Some ways of adding a game (the add-game sheet, onboarding, the wizard) do not invalidate the detail, and the
    // app does not reread on mount: the cache can still say «not in the library» about a game that is.
    expect(gameDetailRoute(ID, cached(detail('catalog')))).toEqual({ kind: 'verify' });
    expect(gameDetailRoute(ID, cached(null))).toEqual({ kind: 'verify' });
  });

  it('a library read that failed (a fault, the network) does not say whether the game is in the library: an error', () => {
    // The catalog page would offer «Aggiungi alla libreria» to a user who may have the game. `/library/[gameId]`
    // answers the same detail with an error too.
    expect(gameDetailRoute(ID, fresh(detail('catalog-unverified')))).toEqual({ kind: 'error' });
    expect(gameDetailRoute(ID, fresh(detail('catalog-unverified')), catalogView)).toEqual({
      kind: 'error',
    });
  });

  it('a library read that failed, from the cache: read again first', () => {
    expect(gameDetailRoute(ID, cached(detail('catalog-unverified')))).toEqual({ kind: 'verify' });
  });

  it('a detail that does not say where it comes from, without a library entry, stays', () => {
    expect(gameDetailRoute(ID, fresh(detail(undefined)))).toEqual({ kind: 'show' });
  });
});

describe('gameDetailRoute — nessuna risposta', () => {
  it('the first read in progress, «not found», no id: the page says it, nobody is sent anywhere', () => {
    expect(gameDetailRoute(ID, fresh(undefined))).toEqual({ kind: 'show' });
    expect(gameDetailRoute(ID, fresh(null))).toEqual({ kind: 'show' });
    expect(gameDetailRoute(null, fresh(detail('library')))).toEqual({ kind: 'show' });
  });
});

/**
 * The two pages send each other games: `/library/[gameId]` sends the games that are not in the library here, this page
 * sends it the games that are. Whatever the answer, and whether each page read it now or found it in the cache, the
 * page that receives the user must not send them back.
 */
describe('gameDetailRoute con libraryGameRoute — nessun rimbalzo fra le due pagine', () => {
  const answers: ReadonlyArray<readonly [string, LibraryGameDetail | null]> = [
    ['in the library', detail('library')],
    ['in the wishlist', detail('library', { currentState: 'Wishlist' })],
    ['the libro game in the library', detail('library', { gameTitle: 'Nanolith' })],
    ['the libro game outside the library', detail('catalog', { gameTitle: 'Nanolith' })],
    ['the private libro game', detail('private', { gameTitle: 'Nanolith' })],
    ['outside the library', detail('catalog')],
    ['library read failed', detail('catalog-unverified')],
    ['private', detail('private')],
    ['without a source', detail(undefined)],
    ['nowhere', null],
  ];
  const freshness = [true, false];

  it.each(answers)('%s: never /games → /library → /games, nor the other way', (_name, data) => {
    for (const gamesFresh of freshness) {
      for (const libraryFresh of freshness) {
        const games = gameDetailRoute(ID, { data, isError: false, isFresh: gamesFresh });
        const library = libraryGameRoute(ID, {
          data,
          isError: false,
          isFresh: libraryFresh,
        } satisfies LibraryGameRead);
        const toLibrary = games.kind === 'redirect' && games.href === `/library/${ID}`;
        const toGames = library.kind === 'redirect' && library.href === `/games/${ID}`;
        expect(
          toLibrary && toGames,
          `games fresh=${gamesFresh}, library fresh=${libraryFresh}`
        ).toBe(false);
      }
    }
  });

  /** Where `/library/[gameId]` leaves the user, on an answer it read now: its own page, or the one it sends to. */
  function libraryDestination(data: LibraryGameDetail | null): string | null {
    const route = libraryGameRoute(ID, { data, isError: false, isFresh: true });
    if (route.kind === 'owned' || route.kind === 'libro') return `/library/${ID}`;
    return route.kind === 'redirect' ? route.href : null;
  }

  it.each(answers)(
    '%s: a game sent away from here lands where /library/[gameId] would leave it too',
    (_name, data) => {
      const games = gameDetailRoute(ID, fresh(data));
      if (games.kind !== 'redirect') return;
      expect(games.href).toBe(libraryDestination(data));
    }
  );

  it('a game sent from /library/[gameId] to the catalog is read again here, and stays on the catalog page', () => {
    const outside = detail('catalog');
    expect(libraryGameRoute(ID, fresh(outside))).toEqual({
      kind: 'redirect',
      href: `/games/${ID}`,
    });
    // This page finds the answer the library page just read in the cache: it reads it again, and the answer agrees.
    expect(gameDetailRoute(ID, cached(outside))).toEqual({ kind: 'verify' });
    expect(gameDetailRoute(ID, fresh(outside))).toEqual({ kind: 'show' });
  });

  it('a game sent from here to /library/[gameId] is shown there, from the same answer in the cache', () => {
    const owned = detail('library');
    expect(gameDetailRoute(ID, fresh(owned))).toEqual({
      kind: 'redirect',
      href: `/library/${ID}`,
    });
    expect(libraryGameRoute(ID, cached(owned))).toEqual({
      kind: 'owned',
      detail: owned,
    });
  });
});
