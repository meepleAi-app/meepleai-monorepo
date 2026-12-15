/**
 * `/library/[gameId]` — dove porta un indirizzo (#5315, tappa 2 di #5297, decisioni 10 e 11 del piano).
 *
 * La pagina mostra la pagina del gioco solo per un gioco del catalogo nella libreria. Un gioco del catalogo che non è
 * nella libreria va alla sua pagina del catalogo; un gioco privato alla sua; un id che non c'è dice «non trovato» (un
 * rimbalzo verso `/games/[id]` darebbe a sua volta un 404). Il vecchio `?tab=aiChat`, salvato nelle notifiche, porta
 * alla chat del gioco. Il librogame resta com'è.
 *
 * Mandare altrove, o dire «non trovato», si decide solo su una risposta letta con la pagina montata: una risposta presa
 * dalla cache di una visita di prima può essere vecchia (il gioco è stato aggiunto nel frattempo), e `/games/[id]`
 * rimanda qui i giochi posseduti: decidere sulla cache farebbe rimbalzare le due pagine.
 */

import { describe, expect, it } from 'vitest';

import type { LibraryGameDetail, LibraryGameDetailSource } from '@/hooks/queries/useLibrary';

import { libraryGameRoute, type LibraryGameRead } from '../library-game-route';

const ID = '22222222-2222-4222-8222-222222222222';

function detail(
  source: LibraryGameDetailSource | undefined,
  overrides: Partial<LibraryGameDetail> = {}
): LibraryGameDetail {
  return {
    libraryEntryId: source === 'library' ? '44444444-4444-4444-8444-444444444444' : '',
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

function fresh(data: LibraryGameDetail | null): LibraryGameRead {
  return { data, isError: false, isFresh: true };
}

function cached(data: LibraryGameDetail | null): LibraryGameRead {
  return { data, isError: false, isFresh: false };
}

describe('libraryGameRoute — un gioco del catalogo nella libreria', () => {
  it('shows the game page', () => {
    const owned = detail('library');
    expect(libraryGameRoute(ID, fresh(owned))).toEqual({ kind: 'owned', detail: owned });
  });

  it('shows it from the cache too: showing the game sends nobody anywhere', () => {
    const owned = detail('library');
    expect(libraryGameRoute(ID, cached(owned))).toEqual({ kind: 'owned', detail: owned });
  });

  it('a game in the wishlist has a library entry: the game page', () => {
    const wished = detail('library', { currentState: 'Wishlist' });
    expect(libraryGameRoute(ID, fresh(wished)).kind).toBe('owned');
  });

  it('?tab=aiChat, the link saved in the notifications, goes to the chat of the game', () => {
    expect(libraryGameRoute(ID, cached(detail('library')), { tab: 'aiChat' })).toEqual({
      kind: 'redirect',
      href: `/library/${ID}/agent`,
    });
  });

  it('the other tabs are gone: the page opens', () => {
    for (const tab of ['info', 'toolbox', 'houseRules', 'partite', 'nonsense']) {
      expect(libraryGameRoute(ID, fresh(detail('library')), { tab }).kind, tab).toBe('owned');
    }
  });
});

describe('libraryGameRoute — un gioco del catalogo che non è nella libreria', () => {
  it('goes to its catalog page', () => {
    expect(libraryGameRoute(ID, fresh(detail('catalog')))).toEqual({
      kind: 'redirect',
      href: `/games/${ID}`,
    });
  });

  it('?play=1 and ?tab=aiChat do not follow it there: the catalog page has neither', () => {
    expect(libraryGameRoute(ID, fresh(detail('catalog')), { play: true, tab: 'aiChat' })).toEqual({
      kind: 'redirect',
      href: `/games/${ID}`,
    });
  });

  it('from the cache of an earlier visit: read again before sending the user away', () => {
    expect(libraryGameRoute(ID, cached(detail('catalog')))).toEqual({ kind: 'verify' });
  });

  it('a library read that failed for a reason other than the 404 says nothing about the library: an error', () => {
    expect(libraryGameRoute(ID, fresh(detail('catalog-unverified')))).toEqual({ kind: 'error' });
  });

  it('a detail that does not say where it comes from sends nobody anywhere', () => {
    expect(libraryGameRoute(ID, fresh(detail(undefined)))).toEqual({ kind: 'error' });
  });
});

describe('libraryGameRoute — un gioco privato', () => {
  it('goes to the page of the private game', () => {
    expect(libraryGameRoute(ID, fresh(detail('private')))).toEqual({
      kind: 'redirect',
      href: `/library/private/${ID}`,
    });
  });

  it('hands ?play=1 on to the private page, which opens the sheet from C4', () => {
    expect(libraryGameRoute(ID, fresh(detail('private')), { play: true })).toEqual({
      kind: 'redirect',
      href: `/library/private/${ID}?play=1`,
    });
  });

  it('from the cache of an earlier visit: read again first', () => {
    expect(libraryGameRoute(ID, cached(detail('private')))).toEqual({ kind: 'verify' });
  });
});

describe('libraryGameRoute — un id che non c’è', () => {
  it('says «not found», and does not bounce to /games/[id], which would answer 404 too', () => {
    expect(libraryGameRoute(ID, fresh(null))).toEqual({ kind: 'not-found' });
  });

  it('from the cache of an earlier visit: read again first', () => {
    expect(libraryGameRoute(ID, cached(null))).toEqual({ kind: 'verify' });
  });
});

describe('libraryGameRoute — la chat del gioco (#5367, tappa 3 di #5297)', () => {
  // `/library/[gameId]/agent` passa `chat`: un id privato non va alla pagina del gioco ma alla sua chat, e porta con sé
  // la conversazione che chiedeva l'indirizzo (`?thread=`, `?new=1`).
  it('un id privato va alla sua chat, con il thread', () => {
    expect(
      libraryGameRoute(ID, fresh(detail('private')), { chat: { options: { thread: 't1' } } })
    ).toEqual({ kind: 'redirect', href: `/library/private/${ID}/agent?thread=t1` });
  });

  it('un id privato con una conversazione nuova va alla sua chat nuova', () => {
    expect(
      libraryGameRoute(ID, fresh(detail('private')), { chat: { options: { fresh: true } } })
    ).toEqual({ kind: 'redirect', href: `/library/private/${ID}/agent?new=1` });
  });

  it('senza una conversazione chiesta va alla sua chat, senza parametri', () => {
    expect(libraryGameRoute(ID, fresh(detail('private')), { chat: {} })).toEqual({
      kind: 'redirect',
      href: `/library/private/${ID}/agent`,
    });
  });

  it('?play=1 non segue la chat: la sua pagina non lo legge', () => {
    expect(libraryGameRoute(ID, fresh(detail('private')), { chat: {}, play: true })).toEqual({
      kind: 'redirect',
      href: `/library/private/${ID}/agent`,
    });
  });

  it('dalla cache di una visita di prima si rilegge prima, come per la pagina', () => {
    expect(libraryGameRoute(ID, cached(detail('private')), { chat: {} })).toEqual({
      kind: 'verify',
    });
  });

  it('non cambia dove vanno gli altri: il catalogo, il non trovato, il gioco della libreria', () => {
    const chat = { chat: { options: { thread: 't1' } } } as const;
    const owned = detail('library');
    expect(libraryGameRoute(ID, fresh(detail('catalog')), chat)).toEqual({
      kind: 'redirect',
      href: `/games/${ID}`,
    });
    expect(libraryGameRoute(ID, fresh(null), chat)).toEqual({ kind: 'not-found' });
    expect(libraryGameRoute(ID, fresh(owned), chat)).toEqual({ kind: 'owned', detail: owned });
  });

  it('il librogame resta un librogame: la sua chat la monta la pagina, la rotta non lo manda altrove', () => {
    const libro = detail('private', { gameTitle: 'Nanolith' });
    expect(libraryGameRoute(ID, fresh(libro), { chat: {} })).toEqual({
      kind: 'libro',
      detail: libro,
    });
  });

  it('l’id si codifica: non deve poter uscire dal suo segmento', () => {
    expect(libraryGameRoute('a/b', fresh(detail('private')), { chat: {} })).toEqual({
      kind: 'redirect',
      href: '/library/private/a%2Fb/agent',
    });
  });
});

describe('libraryGameRoute — il librogame', () => {
  it('stays on its own view, wherever the detail comes from', () => {
    for (const source of ['library', 'private', 'catalog'] as const) {
      const libro = detail(source, { gameTitle: 'Nanolith' });
      expect(libraryGameRoute(ID, fresh(libro)), source).toEqual({ kind: 'libro', detail: libro });
    }
  });

  it('?tab=aiChat does not take it away from its view, as before', () => {
    const libro = detail('library', { gameTitle: 'Nanolith' });
    expect(libraryGameRoute(ID, fresh(libro), { tab: 'aiChat' }).kind).toBe('libro');
  });
});

describe('libraryGameRoute — la lettura', () => {
  it('waits for the first answer', () => {
    expect(libraryGameRoute(ID, { data: undefined, isError: false, isFresh: false })).toEqual({
      kind: 'loading',
    });
  });

  it('a failed read is an error', () => {
    expect(libraryGameRoute(ID, { data: undefined, isError: true, isFresh: true })).toEqual({
      kind: 'error',
    });
  });

  // React Query keeps the last answer when a rereading fails (back on the tab, after an invalidation). Showing the
  // game sends nobody anywhere: a fault does not take away the game page, with the sheet that may be open on it.
  it('a failed rereading does not take away a game in the library', () => {
    const owned = detail('library');
    expect(libraryGameRoute(ID, { data: owned, isError: true, isFresh: true })).toEqual({
      kind: 'owned',
      detail: owned,
    });
  });

  it('nor the libro game', () => {
    const libro = detail('library', { gameTitle: 'Nanolith' });
    expect(libraryGameRoute(ID, { data: libro, isError: true, isFresh: true })).toEqual({
      kind: 'libro',
      detail: libro,
    });
  });

  it('a failed read with an answer that is not a game in the library is an error', () => {
    for (const data of [detail('catalog'), detail('private'), null]) {
      expect(
        libraryGameRoute(ID, { data, isError: true, isFresh: true }),
        String(data?.source)
      ).toEqual({
        kind: 'error',
      });
    }
  });
});
