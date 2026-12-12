/**
 * `/library/[gameId]/toolbox` — un indirizzo vecchio (#5315, task C3 del piano). Portava alla scheda «Toolkit» della
 * pagina a schede (`?tab=toolbox`), che non c'è più: ora porta alla pagina del gioco, dove «Strumenti» apre gli strumenti
 * della partita in corso.
 */

import { describe, expect, it, vi } from 'vitest';

import ToolboxLegacyRedirect from '../page';

const redirect = vi.hoisted(() => vi.fn());
vi.mock('next/navigation', () => ({ redirect }));

describe('/library/[gameId]/toolbox', () => {
  it('goes to the game page, without the tab of the old page', async () => {
    await ToolboxLegacyRedirect({ params: Promise.resolve({ gameId: 'game-1' }) });

    expect(redirect).toHaveBeenCalledWith('/library/game-1');
  });
});
