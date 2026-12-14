/**
 * Contract test: the legacy sub-routes of a game land on the game page of today (#5315, tappa 2 di #5297).
 *
 * Until #5315 `/library/[gameId]` had five tabs, and the redirects of `next.config.js` reached one of them through
 * `?tab=` (since 2026-10-07 bound to the page's tab validator, after #1004: unknown ids opened Info in silence). The
 * tabs are gone. The page reads one `?tab=` only, `aiChat` — the link saved in the notifications already sent — and
 * sends it on to the chat of the game, `/library/[gameId]/agent`. Any other `?tab=` is dropped without a trace: the
 * very silent fallback #1004 was about. So a redirect never lands on the game page with a `?tab=`; the chat has its
 * own address, and the redirects that meant it point there directly.
 */
import { describe, expect, it } from 'vitest';

import nextConfig from '../../next.config.js';

interface RedirectEntry {
  source: string;
  destination: string;
  permanent?: boolean;
}

type ConfigWithRedirects = {
  redirects?: () => Promise<RedirectEntry[]>;
};

/** Destinations landing on the game page itself (not on one of its sub-routes). */
const GAME_PAGE_DESTINATION = /^\/library\/:id(\?|$)/;

async function loadRedirects(): Promise<RedirectEntry[]> {
  const redirects = (nextConfig as ConfigWithRedirects).redirects;
  expect(typeof redirects).toBe('function');
  return (await redirects!()) ?? [];
}

describe('next.config.js — the legacy sub-routes of a game', () => {
  it('never land on the game page with a ?tab=, which the page would drop in silence', async () => {
    const redirects = await loadRedirects();
    const gamePage = redirects.filter(r => GAME_PAGE_DESTINATION.test(r.destination));

    // Guard against the filter silently matching nothing: a passing assertion over an empty set would make this
    // whole test vacuous.
    expect(gamePage.length).toBeGreaterThan(0);
    expect(gamePage.filter(r => r.destination.includes('?'))).toEqual([]);
  });

  it('send the chat of the game to its own address', async () => {
    const redirects = await loadRedirects();
    const destinationOf = (source: string) => redirects.find(r => r.source === source)?.destination;

    expect(destinationOf('/library/games/:id/agent')).toBe('/library/:id/agent');
    // The agent surface is also where the KB lives, so both legacy `/games/:id/*` entry points land on the chat.
    expect(destinationOf('/games/:id/knowledge-base')).toBe('/library/:id/agent');
    expect(destinationOf('/games/:id/agents')).toBe('/library/:id/agent');
  });

  it('send the sub-routes with no page of their own to the game page', async () => {
    const redirects = await loadRedirects();
    const destinationOf = (source: string) => redirects.find(r => r.source === source)?.destination;

    // `toolkit` and `sessions` opened the Toolkit and Partite tabs; `faq`, `reviews`, `rules` and `strategies` never
    // had a counterpart. The game page has «Strumenti» and «Ultima partita» in their place.
    for (const source of [
      '/library/games/:id/toolkit',
      '/library/games/:id/sessions',
      '/library/games/:id/faqs',
      '/library/games/:id/reviews',
      '/library/games/:id/rules',
      '/library/games/:id/strategies',
    ]) {
      expect(destinationOf(source), source).toBe('/library/:id');
    }
  });

  it('still has no catch-all for the bare `/library/games/:id` form (#1004, #4105)', async () => {
    const redirects = await loadRedirects();
    expect(redirects.map(r => r.source)).not.toContain('/library/games/:id');
  });
});
