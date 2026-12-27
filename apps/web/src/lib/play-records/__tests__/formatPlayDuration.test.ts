/**
 * formatPlayDuration (#4755) — the duration of a play record in hours and minutes.
 *
 * The backend serialises a .NET `TimeSpan` with the "c" format: `[d.]hh:mm:ss[.fffffff]`. A play recorded from a
 * live session carries the fraction of a second (`00:14:36.2750260`), and the cards showed that string as it was.
 */
import { describe, expect, it } from 'vitest';

import { formatPlayDuration } from '../formatPlayDuration';

describe('formatPlayDuration', () => {
  it.each([
    ['01:30:00', '1h 30min'],
    ['00:14:00', '14min'],
    ['02:00:00', '2h'],
    ['1.02:15:00', '26h 15min'],
  ])('writes %s as %s', (raw, text) => {
    expect(formatPlayDuration(raw)).toBe(text);
  });

  it.each([
    ['00:14:36.2750260', '14min'],
    ['01:05:59.9999999', '1h 5min'],
    ['1.00:00:00.5', '24h'],
  ])('writes %s, with the fraction of a second, as %s', (raw, text) => {
    expect(formatPlayDuration(raw)).toBe(text);
  });

  it('is empty under a minute, with or without the fraction', () => {
    expect(formatPlayDuration('00:00:36')).toBe('');
    expect(formatPlayDuration('00:00:36.2750260')).toBe('');
  });

  it('is empty without a duration', () => {
    expect(formatPlayDuration(null)).toBe('');
    expect(formatPlayDuration('')).toBe('');
  });

  it.each(['PT14M', 'circa un\u2019ora', '00:14', '00:14:36.', '00:14:36.x', '-00:14:36'])(
    'returns %s, which is not a TimeSpan, as it is',
    raw => {
      expect(formatPlayDuration(raw)).toBe(raw);
    }
  );
});
