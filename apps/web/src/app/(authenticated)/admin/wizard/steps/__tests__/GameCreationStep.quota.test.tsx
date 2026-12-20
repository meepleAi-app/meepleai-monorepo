/**
 * @vitest-environment jsdom
 */

import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { toast } from '@/components/layout';
import { ApiError } from '@/lib/api/core/errors';
import { libraryHomeKey } from '@/lib/library/library-home-cache';
import { getQueryClient } from '@/lib/queryClient';

import { GameCreationStep } from '../GameCreationStep';

// #5397 (#5286): the private games at the plan's limit. The server answers 402 `PRIVATE_GAME_QUOTA_EXCEEDED` with an
// English text, which used to reach the user as «Creazione fallita: … or upgrade your plan …». The code is recognized
// and the sentence is the app's; any other failure keeps «Creazione fallita:» and the server's message.

const addPrivateGame = vi.fn();

vi.mock('@/components/layout', () => ({
  toast: { error: vi.fn(), success: vi.fn(), info: vi.fn() },
}));
vi.mock('@/components/loading', () => ({ Spinner: () => <span data-testid="spinner" /> }));
vi.mock('@/lib/api', () => ({
  api: { library: { addPrivateGame: (...args: unknown[]) => addPrivateGame(...args) } },
}));

// Mounted as the two real pages mount it (`UserWizardClient`): the user wizard, with «Salta PDF».
function renderUserStep(onComplete = vi.fn()) {
  render(
    <GameCreationStep
      mode="user"
      allowSkipPdf
      onSkipPdf={vi.fn()}
      onComplete={onComplete}
      onBack={vi.fn()}
    />
  );
  fireEvent.change(screen.getByLabelText(/Nome del Gioco/), { target: { value: 'Catan' } });
  fireEvent.click(screen.getByRole('button', { name: /Crea e Continua/ }));
  return onComplete;
}

describe('GameCreationStep — private games at the limit (#5397)', () => {
  beforeEach(() => {
    addPrivateGame.mockReset();
    vi.mocked(toast.error).mockClear();
  });

  it("says the limit in the app's words, without the server's text and without a plan to buy", async () => {
    addPrivateGame.mockRejectedValue(
      new ApiError({
        message:
          'You already have 3 private games, the maximum on your current plan. Delete one or upgrade your plan.',
        statusCode: 402,
        code: 'PRIVATE_GAME_QUOTA_EXCEEDED',
      })
    );

    const onComplete = renderUserStep();

    await waitFor(() => expect(vi.mocked(toast.error)).toHaveBeenCalledTimes(1));
    expect(vi.mocked(toast.error)).toHaveBeenCalledWith(
      'Hai raggiunto il limite di giochi privati del tuo piano. Cancellane uno per aggiungerne un altro.'
    );
    expect(onComplete).not.toHaveBeenCalled();
    // The early return leaves through `finally`: the user can delete a game elsewhere and try again.
    await waitFor(() =>
      expect(screen.getByRole('button', { name: /Crea e Continua/ })).toBeEnabled()
    );
  });

  it("another failure still says «Creazione fallita:» with the server's message", async () => {
    addPrivateGame.mockRejectedValue(
      new ApiError({ message: 'Title is required', statusCode: 422, code: 'validation_error' })
    );

    renderUserStep();

    await waitFor(() =>
      expect(vi.mocked(toast.error)).toHaveBeenCalledWith('Creazione fallita: Title is required')
    );
  });
});

// #5464: la home «I miei giochi» elenca anche i giochi privati e non si rilegge al ritorno sulla pagina
// (`refetchOnMount: false`): il gioco creato qui deve segnarla da rileggere, uno rifiutato no.
describe('GameCreationStep — la home della libreria (#5464)', () => {
  const homeIsInvalidated = () =>
    getQueryClient().getQueryState(libraryHomeKey)?.isInvalidated === true;

  beforeEach(() => {
    addPrivateGame.mockReset();
    getQueryClient().setQueryData(libraryHomeKey, { games: [] });
  });

  it('un gioco privato creato la rinnova', async () => {
    addPrivateGame.mockResolvedValue({ id: 'private-1' });
    expect(homeIsInvalidated()).toBe(false);

    const onComplete = renderUserStep();

    await waitFor(() => expect(onComplete).toHaveBeenCalled());
    expect(homeIsInvalidated()).toBe(true);
  });

  it('una creazione rifiutata non la tocca', async () => {
    addPrivateGame.mockRejectedValue(
      new ApiError({ message: 'Title is required', statusCode: 422, code: 'validation_error' })
    );

    renderUserStep();

    await waitFor(() => expect(vi.mocked(toast.error)).toHaveBeenCalled());
    expect(homeIsInvalidated()).toBe(false);
  });
});
