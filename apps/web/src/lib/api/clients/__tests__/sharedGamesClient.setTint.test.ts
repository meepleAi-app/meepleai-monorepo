/** #5305: la scelta della tinta di un gioco del catalogo, o il ritorno ad automatica. */
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { createSharedGamesClient } from '../sharedGamesClient';
import type { HttpClient } from '../../core/httpClient';

const httpClient = {
  get: vi.fn(),
  post: vi.fn(),
  put: vi.fn(),
  delete: vi.fn(),
  patch: vi.fn(),
} as unknown as HttpClient;

describe('sharedGamesClient.setTint (#5305)', () => {
  beforeEach(() => vi.clearAllMocks());

  it('manda il nome della tinta', async () => {
    await createSharedGamesClient({ httpClient }).setTint('game-1', 'Bosco');
    expect(httpClient.put).toHaveBeenCalledWith('/api/v1/admin/shared-games/game-1/tint', {
      tint: 'Bosco',
    });
  });

  it('manda null per tornare ad automatica', async () => {
    await createSharedGamesClient({ httpClient }).setTint('game-1', null);
    expect(httpClient.put).toHaveBeenCalledWith('/api/v1/admin/shared-games/game-1/tint', {
      tint: null,
    });
  });
});
