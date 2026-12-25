/**
 * #5357: the tab of `/library` said the generic title of the app, and a screen reader that came back from a game
 * heard nothing. The page says what its `<h1>` says. The title is in the metadata of the page, not of a layout: a
 * layout's would be the title of every page under `/library` that has none of its own.
 */

import { describe, expect, it } from 'vitest';

import { metadata } from '../page';

describe('/library — il titolo della scheda (#5357)', () => {
  it('says the heading of the page, «I miei giochi»', () => {
    expect(metadata.title).toBe('I miei giochi · MeepleAI');
  });
});
