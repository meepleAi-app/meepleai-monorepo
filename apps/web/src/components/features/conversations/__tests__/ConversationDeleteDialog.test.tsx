/**
 * @vitest-environment jsdom
 *
 * ConversationDeleteDialog — la conferma «Cancellare «…»?» (#5367, tappa 3 di #5297, compito C2). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (la conferma della cancellazione, in «Le tue conversazioni»).
 *
 * La cancellazione è definitiva: la finestra la dice, chiede conferma e non parte per sbaglio.
 */

import type { ReactElement } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { makeQueryClient } from '@/lib/queryClient';

import { ConversationDeleteDialog } from '../ConversationDeleteDialog';

const deleteThread = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { chat: { deleteThread } } }));

function renderDialog(open = true) {
  const onOpenChange = vi.fn();
  const onDeleted = vi.fn();
  const queryClient = makeQueryClient();
  const ui = (isOpen: boolean): ReactElement => (
    <QueryClientProvider client={queryClient}>
      <ConversationDeleteDialog
        open={isOpen}
        onOpenChange={onOpenChange}
        threadId="t1"
        title="Il faro e la stiva"
        gameName="Porto Ventoso"
        onDeleted={onDeleted}
      />
    </QueryClientProvider>
  );
  const view = render(ui(open));
  return {
    onOpenChange,
    onDeleted,
    user: userEvent.setup(),
    rerender: (next: boolean) => view.rerender(ui(next)),
  };
}

const confirm = () => screen.getByRole('button', { name: 'Cancella' });
const cancel = () => screen.getByRole('button', { name: 'Annulla' });

describe('ConversationDeleteDialog', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    deleteThread.mockResolvedValue(undefined);
  });

  it('«Cancellare «Il faro e la stiva»?» e «La conversazione su Porto Ventoso sparisce, con tutte le risposte. Non si può annullare.»', () => {
    renderDialog();

    const window = screen.getByRole('dialog', { name: 'Cancellare «Il faro e la stiva»?' });
    expect(window).toHaveAccessibleDescription(
      'La conversazione su Porto Ventoso sparisce, con tutte le risposte. Non si può annullare.'
    );
  });

  it('chiusa non c’è niente nel DOM', () => {
    renderDialog(false);

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('il fuoco parte da «Annulla», la scelta che non perde niente', () => {
    renderDialog();

    expect(cancel()).toHaveFocus();
  });

  it('«Cancella» manda una DELETE, chiude, onDeleted', async () => {
    const { user, onOpenChange, onDeleted } = renderDialog();

    await user.click(confirm());

    await waitFor(() => expect(onDeleted).toHaveBeenCalledTimes(1));
    expect(deleteThread).toHaveBeenCalledTimes(1);
    expect(deleteThread).toHaveBeenCalledWith('t1');
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it('«Annulla» non manda niente', async () => {
    const { user, onOpenChange, onDeleted } = renderDialog();

    await user.click(cancel());

    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(deleteThread).not.toHaveBeenCalled();
    expect(onDeleted).not.toHaveBeenCalled();
  });

  it('Esc chiude senza cancellare', async () => {
    const { user, onOpenChange } = renderDialog();

    await user.keyboard('{Escape}');

    expect(onOpenChange).toHaveBeenCalledWith(false);
    expect(deleteThread).not.toHaveBeenCalled();
  });

  it('durante la richiesta i due pulsanti sono spenti, Esc non chiude e una seconda DELETE non parte', async () => {
    let finish: () => void = () => undefined;
    deleteThread.mockReturnValue(
      new Promise<void>(resolve => {
        finish = resolve;
      })
    );
    const { user, onOpenChange, onDeleted } = renderDialog();

    await user.click(confirm());

    await waitFor(() => expect(confirm()).toBeDisabled());
    expect(cancel()).toBeDisabled();
    await user.keyboard('{Escape}');
    await user.click(confirm());
    expect(onOpenChange).not.toHaveBeenCalled();
    expect(deleteThread).toHaveBeenCalledTimes(1);

    finish();
    await waitFor(() => expect(onDeleted).toHaveBeenCalledTimes(1));
    expect(onOpenChange).toHaveBeenCalledWith(false);
  });

  it('errore: role=alert «Non è stato possibile cancellare la conversazione. Riprova.», resta aperto', async () => {
    deleteThread.mockRejectedValueOnce(new Error('boom'));
    const { user, onOpenChange, onDeleted } = renderDialog();

    await user.click(confirm());

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Non è stato possibile cancellare la conversazione. Riprova.'
    );
    expect(
      screen.getByRole('dialog', { name: 'Cancellare «Il faro e la stiva»?' })
    ).toBeInTheDocument();
    expect(onOpenChange).not.toHaveBeenCalled();
    expect(onDeleted).not.toHaveBeenCalled();
    // Si può riprovare, il fuoco torna alla scelta che non perde niente, e l'avviso se ne va.
    expect(confirm()).toBeEnabled();
    await waitFor(() => expect(cancel()).toHaveFocus());
    await user.click(confirm());
    await waitFor(() => expect(onDeleted).toHaveBeenCalledTimes(1));
    expect(deleteThread).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('riaperta riparte senza l’avviso della volta prima', async () => {
    deleteThread.mockRejectedValueOnce(new Error('boom'));
    const { user, rerender } = renderDialog();

    await user.click(confirm());
    await screen.findByRole('alert');

    rerender(false);
    rerender(true);

    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(confirm()).toBeEnabled();
  });
});
