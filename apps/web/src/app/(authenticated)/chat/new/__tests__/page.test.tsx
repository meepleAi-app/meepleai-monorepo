/**
 * `/chat/new` — un indirizzo vecchio (#5367, tappa 3 di #5297, compito D5; D8, D-2 del piano).
 *
 * Era la pagina che faceva scegliere un gioco e creava il thread. La chat ora sta nel gioco, una per gioco: con un gioco
 * (`?game`, o `?gameId` dei link più vecchi) l'indirizzo porta alla sua chat; senza, alla libreria, dove si sceglie il
 * gioco. Un id di gioco privato va alla chat del catalogo lo stesso: `/library/[gameId]/agent` lo passa a
 * `/library/private/[id]/agent` (C20). Reindirizzamento sul server, deciso solo sull'indirizzo.
 */

import { beforeEach, describe, expect, it, vi } from 'vitest';

import NewChatRedirect from '../page';

const redirect = vi.hoisted(() => vi.fn());
vi.mock('next/navigation', () => ({ redirect }));

type SearchParams = Record<string, string | string[] | undefined>;

async function visit(searchParams: SearchParams): Promise<void> {
  await NewChatRedirect({ searchParams: Promise.resolve(searchParams) });
}

describe('/chat/new (#5367)', () => {
  beforeEach(() => {
    redirect.mockClear();
  });

  it('?game: la chat del gioco', async () => {
    await visit({ game: 'g1' });

    expect(redirect).toHaveBeenCalledTimes(1);
    expect(redirect).toHaveBeenCalledWith('/library/g1/agent');
  });

  it('?gameId vale come ?game', async () => {
    await visit({ gameId: 'g1' });

    expect(redirect).toHaveBeenCalledWith('/library/g1/agent');
  });

  it('?game vince su ?gameId', async () => {
    await visit({ game: 'g1', gameId: 'g2' });

    expect(redirect).toHaveBeenCalledWith('/library/g1/agent');
  });

  it('senza gioco: la libreria', async () => {
    await visit({});
    expect(redirect).toHaveBeenLastCalledWith('/library');

    // Gli altri parametri della pagina di prima (le basi di conoscenza scelte) non dicono più niente.
    await visit({ kbIds: 'k1,k2' });
    expect(redirect).toHaveBeenLastCalledWith('/library');
  });

  it('id di soli spazi: la libreria; id con barre: codificato', async () => {
    await visit({ game: '   ' });
    expect(redirect).toHaveBeenLastCalledWith('/library');

    // Un `?game` vuoto non nomina un gioco, e non nasconde il `?gameId` che c'è.
    await visit({ game: '  ', gameId: 'g2' });
    expect(redirect).toHaveBeenLastCalledWith('/library/g2/agent');

    await visit({ game: ' g1 ' });
    expect(redirect).toHaveBeenLastCalledWith('/library/g1/agent');

    // L'id resta nel suo segmento: non diventa un percorso.
    await visit({ game: '../admin' });
    expect(redirect).toHaveBeenLastCalledWith('/library/..%2Fadmin/agent');
  });

  it('parametro ripetuto: conta il primo', async () => {
    await visit({ game: ['g1', 'g2'] });
    expect(redirect).toHaveBeenLastCalledWith('/library/g1/agent');

    await visit({ gameId: ['g3', 'g4'] });
    expect(redirect).toHaveBeenLastCalledWith('/library/g3/agent');
  });
});
