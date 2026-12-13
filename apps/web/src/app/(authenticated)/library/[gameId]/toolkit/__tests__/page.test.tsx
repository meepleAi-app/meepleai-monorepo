/**
 * `/library/[gameId]/toolkit` — un indirizzo vecchio (#5315, tappa 2 di #5297, decisione 13 del piano).
 *
 * Era la pagina di avvio del toolkit, il settimo modo di avviare una partita. Una partita ora si avvia dal foglio
 * «Chi gioca?» della pagina del gioco, e la vista toolkit di una partita in corso (`/library/[gameId]/toolkit/[sessionId]`)
 * si apre da «Strumenti». L'indirizzo nudo porta alla pagina del gioco, come `/toolbox`: lo usano ancora la scheda
 * «Toolkit» del librogame e i segnalibri.
 */

import { describe, expect, it, vi } from 'vitest';

import ToolkitLegacyRedirect from '../page';

const redirect = vi.hoisted(() => vi.fn());
vi.mock('next/navigation', () => ({ redirect }));

describe('/library/[gameId]/toolkit (#5315)', () => {
  it('goes to the game page, where a game starts and «Strumenti» opens the toolkit of the game in progress', async () => {
    await ToolkitLegacyRedirect({ params: Promise.resolve({ gameId: 'game-1' }) });

    expect(redirect).toHaveBeenCalledWith('/library/game-1');
  });
});
