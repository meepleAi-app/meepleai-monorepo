/**
 * game-page-model — i dati della pagina del gioco (#5315, tappa 2 di #5297), dal dettaglio di libreria di un gioco del
 * catalogo e dal gioco privato. La pagina è una sola: cambiano solo i link e le parti che un gioco privato non ha.
 */

import { describe, expect, it } from 'vitest';

import type { LibraryGameDetail } from '@/hooks/queries/useLibrary';
import type { PrivateGameDto } from '@/lib/api/schemas/private-games.schemas';
import { GAME_RULES_STATUSES, PAGE_RULES_STATUSES } from '@/lib/games/game-rules-status';

import {
  askRulesAction,
  gamePageModelFromLibrary,
  gamePageModelFromPrivate,
  pageRulesStatus,
  toolkitSessionHref,
} from '../game-page-model';

const GAME_ID = '22222222-2222-4222-8222-222222222222';
const PRIVATE_ID = '33333333-3333-4333-8333-333333333333';

function libraryDetail(overrides: Partial<LibraryGameDetail> = {}): LibraryGameDetail {
  return {
    libraryEntryId: '44444444-4444-4444-8444-444444444444',
    userId: '11111111-1111-4111-8111-111111111111',
    gameId: GAME_ID,
    addedAt: '2026-11-01T10:00:00Z',
    notes: null,
    isFavorite: false,
    currentState: 'Owned',
    stateChangedAt: null,
    stateNotes: null,
    isAvailableForPlay: true,
    hasCustomPdf: false,
    hasRagAccess: true,
    gameTitle: 'Wingspan',
    gamePublisher: 'Stonemaier Games',
    gameYearPublished: 2019,
    gameIconUrl: 'https://covers.meepleai.app/wingspan/thumb.webp',
    gameImageUrl: 'https://covers.meepleai.app/wingspan/card.webp',
    description: 'Gli uccelli arrivano nella tua riserva naturale.',
    minPlayers: 1,
    maxPlayers: 5,
    playingTimeMinutes: 70,
    minAge: 10,
    complexityRating: 2.4,
    averageRating: 8.1,
    timesPlayed: 0,
    lastPlayed: null,
    winRate: null,
    avgDuration: null,
    customCoverR2Key: null,
    tint: 'Bosco',
    ...overrides,
  };
}

function privateGame(overrides: Partial<PrivateGameDto> = {}): PrivateGameDto {
  return {
    id: PRIVATE_ID,
    ownerId: '11111111-1111-4111-8111-111111111111',
    source: 'Manual',
    title: 'Il gioco di Marco',
    minPlayers: 2,
    maxPlayers: 6,
    yearPublished: null,
    description: null,
    playingTimeMinutes: 45,
    minAge: null,
    complexityRating: null,
    imageUrl: null,
    thumbnailUrl: null,
    createdAt: '2026-11-01T10:00:00Z',
    tint: 'Terracotta',
    ...overrides,
  };
}

describe('gamePageModelFromLibrary — un gioco del catalogo nella libreria', () => {
  it('porta id, titolo, tinta e copertina del gioco', () => {
    const model = gamePageModelFromLibrary(libraryDetail());
    expect(model).toMatchObject({
      kind: 'catalog',
      id: GAME_ID,
      title: 'Wingspan',
      tint: 'Bosco',
      coverUrl: 'https://covers.meepleai.app/wingspan/card.webp',
      description: 'Gli uccelli arrivano nella tua riserva naturale.',
    });
  });

  it("l'id è quello del gioco, non della voce di libreria", () => {
    expect(gamePageModelFromLibrary(libraryDetail()).id).toBe(GAME_ID);
  });

  it('senza immagine grande usa la miniatura, senza nessuna delle due il segnaposto', () => {
    expect(gamePageModelFromLibrary(libraryDetail({ gameImageUrl: null })).coverUrl).toBe(
      'https://covers.meepleai.app/wingspan/thumb.webp'
    );
    expect(
      gamePageModelFromLibrary(libraryDetail({ gameImageUrl: '', gameIconUrl: null })).coverUrl
    ).toBeNull();
  });

  it('senza tinta (catalogo che non ha risposto) lascia la tinta della casa alla fascia', () => {
    expect(gamePageModelFromLibrary(libraryDetail({ tint: undefined })).tint).toBeNull();
  });

  it('la riga della fascia dice giocatori e durata', () => {
    expect(gamePageModelFromLibrary(libraryDetail()).meta).toBe('1–5 giocatori · 70 min');
  });

  it('i giocatori: uno solo, un numero fisso, solo il minimo o solo il massimo', () => {
    const meta = (minPlayers: number | null, maxPlayers: number | null) =>
      gamePageModelFromLibrary(libraryDetail({ minPlayers, maxPlayers, playingTimeMinutes: null }))
        .meta;
    expect(meta(1, 1)).toBe('1 giocatore');
    expect(meta(4, 4)).toBe('4 giocatori');
    expect(meta(2, null)).toBe('da 2 giocatori');
    expect(meta(null, 6)).toBe('fino a 6 giocatori');
    expect(meta(null, null)).toBe('');
  });

  it('le informazioni: giocatori, durata, età, anno, e solo quelle che ci sono', () => {
    expect(gamePageModelFromLibrary(libraryDetail()).specs).toEqual([
      { label: 'Giocatori', value: '1–5' },
      { label: 'Durata', value: '70 min' },
      { label: 'Età', value: '10+' },
      { label: 'Anno', value: '2019' },
    ]);
    expect(
      gamePageModelFromLibrary(
        libraryDetail({
          minPlayers: null,
          maxPlayers: null,
          playingTimeMinutes: null,
          minAge: undefined,
          gameYearPublished: null,
        })
      ).specs
    ).toEqual([]);
  });

  it('una descrizione vuota o di soli spazi non è una descrizione', () => {
    expect(gamePageModelFromLibrary(libraryDetail({ description: '   ' })).description).toBeNull();
  });

  it('la descrizione del catalogo arriva con le entità HTML dell’import: il modello dà il testo, decodificato una volta', () => {
    expect(
      gamePageModelFromLibrary(
        libraryDetail({
          description:
            'the Alliance&rsquo;s hopes &mdash; Tom &amp;amp; Jerry, &#8220;Root&#x201D;',
        })
      ).description
    ).toBe('the Alliance’s hopes — Tom &amp; Jerry, “Root”');
  });

  it('una descrizione di soli spazi indivisibili scritti come entità non è una descrizione', () => {
    expect(
      gamePageModelFromLibrary(libraryDetail({ description: ' &nbsp; ' })).description
    ).toBeNull();
  });

  it('i link della pagina portano alle rotte del gioco del catalogo', () => {
    expect(gamePageModelFromLibrary(libraryDetail()).links).toEqual({
      chat: `/library/${GAME_ID}/agent`,
      upload: `/library/${GAME_ID}/kb`,
      documents: `/library/${GAME_ID}/kb`,
      catalog: `/games/${GAME_ID}?vista=catalogo`,
      toolkitSetup: null,
    });
  });

  it('la copertina si cambia, e il modello sa se ce n’è già una personale', () => {
    expect(gamePageModelFromLibrary(libraryDetail()).cover).toEqual({ custom: false });
    expect(
      gamePageModelFromLibrary(libraryDetail({ customCoverR2Key: 'covers/user/1/2' })).cover
    ).toEqual({ custom: true });
  });

  it('il possesso si dichiara, ma non per un gioco nella lista dei desideri (il dominio lo rifiuta)', () => {
    expect(gamePageModelFromLibrary(libraryDetail()).ownership).toBe('declarable');
    expect(gamePageModelFromLibrary(libraryDetail({ currentState: 'Nuovo' })).ownership).toBe(
      'declarable'
    );
    expect(gamePageModelFromLibrary(libraryDetail({ currentState: 'Wishlist' })).ownership).toBe(
      'wishlist'
    );
  });
});

describe('gamePageModelFromPrivate — un gioco privato', () => {
  it('porta id, titolo e la tinta che il server dà (Terracotta, senza copertina)', () => {
    expect(gamePageModelFromPrivate(privateGame())).toMatchObject({
      kind: 'private',
      id: PRIVATE_ID,
      title: 'Il gioco di Marco',
      tint: 'Terracotta',
      coverUrl: null,
      description: null,
    });
  });

  it('la riga della fascia dice che è privato, poi giocatori e durata', () => {
    expect(gamePageModelFromPrivate(privateGame()).meta).toBe(
      'gioco privato · 2–6 giocatori · 45 min'
    );
    expect(gamePageModelFromPrivate(privateGame({ playingTimeMinutes: null })).meta).toBe(
      'gioco privato · 2–6 giocatori'
    );
  });

  it('le informazioni del gioco privato', () => {
    expect(
      gamePageModelFromPrivate(
        privateGame({ minAge: 8, yearPublished: 2024, description: 'Un gioco di carte.' })
      )
    ).toMatchObject({
      description: 'Un gioco di carte.',
      specs: [
        { label: 'Giocatori', value: '2–6' },
        { label: 'Durata', value: '45 min' },
        { label: 'Età', value: '8+' },
        { label: 'Anno', value: '2024' },
      ],
    });
  });

  it('anche la descrizione del gioco privato passa decodificata: il modello dà testo a ogni consumatore', () => {
    expect(
      gamePageModelFromPrivate(privateGame({ description: 'Carte &amp; dadi &ndash; 2&times;' }))
        .description
    ).toBe('Carte & dadi – 2×');
  });

  it('il gioco privato ha la sua chat', () => {
    expect(gamePageModelFromPrivate(privateGame()).links.chat).toBe(
      `/library/private/${PRIVATE_ID}/agent`
    );
  });

  it('niente caricamento né documenti su un’altra pagina: il caricamento è in linea, nella sua sezione', () => {
    expect(gamePageModelFromPrivate(privateGame()).links).toEqual({
      chat: `/library/private/${PRIVATE_ID}/agent`,
      upload: null,
      documents: null,
      catalog: null,
      toolkitSetup: `/library/private/${PRIVATE_ID}/toolkit/configure`,
    });
  });

  it('la copertina non si cambia (nessuna rotta la scrive per un gioco privato) e non c’è possesso da dichiarare', () => {
    const model = gamePageModelFromPrivate(privateGame());
    expect(model.cover).toBeNull();
    expect(model.ownership).toBe('none');
  });
});

describe('toolkitSessionHref — gli strumenti della partita in corso', () => {
  it('per un gioco del catalogo: la vista toolkit della partita', () => {
    expect(toolkitSessionHref({ kind: 'catalog', id: GAME_ID }, 'live-1')).toBe(
      `/library/${GAME_ID}/toolkit/live-1`
    );
  });

  it('per un gioco privato nessuna: «Strumenti» porta alla configurazione', () => {
    expect(toolkitSessionHref({ kind: 'private', id: PRIVATE_ID }, 'live-1')).toBeNull();
  });
});

describe('pageRulesStatus — ciò che la pagina dice delle regole', () => {
  it('gli stati che non sono il blocco passano come sono, qualunque sia il possesso', () => {
    for (const ownership of ['declarable', 'wishlist', 'none'] as const) {
      for (const status of GAME_RULES_STATUSES.filter(s => s !== 'locked')) {
        expect(pageRulesStatus(status, ownership)).toBe(status);
      }
      expect(pageRulesStatus(undefined, ownership)).toBeUndefined();
    }
  });

  it('bloccate: da dichiarare solo dove il possesso si dichiara', () => {
    expect(pageRulesStatus('locked', 'declarable')).toBe('locked');
  });

  it('bloccate per un gioco nella lista dei desideri: di chi ha il gioco, senza chiedere una dichiarazione che il dominio rifiuta', () => {
    expect(pageRulesStatus('locked', 'wishlist')).toBe('owners-only');
  });

  it('bloccate per un gioco privato: non è uno stato che la pagina sa spiegare (il proprietario legge le sue regole)', () => {
    expect(pageRulesStatus('locked', 'none')).toBeUndefined();
  });
});

describe('askRulesAction — cosa fa «Chiedi alle regole»', () => {
  it('per ognuno degli stati che la pagina dice', () => {
    expect(Object.fromEntries(PAGE_RULES_STATUSES.map(s => [s, askRulesAction(s)]))).toEqual({
      ready: 'chat',
      processing: 'wait',
      missing: 'upload',
      locked: 'declare',
      'owners-only': 'owners-only',
    });
  });

  it('a stato non noto (la lettura è fallita: la prima, la pagina la aspetta) apre la chat', () => {
    expect(askRulesAction(undefined)).toBe('chat');
  });
});
