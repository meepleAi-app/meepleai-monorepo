/**
 * who-plays — la logica pura del foglio «Chi gioca?» (#5315, tappa 2 di #5297): chi siede al tavolo, i nomi
 * rifiutati prima dell'invio, il punteggio di default dal toolkit del gioco e la richiesta di avvio.
 */

import { describe, expect, it } from 'vitest';

import { ApiError } from '@/lib/api/core/errors';

import {
  DEFAULT_SCORING,
  MAX_PLAYERS,
  addGuest,
  buildCreateSessionRequest,
  checkScoring,
  hostSeat,
  isSessionQuotaError,
  removeSeat,
  scoringFromToolkits,
  toggleCompanion,
  type SeatedPlayer,
} from '../who-plays';

const ME = { userId: '11111111-1111-4111-8111-111111111111', displayName: 'Aaron' };
const MARCO = { userId: '22222222-2222-4222-8222-222222222222', displayName: 'Marco' };
const GIULIA_GUEST = { userId: null, displayName: 'Giulia' };

function table(...others: SeatedPlayer[]): SeatedPlayer[] {
  return [hostSeat(ME), ...others];
}

function seatGuest(seats: readonly SeatedPlayer[], name: string): readonly SeatedPlayer[] {
  const result = addGuest(seats, name);
  if (result.error) throw new Error(`unexpected ${result.error}`);
  return result.players;
}

describe('hostSeat', () => {
  it('seats the user as the host, with the account', () => {
    expect(hostSeat(ME)).toEqual({
      key: `user:${ME.userId}`,
      displayName: 'Aaron',
      userId: ME.userId,
      role: 'host',
    });
  });
});

describe('toggleCompanion', () => {
  it('a first tap seats a companion with an account by userId, a second takes them away', () => {
    const once = toggleCompanion(table(), MARCO);
    expect(once.error).toBeNull();
    expect(once.players.map(p => [p.displayName, p.userId, p.role])).toEqual([
      ['Aaron', ME.userId, 'host'],
      ['Marco', MARCO.userId, 'companion'],
    ]);

    const twice = toggleCompanion(once.players, MARCO);
    expect(twice.error).toBeNull();
    expect(twice.players.map(p => p.displayName)).toEqual(['Aaron']);
  });

  it('a companion without an account sits as a guest, by name, and a second tap takes them away', () => {
    const once = toggleCompanion(table(), GIULIA_GUEST);
    expect(once.players[1]).toEqual({
      key: 'guest:giulia',
      displayName: 'Giulia',
      role: 'guest',
    });
    expect(once.players[1]).not.toHaveProperty('userId');

    expect(toggleCompanion(once.players, GIULIA_GUEST).players).toHaveLength(1);
  });

  it('never takes the host away, even when a companion carries the host account', () => {
    const result = toggleCompanion(table(), { userId: ME.userId, displayName: 'Aaron' });
    expect(result.players.map(p => p.role)).toEqual(['host']);
    expect(result.error).toBe('duplicate');
  });

  it('refuses a companion without an account whose name is already at the table, ignoring case', () => {
    const seats = toggleCompanion(table(), { ...MARCO, displayName: 'Giulia' }).players;
    const result = toggleCompanion(seats, { userId: null, displayName: 'GIULIA' });
    expect(result.error).toBe('duplicate');
    expect(result.players).toBe(seats);
  });

  it('seats two accounts with the same name: an account is not renamed, the server tells them apart', () => {
    const otherMarco = { userId: '55555555-5555-4555-8555-555555555555', displayName: 'marco' };
    const once = toggleCompanion(seatGuest(table(), 'Paolo'), MARCO);
    const twice = toggleCompanion(once.players, otherMarco);

    expect(twice.error).toBeNull();
    expect(twice.players.map(p => [p.displayName, p.userId])).toEqual([
      ['Aaron', ME.userId],
      ['Paolo', undefined],
      ['Marco', MARCO.userId],
      ['marco', otherMarco.userId],
    ]);
  });

  it('seats an account with the host’s name, the host being an account too', () => {
    const namesake = { userId: '55555555-5555-4555-8555-555555555555', displayName: 'Aaron' };
    const result = toggleCompanion(table(), namesake);
    expect(result.error).toBeNull();
    expect(result.players.map(p => p.userId)).toEqual([ME.userId, namesake.userId]);
  });

  it('refuses an account named as a guest typed by hand: likely the same person, and the guest can go', () => {
    const seats = seatGuest(table(), 'marco');
    const result = toggleCompanion(seats, MARCO);
    expect(result.error).toBe('duplicate');
    expect(result.players).toBe(seats);
  });

  it('refuses a companion without an account named as the host, and says it is the host’s name', () => {
    const seats = table();
    const result = toggleCompanion(seats, { userId: null, displayName: ' aaron ' });
    expect(result.error).toBe('host-name');
    expect(result.players).toBe(seats);
  });
});

describe('addGuest', () => {
  it('seats a guest by name, trimmed, without an account', () => {
    const result = addGuest(table(), '  Paolo   Rossi ');
    expect(result.error).toBeNull();
    expect(result.players[1]).toEqual({
      key: 'guest:paolo rossi',
      displayName: 'Paolo Rossi',
      role: 'guest',
    });
  });

  it.each([
    ['empty', ''],
    ['only spaces', '   '],
  ])('refuses a %s name', (_label, name) => {
    const seats = table();
    const result = addGuest(seats, name);
    expect(result.error).toBe('empty');
    expect(result.players).toBe(seats);
  });

  it('refuses a name over 50 characters, and takes one of exactly 50', () => {
    expect(addGuest(table(), 'x'.repeat(51)).error).toBe('too-long');
    expect(addGuest(table(), `  ${'x'.repeat(50)}  `).error).toBeNull();
  });

  it('refuses a name already at the table, ignoring case and spaces: a companion, a guest', () => {
    const seats = toggleCompanion(seatGuest(table(), 'Paolo'), MARCO).players;
    expect(addGuest(seats, ' marco ').error).toBe('duplicate');
    expect(addGuest(seats, 'PAOLO').error).toBe('duplicate');
  });

  it('refuses the host’s name with its own reason: the table shows the host as «Tu»', () => {
    const seats = toggleCompanion(table(), MARCO).players;
    const result = addGuest(seats, 'AARON');
    expect(result.error).toBe('host-name');
    expect(result.players).toBe(seats);
  });

  it(`seats ${MAX_PLAYERS} players, host included, and refuses one more`, () => {
    let seats: readonly SeatedPlayer[] = table();
    for (let i = 2; i <= MAX_PLAYERS; i++) seats = seatGuest(seats, `Ospite ${i}`);
    expect(seats).toHaveLength(MAX_PLAYERS);

    const eleventh = addGuest(seats, 'Ospite 11');
    expect(eleventh.error).toBe('full');
    expect(eleventh.players).toBe(seats);
    expect(toggleCompanion(seats, MARCO).error).toBe('full');
  });
});

describe('removeSeat', () => {
  it('takes away a guest by key and never the host', () => {
    const seats = seatGuest(table(), 'Paolo');
    expect(removeSeat(seats, 'guest:paolo').map(p => p.displayName)).toEqual(['Aaron']);
    expect(removeSeat(seats, `user:${ME.userId}`)).toEqual(seats);
  });
});

describe('scoringFromToolkits', () => {
  const template = (dimensions: string[], defaultUnit = 'pt') => ({ dimensions, defaultUnit });

  it('a catalog game takes the first published toolkit, the one the live page applies', () => {
    const dims = scoringFromToolkits('catalog', [
      { isPublished: false, scoringTemplate: template(['Bozza']) },
      { isPublished: true, scoringTemplate: template(['Uccelli', 'Uova']) },
      { isPublished: true, scoringTemplate: template(['Altro']) },
    ]);
    expect(dims).toEqual([
      { name: 'Uccelli', unit: 'pt' },
      { name: 'Uova', unit: 'pt' },
    ]);
  });

  it('a catalog game whose first published toolkit has no scoring template gets no default from a later one', () => {
    expect(
      scoringFromToolkits('catalog', [
        { isPublished: true, scoringTemplate: null },
        { isPublished: true, scoringTemplate: template(['Altro']) },
      ])
    ).toBeNull();
  });

  it('a private game takes its first toolkit, published or not: it is the owner’s own', () => {
    expect(
      scoringFromToolkits('private', [
        { isPublished: false, scoringTemplate: template(['Monete'], 'oro') },
        { isPublished: true, scoringTemplate: template(['Altro']) },
      ])
    ).toEqual([{ name: 'Monete', unit: 'oro' }]);
  });

  it('gives null without a toolkit, with only drafts for a catalog game, or without a template', () => {
    expect(scoringFromToolkits('catalog', [])).toBeNull();
    expect(scoringFromToolkits('private', [])).toBeNull();
    expect(
      scoringFromToolkits('catalog', [{ isPublished: false, scoringTemplate: template(['X']) }])
    ).toBeNull();
    expect(
      scoringFromToolkits('private', [{ isPublished: true, scoringTemplate: null }])
    ).toBeNull();
  });

  it('the default without a toolkit is «Punti» in pts', () => {
    expect(DEFAULT_SCORING).toEqual([{ name: 'Punti', unit: 'pts' }]);
  });
});

describe('checkScoring', () => {
  it('accepts the default and ten entries', () => {
    expect(checkScoring(DEFAULT_SCORING)).toBeNull();
    expect(
      checkScoring(Array.from({ length: 10 }, (_, i) => ({ name: `Voce ${i}`, unit: 'pt' })))
    ).toBeNull();
  });

  it('refuses no entries, eleven entries, an empty name, a name over 50, two equal names', () => {
    expect(checkScoring([])).toBe('none');
    expect(
      checkScoring(Array.from({ length: 11 }, (_, i) => ({ name: `Voce ${i}`, unit: 'pt' })))
    ).toBe('too-many');
    expect(checkScoring([{ name: '  ', unit: 'pt' }])).toBe('empty-name');
    expect(checkScoring([{ name: 'x'.repeat(51), unit: 'pt' }])).toBe('too-long');
    expect(
      checkScoring([
        { name: 'Uova', unit: 'pt' },
        { name: ' uova ', unit: 'pt' },
      ])
    ).toBe('duplicate');
  });
});

describe('buildCreateSessionRequest', () => {
  const dims = [
    { name: ' Uccelli ', unit: ' pt ' },
    { name: 'Uova', unit: '' },
  ];

  it('a catalog game: gameId, the table in order with the accounts, started at once, the scoring always sent', () => {
    const seats = seatGuest(toggleCompanion(table(), MARCO).players, 'Paolo');
    expect(
      buildCreateSessionRequest({ kind: 'catalog', id: 'game-1', title: 'Wingspan' }, seats, dims)
    ).toEqual({
      gameName: 'Wingspan',
      gameId: 'game-1',
      initialPlayers: [
        { displayName: 'Aaron', userId: ME.userId },
        { displayName: 'Marco', userId: MARCO.userId },
        { displayName: 'Paolo' },
      ],
      startImmediately: true,
      scoringDimensions: ['Uccelli', 'Uova'],
      dimensionUnits: { Uccelli: 'pt', Uova: '' },
    });
  });

  it('a private game: privateGameId and never gameId', () => {
    const request = buildCreateSessionRequest(
      { kind: 'private', id: 'private-1', title: 'Il mio gioco' },
      table(),
      DEFAULT_SCORING
    );
    expect(request.privateGameId).toBe('private-1');
    expect(request).not.toHaveProperty('gameId');
    expect(request.scoringDimensions).toEqual(['Punti']);
    expect(request.dimensionUnits).toEqual({ Punti: 'pts' });
  });
});

describe('isSessionQuotaError', () => {
  it('reads the quota from the code of the answer, not from its text', () => {
    expect(
      isSessionQuotaError(
        new ApiError({ message: 'whatever', statusCode: 400, code: 'quota_exceeded' })
      )
    ).toBe(true);
    expect(
      isSessionQuotaError(
        new ApiError({ message: 'Session limit reached', statusCode: 400, code: 'domain_error' })
      )
    ).toBe(false);
    expect(isSessionQuotaError(new Error('quota_exceeded'))).toBe(false);
  });
});
