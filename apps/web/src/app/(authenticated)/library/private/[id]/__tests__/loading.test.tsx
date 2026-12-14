/**
 * @vitest-environment jsdom
 *
 * Il caricamento di `/library/private/[id]` (#5315, revisione di C4): la forma della pagina del gioco, come
 * `/library/[gameId]`, non la griglia della libreria (il `loading.tsx` più vicino finché la rotta non aveva il suo).
 */

import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import PrivateGameLoading from '../loading';

describe('/library/private/[id] — loading', () => {
  it('is the skeleton of the game page', () => {
    render(<PrivateGameLoading />);

    expect(screen.getByText('Caricamento del gioco…')).toBeInTheDocument();
  });
});
