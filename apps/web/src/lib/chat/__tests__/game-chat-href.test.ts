/**
 * Gli indirizzi della chat del gioco (#5367, tappa 3 di #5297, compito C1).
 *
 * Un modulo solo li compone e li legge: la pagina del gioco, il librogame, l'elenco delle conversazioni, l'hub e le due
 * rotte di rimando. Se ogni consumatore li scrivesse da sé, un id con una barra o uno spazio porterebbe altrove da una
 * schermata all'altra.
 */

import { describe, expect, it } from 'vitest';

import {
  CHAT_NEW_PARAM,
  CHAT_THREAD_PARAM,
  gameChatHref,
  gamePageHref,
  threadChatHref,
  threadSelectionFromParams,
} from '../game-chat-href';

const params = (query: string) => new URLSearchParams(query);

describe('gamePageHref', () => {
  it('porta alla pagina del gioco del catalogo e a quella del gioco privato', () => {
    expect(gamePageHref({ kind: 'catalog', id: 'g1' })).toBe('/library/g1');
    expect(gamePageHref({ kind: 'private', id: 'p1' })).toBe('/library/private/p1');
  });

  it("codifica l'id, così non esce dal suo segmento", () => {
    expect(gamePageHref({ kind: 'catalog', id: '../admin' })).toBe('/library/..%2Fadmin');
  });
});

describe('gameChatHref', () => {
  it('senza opzioni apre la chat del gioco, quella del catalogo e quella privata', () => {
    expect(gameChatHref({ kind: 'catalog', id: 'g1' })).toBe('/library/g1/agent');
    expect(gameChatHref({ kind: 'private', id: 'p1' })).toBe('/library/private/p1/agent');
  });

  it('con `thread` riapre quella conversazione, con il suo id codificato', () => {
    expect(gameChatHref({ kind: 'catalog', id: 'g1' }, { thread: 'a b' })).toBe(
      '/library/g1/agent?thread=a%20b'
    );
    expect(gameChatHref({ kind: 'private', id: 'p1' }, { thread: 't1' })).toBe(
      '/library/private/p1/agent?thread=t1'
    );
  });

  it('con `fresh` apre una conversazione nuova', () => {
    expect(gameChatHref({ kind: 'private', id: 'p1' }, { fresh: true })).toBe(
      '/library/private/p1/agent?new=1'
    );
    expect(gameChatHref({ kind: 'catalog', id: 'g1' }, { fresh: true })).toBe(
      '/library/g1/agent?new=1'
    );
  });

  it("codifica l'id del gioco, così non esce dal suo segmento", () => {
    expect(gameChatHref({ kind: 'catalog', id: '../admin' })).toBe('/library/..%2Fadmin/agent');
    expect(gameChatHref({ kind: 'private', id: 'a/b?c' })).toBe('/library/private/a%2Fb%3Fc/agent');
  });

  it('codifica ogni carattere che in un parametro avrebbe un altro significato', () => {
    expect(gameChatHref({ kind: 'catalog', id: 'g1' }, { thread: 'a&new=1#x' })).toBe(
      '/library/g1/agent?thread=a%26new%3D1%23x'
    );
  });
});

describe('threadChatHref', () => {
  it('porta alla chat del gioco del thread, con `?thread=` per riaprire proprio quello', () => {
    expect(threadChatHref({ id: 't1', gameId: 'g1', privateGameId: null })).toBe(
      '/library/g1/agent?thread=t1'
    );
    expect(threadChatHref({ id: 't1', gameId: 'g1' })).toBe('/library/g1/agent?thread=t1');
  });

  it('per un gioco privato `privateGameId` vince su `gameId`, che coincide', () => {
    expect(threadChatHref({ id: 't1', gameId: 'p1', privateGameId: 'p1' })).toBe(
      '/library/private/p1/agent?thread=t1'
    );
  });

  it('vince `privateGameId` anche quando `gameId` è un altro id', () => {
    expect(threadChatHref({ id: 't1', gameId: 'g1', privateGameId: 'p1' })).toBe(
      '/library/private/p1/agent?thread=t1'
    );
  });

  it('un thread senza gioco non ha una chat a cui portare: null', () => {
    expect(threadChatHref({ id: 't1', gameId: null, privateGameId: null })).toBeNull();
    expect(threadChatHref({ id: 't1', gameId: null })).toBeNull();
  });
});

describe('threadSelectionFromParams', () => {
  it('`?thread=` apre quel thread', () => {
    expect(threadSelectionFromParams(params('thread=t1'))).toEqual({ kind: 'thread', id: 't1' });
  });

  it('`?new=1` apre una conversazione nuova', () => {
    expect(threadSelectionFromParams(params('new=1'))).toEqual({ kind: 'new' });
  });

  it('con tutti e due vince il thread: chi lo nomina vuole riaprirlo', () => {
    expect(threadSelectionFromParams(params('thread=t1&new=1'))).toEqual({
      kind: 'thread',
      id: 't1',
    });
  });

  it('un `thread` vuoto non nomina niente: si riapre l’ultimo', () => {
    expect(threadSelectionFromParams(params('thread='))).toEqual({ kind: 'latest' });
  });

  it('un `thread` vuoto non toglie il valore a `new=1`', () => {
    expect(threadSelectionFromParams(params('thread=&new=1'))).toEqual({ kind: 'new' });
  });

  it('senza parametri, o senza il contenitore dei parametri, si riapre l’ultimo', () => {
    expect(threadSelectionFromParams(params(''))).toEqual({ kind: 'latest' });
    expect(threadSelectionFromParams(null)).toEqual({ kind: 'latest' });
  });

  it('`new` vale solo con `1`', () => {
    expect(threadSelectionFromParams(params('new=0'))).toEqual({ kind: 'latest' });
    expect(threadSelectionFromParams(params('new='))).toEqual({ kind: 'latest' });
  });

  it('legge il parametro come lo scrive `gameChatHref`, anche con un id codificato', () => {
    const query = (href: string) => href.slice(href.indexOf('?') + 1);
    const game = { kind: 'catalog', id: 'g1' } as const;

    expect(
      threadSelectionFromParams(params(query(gameChatHref(game, { thread: 'a b&c' }))))
    ).toEqual({ kind: 'thread', id: 'a b&c' });
    expect(threadSelectionFromParams(params(query(gameChatHref(game, { fresh: true }))))).toEqual({
      kind: 'new',
    });
  });
});

describe('i nomi dei parametri', () => {
  it('sono `thread` e `new`, quelli che le rotte di rimando conservano', () => {
    expect(CHAT_THREAD_PARAM).toBe('thread');
    expect(CHAT_NEW_PARAM).toBe('new');
  });
});
