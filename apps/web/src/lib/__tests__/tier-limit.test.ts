/**
 * #4168 (5g-b), #5286, #5367 (C6) — la domanda fermata dalla quota del piano.
 *
 * Il backend chiude lo stream con un evento Error di codice `TIER_LIMIT_EXCEEDED`: `current`,
 * `max`, `upgradeUrl` come nel 403 `tier_limit_exceeded`, e `resetsAt`, la fine della finestra del
 * contatore (ISO 8601 UTC con la Z). Questi test fissano come il client li legge e come li dice.
 */

import { describe, expect, it } from 'vitest';

import {
  localTimeOf,
  quotaResetsAt,
  readTierLimit,
  tierLimitMessage,
  TIER_LIMIT_TITLE,
} from '../tier-limit';

describe('readTierLimit', () => {
  it('reads the numbers and the link the backend sends', () => {
    expect(
      readTierLimit({
        errorCode: 'TIER_LIMIT_EXCEEDED',
        limitType: 'AgentQuery',
        current: 3,
        max: 3,
        upgradeUrl: '/pricing',
      })
    ).toEqual({ current: 3, max: 3, upgradeUrl: '/pricing' });
  });

  /**
   * Il link finisce in un `href`: deve essere un percorso di questo sito. Qualunque altra cosa
   * torna alla pagina dei piani.
   */
  it.each([
    ['https://evil.example/pricing'],
    ['//evil.example'],
    ['javascript:alert(1)'],
    [undefined],
    [42],
  ])('falls back to the plans page when the link is %s', upgradeUrl => {
    expect(readTierLimit({ current: 3, max: 3, upgradeUrl }).upgradeUrl).toBe('/pricing');
  });

  /** Un numero che manca non diventa uno zero: «0 su 0» sarebbe una bugia. */
  it.each([
    [{ max: 3 }],
    [{ current: 3 }],
    [{ current: '3', max: '3' }],
    [{ current: 3, max: 0 }],
    [{ current: -1, max: 3 }],
    [{ current: 1.5, max: 3 }],
    [{ current: 3, max: 1e21 }],
    [null],
    ['not an object'],
  ])('leaves the numbers out when they are not both there: %j', data => {
    const limit = readTierLimit(data);

    expect(limit.current).toBeUndefined();
    expect(limit.max).toBeUndefined();
    expect(limit.upgradeUrl).toBe('/pricing');
  });

  it('keeps the moment the counter starts again, as the server wrote it', () => {
    expect(
      readTierLimit({
        current: 20,
        max: 20,
        upgradeUrl: '/pricing',
        resetsAt: '2026-12-15T00:00:00Z',
      }).resetsAt
    ).toBe('2026-12-15T00:00:00Z');
  });

  it('keeps a moment with fractional seconds and a numeric offset', () => {
    expect(readTierLimit({ resetsAt: '2026-12-15T00:00:00.0000000Z' }).resetsAt).toBe(
      '2026-12-15T00:00:00.0000000Z'
    );
    expect(readTierLimit({ resetsAt: '2026-12-15T01:00:00+01:00' }).resetsAt).toBe(
      '2026-12-15T01:00:00+01:00'
    );
  });

  /**
   * Una data che non si legge, o che si legge in un fuso che non è dichiarato, darebbe un'ora
   * sbagliata detta con sicurezza: meglio la regola di oggi, la mezzanotte UTC.
   */
  it.each([
    ['domani'],
    [''],
    ['15'],
    ['2026-12-15'],
    ['2026-12-15T00:00:00'],
    ['2026-13-45T00:00:00Z'],
    [1797292800000],
    [null],
  ])('leaves resetsAt out when it is not a date with a zone: %j', resetsAt => {
    const limit = readTierLimit({ current: 20, max: 20, upgradeUrl: '/pricing', resetsAt });

    expect(limit).not.toHaveProperty('resetsAt');
    expect(limit.current).toBe(20);
  });

  it('does not invent resetsAt when the backend sends none', () => {
    expect(readTierLimit({ current: 3, max: 3, upgradeUrl: '/pricing' })).not.toHaveProperty(
      'resetsAt'
    );
  });
});

describe('quotaResetsAt', () => {
  it('is the moment the server gave', () => {
    expect(
      quotaResetsAt({ upgradeUrl: '/pricing', resetsAt: '2026-12-15T00:00:00Z' }).toISOString()
    ).toBe('2026-12-15T00:00:00.000Z');
  });

  /** Il server vince sulla regola: la finestra potrebbe non chiudersi a mezzanotte. */
  it('does not round the moment the server gave to a midnight', () => {
    expect(
      quotaResetsAt(
        { upgradeUrl: '/pricing', resetsAt: '2026-12-15T10:30:00Z' },
        new Date('2026-12-14T23:30:00Z')
      ).toISOString()
    ).toBe('2026-12-15T10:30:00.000Z');
  });

  /** Senza `resetsAt` vale la regola di sempre: la quota conta per giorno UTC. */
  it.each([
    ['2026-12-14T23:30:00Z', '2026-12-15T00:00:00.000Z'],
    ['2026-12-14T10:00:00Z', '2026-12-15T00:00:00.000Z'],
    // A mezzanotte in punto il giorno nuovo è già cominciato: la prossima è fra un giorno.
    ['2026-12-15T00:00:00Z', '2026-12-16T00:00:00.000Z'],
    ['2026-12-31T22:00:00Z', '2027-01-01T00:00:00.000Z'],
  ])('without it, at %s the next UTC midnight is %s', (now, expected) => {
    expect(quotaResetsAt({ upgradeUrl: '/pricing' }, new Date(now)).toISOString()).toBe(expected);
  });
});

/**
 * Dire solo «mezzanotte UTC» lascia il conto a chi legge, che in Italia la trova all'una o alle due
 * di notte: l'ora si dice nel fuso del posto in cui è l'utente.
 */
describe('localTimeOf', () => {
  it.each([
    ['2026-12-15T00:00:00Z', 'Europe/Rome', '01:00'],
    ['2026-07-15T00:00:00Z', 'Europe/Rome', '02:00'],
    // La mezzanotte è «00:00», non «24:00»: il ciclo è h23.
    ['2026-07-15T00:00:00Z', 'UTC', '00:00'],
    ['2026-12-15T00:00:00Z', 'America/New_York', '19:00'],
    ['2026-12-15T00:00:00Z', 'Asia/Kolkata', '05:30'],
  ])('%s in %s is %s', (at, timeZone, expected) => {
    expect(localTimeOf(new Date(at), timeZone)).toBe(expected);
  });
});

describe('tierLimitMessage', () => {
  it('says how many questions were used and when the count starts again', () => {
    expect(tierLimitMessage({ current: 20, max: 20, upgradeUrl: '/pricing' }, '01:00')).toBe(
      'Hai usato 20 domande su 20 del tuo piano. Il conteggio riparte alle 01:00.'
    );
  });

  it('does without the numbers when the backend did not send them', () => {
    expect(tierLimitMessage({ upgradeUrl: '/pricing' }, '01:00')).toBe(
      'Hai usato tutte le domande di oggi del tuo piano. Il conteggio riparte alle 01:00.'
    );
  });

  it('says the hour of the moment the server gave, in the time zone of the reader', () => {
    const resetsAt = '2026-12-15T10:30:00Z';
    const message = tierLimitMessage({ upgradeUrl: '/pricing', resetsAt });

    expect(message).toMatch(/riparte alle \d{2}:\d{2}\.$/);
    expect(message).toContain(`riparte alle ${localTimeOf(new Date(resetsAt))}.`);
    // Non è la mezzanotte UTC di riserva: in nessun fuso 10:30 UTC e 00:00 UTC hanno la stessa ora.
    expect(message).not.toContain(`riparte alle ${localTimeOf(new Date('2026-12-15T00:00:00Z'))}.`);
  });

  it('does not offer the plans or a way to buy', () => {
    const message = tierLimitMessage({ current: 3, max: 3, upgradeUrl: '/pricing' }, '01:00');

    expect(message).not.toMatch(/piani|premium|acquista|UTC/i);
  });
});

describe('TIER_LIMIT_TITLE', () => {
  it('is the title of the mockup', () => {
    expect(TIER_LIMIT_TITLE).toBe('Per oggi le domande sono finite');
  });
});
