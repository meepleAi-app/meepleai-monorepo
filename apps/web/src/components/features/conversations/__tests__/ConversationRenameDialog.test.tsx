/**
 * @vitest-environment jsdom
 *
 * ConversationRenameDialog — la finestra «Rinomina la conversazione» (#5367, tappa 3 di #5297, compito C2). Mockup
 * approvato: admin-mockups/design_files/page-game-chat.html (state-03, la rinomina dal menu).
 *
 * La finestra vera sopra il client finto (`@/lib/api`) e il `QueryClient` dell'app: cosa si legge, cosa parte, quando
 * «Salva» è spento e cosa succede se la richiesta fallisce.
 */

import type { ReactElement } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { makeQueryClient } from '@/lib/queryClient';

import { ConversationRenameDialog } from '../ConversationRenameDialog';

const updateThreadTitle = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { chat: { updateThreadTitle } } }));

const THREAD = {
  id: 't1',
  gameId: 'g1',
  privateGameId: null,
  agentId: null,
  agentType: 'qa',
  title: 'Il faro',
  createdAt: '2026-12-14T10:00:00Z',
  lastMessageAt: null,
  messageCount: 0,
  messages: [],
};

interface Options {
  readonly currentTitle?: string;
  readonly firstQuestion?: string | null;
  readonly tint?: 'Petrolio' | null;
  readonly open?: boolean;
}

function dialog(options: Options, onOpenChange = vi.fn(), onRenamed = vi.fn()): ReactElement {
  return (
    <ConversationRenameDialog
      open={options.open ?? true}
      onOpenChange={onOpenChange}
      threadId="t1"
      currentTitle={options.currentTitle ?? 'Il faro e la stiva'}
      firstQuestion={options.firstQuestion === undefined ? 'Quante carte?' : options.firstQuestion}
      tint={options.tint}
      onRenamed={onRenamed}
    />
  );
}

function renderDialog(options: Options = {}) {
  const onOpenChange = vi.fn();
  const onRenamed = vi.fn();
  const queryClient = makeQueryClient();
  const withClient = (ui: ReactElement) => (
    <QueryClientProvider client={queryClient}>{ui}</QueryClientProvider>
  );
  const view = render(withClient(dialog(options, onOpenChange, onRenamed)));
  return {
    onOpenChange,
    onRenamed,
    user: userEvent.setup(),
    rerender: (next: Options) => view.rerender(withClient(dialog(next, onOpenChange, onRenamed))),
  };
}

const field = () => screen.getByRole('textbox', { name: 'Titolo della conversazione' });
const save = () => screen.getByRole('button', { name: 'Salva' });
const cancel = () => screen.getByRole('button', { name: 'Annulla' });

describe('ConversationRenameDialog', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    updateThreadTitle.mockResolvedValue(THREAD);
  });

  it('«Rinomina la conversazione» con «Senza un titolo, vale la prima domanda.»', () => {
    renderDialog();

    const window = screen.getByRole('dialog', { name: 'Rinomina la conversazione' });
    expect(window).toHaveAccessibleDescription('Senza un titolo, vale la prima domanda.');
    expect(screen.getByText('Senza un titolo, vale la prima domanda.')).toBeInTheDocument();
  });

  it('chiusa non c’è niente nel DOM', () => {
    renderDialog({ open: false });

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('il campo parte dal titolo di oggi; «Salva» manda il titolo, chiude, onRenamed("Il faro")', async () => {
    const { user, onOpenChange, onRenamed } = renderDialog();

    expect(field()).toHaveValue('Il faro e la stiva');
    await user.clear(field());
    await user.type(field(), '  Il faro ');
    await user.click(save());

    await waitFor(() => expect(onRenamed).toHaveBeenCalledWith('Il faro'));
    expect(updateThreadTitle).toHaveBeenCalledTimes(1);
    expect(updateThreadTitle).toHaveBeenCalledWith('t1', 'Il faro');
    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(onRenamed).toHaveBeenCalledTimes(1);
  });

  it('Invio nel campo salva come «Salva»', async () => {
    const { user, onRenamed } = renderDialog();

    await user.clear(field());
    await user.type(field(), 'Il faro{Enter}');

    await waitFor(() => expect(onRenamed).toHaveBeenCalledWith('Il faro'));
    expect(updateThreadTitle).toHaveBeenCalledWith('t1', 'Il faro');
  });

  it('campo vuoto su un thread già titolato: si salva la prima domanda, come dice il testo', async () => {
    const { user, onRenamed } = renderDialog({
      currentTitle: 'Il faro',
      firstQuestion: ' Quante carte? ',
    });

    await user.clear(field());
    await user.click(save());

    await waitFor(() => expect(onRenamed).toHaveBeenCalledWith('Quante carte?'));
    expect(updateThreadTitle).toHaveBeenCalledWith('t1', 'Quante carte?');
  });

  it('«Salva» spento finché il titolo da salvare è quello di oggi', async () => {
    const { user } = renderDialog();

    expect(save()).toBeDisabled();
    await user.type(field(), '!');
    expect(save()).toBeEnabled();
    await user.keyboard('{Backspace}');
    expect(save()).toBeDisabled();
    // Spazi ai bordi non sono un titolo diverso.
    await user.type(field(), '  ');
    expect(save()).toBeDisabled();
  });

  it('thread senza titolo: il campo parte dalla prima domanda e «Salva» è spento; svuotato resta spento', async () => {
    const { user } = renderDialog({
      currentTitle: 'Quante carte?',
      firstQuestion: 'Quante carte?',
    });

    expect(field()).toHaveValue('Quante carte?');
    expect(save()).toBeDisabled();
    await user.clear(field());
    // Vuoto vale la prima domanda, cioè il titolo di oggi.
    expect(save()).toBeDisabled();
    expect(updateThreadTitle).not.toHaveBeenCalled();
  });

  it('«Salva» spento durante la richiesta, e la finestra non si chiude finché è in volo', async () => {
    let finish: (value: typeof THREAD) => void = () => undefined;
    updateThreadTitle.mockReturnValue(
      new Promise<typeof THREAD>(resolve => {
        finish = resolve;
      })
    );
    const { user, onOpenChange, onRenamed } = renderDialog();

    await user.type(field(), '!');
    await user.click(save());

    await waitFor(() => expect(save()).toBeDisabled());
    expect(cancel()).toBeDisabled();
    await user.keyboard('{Escape}');
    expect(onOpenChange).not.toHaveBeenCalled();
    // Un secondo tocco non manda una seconda richiesta.
    await user.click(save());
    expect(updateThreadTitle).toHaveBeenCalledTimes(1);

    finish(THREAD);
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false));
    expect(onRenamed).toHaveBeenCalledTimes(1);
  });

  it('senza titolo e senza prima domanda «Salva» resta spento', async () => {
    const { user, onOpenChange } = renderDialog({
      currentTitle: 'Nuova conversazione',
      firstQuestion: null,
    });

    await user.clear(field());
    expect(save()).toBeDisabled();
    // Nemmeno Invio manda una richiesta.
    await user.type(field(), '   {Enter}');
    expect(save()).toBeDisabled();
    expect(updateThreadTitle).not.toHaveBeenCalled();
    expect(onOpenChange).not.toHaveBeenCalled();
  });

  it('«Annulla» chiude senza richieste', async () => {
    const { user, onOpenChange, onRenamed } = renderDialog();

    await user.type(field(), '!');
    await user.click(cancel());

    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(updateThreadTitle).not.toHaveBeenCalled();
    expect(onRenamed).not.toHaveBeenCalled();
  });

  it('errore: role=alert «Non è stato possibile salvare il titolo. Riprova.», il dialogo resta aperto', async () => {
    updateThreadTitle.mockRejectedValueOnce(new Error('boom'));
    const { user, onOpenChange, onRenamed } = renderDialog();

    await user.type(field(), '!');
    await user.click(save());

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Non è stato possibile salvare il titolo. Riprova.'
    );
    expect(screen.getByRole('dialog', { name: 'Rinomina la conversazione' })).toBeInTheDocument();
    expect(onOpenChange).not.toHaveBeenCalled();
    expect(onRenamed).not.toHaveBeenCalled();
    // Si può riprovare: il campo com'era, col fuoco; e l'avviso se ne va.
    expect(field()).toHaveValue('Il faro e la stiva!');
    expect(field()).toHaveFocus();
    expect(save()).toBeEnabled();
    await user.click(save());
    await waitFor(() => expect(onRenamed).toHaveBeenCalledWith('Il faro e la stiva!'));
    expect(updateThreadTitle).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('riaperta riparte dal titolo di oggi, senza l’avviso della volta prima', async () => {
    updateThreadTitle.mockRejectedValueOnce(new Error('boom'));
    const { user, rerender } = renderDialog();

    await user.type(field(), '!');
    await user.click(save());
    await screen.findByRole('alert');

    rerender({ open: false });
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    rerender({ open: true });

    expect(field()).toHaveValue('Il faro e la stiva');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('«Salva» prende la tinta solo se arriva `tint`', () => {
    const { rerender } = renderDialog({ tint: 'Petrolio' });

    expect(save().closest('[data-tint]')).toHaveAttribute('data-tint', 'Petrolio');
    expect(save()).toHaveClass('bg-tint-cta');

    rerender({ tint: null });
    expect(save()).not.toHaveClass('bg-tint-cta');
  });
});
