import { describe, expect, it } from 'vitest';
import { buildGameConnections } from '@/components/ui/data-display/meeple-card/nav-items/buildGameConnections';

const counts = { kbCount: 3, chatCount: 0, sessionCount: 5 };
const handlers = {};

describe('buildGameConnections', () => {
  // Issue #4138: the Agent slot is gone (one system agent, ADR-094).
  it('returns 3 items always', () => {
    expect(buildGameConnections(counts, handlers).length).toBe(3);
  });

  it('sets href on each item when gameId provided', () => {
    const items = buildGameConnections(counts, handlers, 'abc123');
    // #5367: the KB slot leads to the documents hub, which lives under /library. `/games/{id}/kb` has no page: a
    // Ctrl/Cmd/Shift-click on the chip (it is a <Link> when it has a count) would land on a 404.
    expect(items.find(i => i.entityType === 'kb')?.href).toBe('/library/abc123/kb');
    expect(items.find(i => i.entityType === 'session')?.href).toBe('/games/abc123/sessions');
    // #5367: the chat slot leads to the one chat of the game, not to the chat-creation redirect.
    expect(items.find(i => i.entityType === 'chat')?.href).toBe('/library/abc123/agent');
  });

  // The KB and Chat hrefs share the game segment with the game page (`gamePageHref`): an id never leaves it.
  // The Sessioni href lives under /games, and keeps the id in its own segment the same way.
  it('encodes the game id in every href', () => {
    const items = buildGameConnections(counts, handlers, 'a/b?c');
    expect(items.find(i => i.entityType === 'kb')?.href).toBe('/library/a%2Fb%3Fc/kb');
    expect(items.find(i => i.entityType === 'chat')?.href).toBe('/library/a%2Fb%3Fc/agent');
    expect(items.find(i => i.entityType === 'session')?.href).toBe('/games/a%2Fb%3Fc/sessions');
  });

  it('href is undefined when no gameId', () => {
    const items = buildGameConnections(counts, handlers);
    expect(items.every(i => i.href === undefined)).toBe(true);
  });

  it('shows count when count > 0', () => {
    const items = buildGameConnections(counts, handlers);
    expect(items.find(i => i.entityType === 'kb')?.count).toBe(3);
    expect(items.find(i => i.entityType === 'session')?.count).toBe(5);
  });

  it('count is undefined when count === 0', () => {
    const items = buildGameConnections(counts, handlers);
    expect(items.find(i => i.entityType === 'chat')?.count).toBeUndefined();
  });
});
