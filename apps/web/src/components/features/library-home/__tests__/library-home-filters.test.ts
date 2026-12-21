/**
 * filterLibraryHome — la ricerca e i tre filtri della libreria come home (#5464, tappa 4 di #5297).
 *
 * Le date in ora locale, a mezzogiorno: con una stringa senza fuso il giorno dipende dalla macchina.
 */

import { describe, expect, it } from 'vitest';

import type { LibraryHomeGame } from '@/lib/api/schemas/library-home.schemas';

import { filterLibraryHome } from '../library-home-filters';

function game(title: string, overrides: Partial<LibraryHomeGame> = {}): LibraryHomeGame {
  return {
    gameId: `id-${title}`,
    isPrivate: false,
    title,
    tint: 'Terracotta',
    coverUrl: null,
    minPlayers: 2,
    maxPlayers: 4,
    rulesReady: false,
    lastCompletedAt: null,
    inProgress: false,
    ...overrides,
  };
}

/** Un giorno di dicembre 2026 a mezzogiorno, in ora locale, nella forma che manda il server (un'ISO con la Z). */
function december(day: number): string {
  return new Date(2026, 11, day, 12).toISOString();
}

const titles = (games: readonly LibraryHomeGame[]) => games.map(g => g.title);

describe('filterLibraryHome · ricerca', () => {
  const games = [game('Catan'), game('Città'), game('Azul'), game('Wingspan')];

  it('trova senza badare alle maiuscole: «CATAN» trova «Catan»', () => {
    expect(titles(filterLibraryHome(games, 'all', 'CATAN'))).toEqual(['Catan']);
  });

  it('trova senza badare agli accenti: «citta» trova «Città»', () => {
    expect(titles(filterLibraryHome(games, 'all', 'citta'))).toEqual(['Città']);
  });

  it('e anche al contrario: «città» trova «Citta»', () => {
    expect(titles(filterLibraryHome([game('Citta')], 'all', 'città'))).toEqual(['Citta']);
  });

  it('toglie gli spazi agli estremi: « azul » trova «Azul»', () => {
    expect(titles(filterLibraryHome(games, 'all', ' azul '))).toEqual(['Azul']);
  });

  it('cerca dentro il titolo, non solo in testa', () => {
    expect(titles(filterLibraryHome(games, 'all', 'span'))).toEqual(['Wingspan']);
  });

  it('una ricerca vuota, o di soli spazi, non toglie nulla', () => {
    expect(filterLibraryHome(games, 'all', '')).toHaveLength(4);
    expect(filterLibraryHome(games, 'all', '   ')).toHaveLength(4);
  });

  it('una ricerca senza corrispondenze dà un elenco vuoto', () => {
    expect(filterLibraryHome(games, 'all', 'terraforming')).toEqual([]);
  });

  it('vale con qualunque filtro', () => {
    const library = [
      game('Catan', { rulesReady: true, inProgress: true }),
      game('Carcassonne', { rulesReady: true, inProgress: true }),
      game('Azul'),
    ];

    expect(titles(filterLibraryHome(library, 'rules-ready', 'cat'))).toEqual(['Catan']);
    expect(titles(filterLibraryHome(library, 'recent', 'car'))).toEqual(['Carcassonne']);
  });
});

describe('filterLibraryHome · «Tutti»', () => {
  it('ordina per titolo, senza badare alle maiuscole', () => {
    const games = [game('carcassonne'), game('Brass: Birmingham'), game('Azul')];

    expect(titles(filterLibraryHome(games, 'all', ''))).toEqual([
      'Azul',
      'Brass: Birmingham',
      'carcassonne',
    ]);
  });

  it('ordina senza badare agli accenti: «Èra» sta fra «Azul» e «Fiori»', () => {
    const games = [game('Fiori'), game('Èra'), game('Azul')];

    expect(titles(filterLibraryHome(games, 'all', ''))).toEqual(['Azul', 'Èra', 'Fiori']);
  });

  it("non cambia l'elenco che riceve", () => {
    const games = [game('Brass'), game('Azul')];

    filterLibraryHome(games, 'all', '');

    expect(titles(games)).toEqual(['Brass', 'Azul']);
  });
});

describe('filterLibraryHome · «Regole pronte»', () => {
  it('tiene solo i giochi con le regole pronte, in ordine di titolo', () => {
    const games = [
      game('Wingspan', { rulesReady: true }),
      game('Azul'),
      game('Brass: Birmingham', { rulesReady: true }),
    ];

    expect(titles(filterLibraryHome(games, 'rules-ready', ''))).toEqual([
      'Brass: Birmingham',
      'Wingspan',
    ]);
  });
});

describe('filterLibraryHome · «Giocati di recente»', () => {
  it('prima la partita in corso, poi il 3 dicembre, poi il 2 dicembre, poi a pari data per titolo', () => {
    const games = [
      game('Wingspan', { lastCompletedAt: december(2) }),
      game('Cascadia', { lastCompletedAt: december(3) }),
      game('Brass: Birmingham', { inProgress: true }),
      game('Azul', { lastCompletedAt: december(2) }),
    ];

    expect(titles(filterLibraryHome(games, 'recent', ''))).toEqual([
      'Brass: Birmingham',
      'Cascadia',
      'Azul',
      'Wingspan',
    ]);
  });

  it('esclude i giochi mai giocati e senza una partita in corso', () => {
    const games = [game('Azul'), game('Wingspan', { lastCompletedAt: december(2) })];

    expect(titles(filterLibraryHome(games, 'recent', ''))).toEqual(['Wingspan']);
  });

  it('più partite in corso: per titolo; e una in corso viene prima anche di una giocata ieri', () => {
    const games = [
      game('Wingspan', { inProgress: true }),
      game('Azul', { inProgress: true, lastCompletedAt: december(1) }),
      game('Cascadia', { lastCompletedAt: december(19) }),
    ];

    expect(titles(filterLibraryHome(games, 'recent', ''))).toEqual([
      'Azul',
      'Wingspan',
      'Cascadia',
    ]);
  });

  it('confronta gli istanti, non le stringhe: +01:00 e Z dello stesso giorno si ordinano giusti', () => {
    // 21:30 a Roma (+01:00) è le 20:30 UTC, prima delle 20:45 UTC, anche se la stringa «21:30» viene dopo «20:45».
    const games = [
      game('Azul', { lastCompletedAt: '2026-12-02T21:30:00+01:00' }),
      game('Brass', { lastCompletedAt: '2026-12-02T20:45:00Z' }),
    ];

    expect(titles(filterLibraryHome(games, 'recent', ''))).toEqual(['Brass', 'Azul']);
  });

  it('una data illeggibile non lancia: il gioco resta, in fondo', () => {
    const games = [
      game('Azul', { lastCompletedAt: 'ieri' }),
      game('Brass', { lastCompletedAt: december(2) }),
    ];

    expect(titles(filterLibraryHome(games, 'recent', ''))).toEqual(['Brass', 'Azul']);
  });
});
