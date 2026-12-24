/**
 * @vitest-environment jsdom
 */

import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { toast } from '@/components/layout';

import { UserWizardClient } from '../client';

// #5436: in the first step «Salta PDF →» did not create the game. It said «Gioco "null" aggiunto alla tua libreria!»,
// because the name is known only after the creation, and closed: what the user had typed was lost, and no
// `POST /api/v1/private-games` left. Decided on 2026-12-24 (b): the button leaves the first step. In the drawer
// «Crea e Continua →» already creates and closes; on the page the PDF step has its own skip.

const addPrivateGame = vi.fn();
const push = vi.fn();

vi.mock('next/navigation', () => ({ useRouter: () => ({ push }) }));
vi.mock('@/components/layout', () => ({
  toast: { error: vi.fn(), success: vi.fn(), info: vi.fn() },
}));
vi.mock('@/components/loading', () => ({ Spinner: () => <span data-testid="spinner" /> }));
vi.mock('@/hooks/useTranslation', () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
vi.mock('@/lib/api', () => ({
  api: { library: { addPrivateGame: (...args: unknown[]) => addPrivateGame(...args) } },
}));
// The upload step is heavy (files, polling): what matters here is the skip it offers, and to which game.
vi.mock('@/app/(authenticated)/admin/wizard/steps/PdfUploadStep', () => ({
  PdfUploadStep: ({ privateGameId, onSkip }: { privateGameId?: string; onSkip?: () => void }) => (
    <div data-testid="pdf-step" data-private-game-id={privateGameId}>
      {onSkip && (
        <button type="button" onClick={onSkip}>
          Salta questo passo
        </button>
      )}
    </div>
  ),
}));
vi.mock('@/components/library/PdfProcessingStatus', () => ({ PdfProcessingStatus: () => null }));

function typeName(name: string) {
  fireEvent.change(screen.getByLabelText(/Nome del Gioco/), { target: { value: name } });
}

describe('UserWizardClient — the first step has no «Salta PDF» (#5436)', () => {
  beforeEach(() => {
    addPrivateGame.mockReset();
    push.mockReset();
    vi.mocked(toast.success).mockClear();
  });

  it('on the page, the first step offers only «Crea e Continua →»', () => {
    render(<UserWizardClient />);
    typeName('Tombola dei nonni');

    expect(screen.getByRole('button', { name: /Crea e Continua/ })).toBeEnabled();
    expect(screen.queryByRole('button', { name: /Salta PDF/ })).not.toBeInTheDocument();
  });

  it('in the drawer, the first step offers only «Crea e Continua →»', () => {
    render(<UserWizardClient compactMode onComplete={vi.fn()} onCancel={vi.fn()} />);
    typeName('Tombola dei nonni');

    expect(screen.getByRole('button', { name: /Crea e Continua/ })).toBeEnabled();
    expect(screen.queryByRole('button', { name: /Salta PDF/ })).not.toBeInTheDocument();
  });

  it('on the page, the PDF is still skipped from the second step, for the game just created', async () => {
    addPrivateGame.mockResolvedValue({ id: 'private-game-1' });
    render(<UserWizardClient />);
    typeName('Tombola dei nonni');

    fireEvent.click(screen.getByRole('button', { name: /Crea e Continua/ }));

    const pdfStep = await screen.findByTestId('pdf-step');
    expect(addPrivateGame).toHaveBeenCalledTimes(1);
    expect(pdfStep).toHaveAttribute('data-private-game-id', 'private-game-1');

    fireEvent.click(screen.getByRole('button', { name: 'Salta questo passo' }));

    expect(vi.mocked(toast.success)).toHaveBeenLastCalledWith(
      'Gioco "Tombola dei nonni" aggiunto senza PDF!'
    );
    expect(push).toHaveBeenCalledWith('/library/private');
  });

  it('in the drawer, «Crea e Continua →» creates the game and closes on its page', async () => {
    addPrivateGame.mockResolvedValue({ id: 'private-game-2' });
    const onComplete = vi.fn();
    render(<UserWizardClient compactMode onComplete={onComplete} onCancel={vi.fn()} />);
    typeName('Tombola dei nonni');

    fireEvent.click(screen.getByRole('button', { name: /Crea e Continua/ }));

    await waitFor(() => expect(onComplete).toHaveBeenCalledTimes(1));
    expect(addPrivateGame).toHaveBeenCalledTimes(1);
    expect(vi.mocked(toast.success)).toHaveBeenLastCalledWith(
      'Gioco "Tombola dei nonni" aggiunto alla tua libreria!'
    );
    expect(push).toHaveBeenCalledWith('/library/private-game-2');
    expect(screen.queryByTestId('pdf-step')).not.toBeInTheDocument();
  });
});
