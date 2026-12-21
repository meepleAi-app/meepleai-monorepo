import { describe, expect, it } from 'vitest';

import { formatItalianMessage, italianPageCount } from '../italian-message';

describe('italianPageCount (#5407)', () => {
  it.each([
    [0, '0 pagine'],
    [1, '1 pagina'],
    [2, '2 pagine'],
    [24, '24 pagine'],
  ])('%i', (count, expected) => {
    expect(italianPageCount(count)).toBe(expected);
  });

  it('reads the Italian catalogue, whatever the language of the test runner', () => {
    expect(formatItalianMessage('gamebook.upload.progress', { processed: 1, total: 1 })).toBe(
      '1 / 1 pagina'
    );
  });
});
