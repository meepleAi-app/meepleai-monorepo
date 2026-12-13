/**
 * `/sessions/new` — un indirizzo vecchio (#5315, tappa 2 di #5297, decisione 11 del piano).
 *
 * Era la pagina dei wizard di creazione (desktop, mobile e «Serata di Gioco»). Una partita ora si avvia dal foglio
 * «Chi gioca?» della pagina del gioco: con `?gameId` l'indirizzo porta lì e apre il foglio (`?play=1`); senza, porta
 * alla libreria, dove si sceglie il gioco. Un id di gioco privato arriva come `gameId`: `/library/[gameId]` lo passa a
 * `/library/private/[id]` con il suo `?play=1`. Reindirizzamento sul server (307), deciso solo sull'indirizzo.
 */

import { beforeEach, describe, expect, it, vi } from 'vitest';

import NewSessionRedirect from '../page';

const redirect = vi.hoisted(() => vi.fn());
vi.mock('next/navigation', () => ({ redirect }));

type SearchParams = Record<string, string | string[] | undefined>;

async function visit(searchParams: SearchParams): Promise<void> {
  await NewSessionRedirect({ searchParams: Promise.resolve(searchParams) });
}

describe('/sessions/new (#5315)', () => {
  beforeEach(() => {
    redirect.mockClear();
  });

  it('with a game: the game page, with the sheet «Chi gioca?» open', async () => {
    await visit({ gameId: 'g1' });

    expect(redirect).toHaveBeenCalledWith('/library/g1?play=1');
  });

  it('without a game: the library, where the game is chosen', async () => {
    await visit({});

    expect(redirect).toHaveBeenCalledWith('/library');
  });

  it('the old parameters of the wizards say nothing more: the game name and the toolkit are dropped', async () => {
    await visit({ gameId: 'g1', gameName: 'Catan' });
    expect(redirect).toHaveBeenLastCalledWith('/library/g1?play=1');

    // A toolkit id (the old «Usa in sessione» of the toolkit drawer): the wizards ignored it already.
    await visit({ toolkitId: 't1' });
    expect(redirect).toHaveBeenLastCalledWith('/library');
  });

  it('an id made of spaces is no game', async () => {
    await visit({ gameId: '   ' });

    expect(redirect).toHaveBeenCalledWith('/library');
  });

  it('the id is trimmed and goes into the address encoded, never as a path of its own', async () => {
    await visit({ gameId: ' g1 ' });
    expect(redirect).toHaveBeenLastCalledWith('/library/g1?play=1');

    await visit({ gameId: '../admin' });
    expect(redirect).toHaveBeenLastCalledWith('/library/..%2Fadmin?play=1');
  });

  it('a repeated parameter counts once: the first', async () => {
    await visit({ gameId: ['g1', 'g2'] });

    expect(redirect).toHaveBeenCalledWith('/library/g1?play=1');
  });
});
