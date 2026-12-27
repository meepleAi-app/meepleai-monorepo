/**
 * formatPlayDuration — the duration of a play record, as the cards and the detail show it.
 *
 * The backend writes `PlayRecordDto.duration` as a .NET `TimeSpan` in the "c" format: `[d.]hh:mm:ss[.fffffff]`. A play
 * recorded from a live session carries the fraction of a second (`00:14:36.2750260`). The text is hours and minutes
 * ("1h 5min", "14min"), and the seconds are dropped; under a minute it is empty. A string in any other shape is
 * returned as it is.
 *
 * #4755: one function for `RecordCardGrid`, `RecordCardList` and `PlayRecordDetailBody`, which had a copy each, and
 * none of the three accepted the fraction: the cards showed the raw string.
 */
const DIGITS = /^\d+$/;

/** `[d.]hh:mm:ss[.fffffff]` as days, hours and minutes; null in any other shape. */
function parseTimeSpan(raw: string): { days: number; hours: number; minutes: number } | null {
  const parts = raw.split(':');
  if (parts.length !== 3) return null;
  const [dayHours, minutes, secondsWithFraction] = parts;
  const head = dayHours.split('.');
  const seconds = secondsWithFraction.split('.');
  if (head.length > 2 || seconds.length > 2) return null;
  if (![...head, minutes, ...seconds].every(part => DIGITS.test(part))) return null;
  const hours = head[head.length - 1];
  return {
    days: head.length === 2 ? parseInt(head[0], 10) : 0,
    hours: parseInt(hours, 10),
    minutes: parseInt(minutes, 10),
  };
}

export function formatPlayDuration(raw: string | null): string {
  if (!raw) return '';
  const span = parseTimeSpan(raw);
  if (!span) return raw;
  const hours = span.hours + span.days * 24;
  const h = hours > 0 ? `${hours}h` : '';
  const m = span.minutes > 0 ? `${span.minutes}min` : '';
  return [h, m].filter(Boolean).join(' ');
}
