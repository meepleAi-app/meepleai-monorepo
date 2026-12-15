/**
 * @vitest-environment jsdom
 *
 * ConversationDialogShell — la finestra che condividono «Rinomina la conversazione» e «Cancellare «…»?» (#5367, tappa 3
 * di #5297, compito C2).
 *
 * La finestra si apre da una voce di un menu, che con la finestra aperta non c'è più, e non da un `Dialog.Trigger`:
 * Radix, da sé, lascerebbe il fuoco sul `body`. Chiusa, il fuoco va dove dice chi la apre (`returnFocus`), di solito il
 * pulsante del menu. Qui la voce del menu è un pulsante che sparisce quando la finestra si apre.
 */

import { useRef, useState, type JSX } from 'react';

import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import { ConversationDialogShell } from '../ConversationDialogShell';

function Host(): JSX.Element {
  const [open, setOpen] = useState(false);
  const menuRef = useRef<HTMLButtonElement>(null);
  return (
    <>
      <button ref={menuRef} type="button">
        Menu della conversazione
      </button>
      {open ? null : (
        <button type="button" onClick={() => setOpen(true)}>
          Rinomina
        </button>
      )}
      <ConversationDialogShell
        open={open}
        onOpenChange={setOpen}
        locked={false}
        title="Rinomina la conversazione"
        description="Senza un titolo, vale la prima domanda."
        returnFocus={() => menuRef.current}
      >
        <button type="button" onClick={() => setOpen(false)}>
          Annulla
        </button>
      </ConversationDialogShell>
    </>
  );
}

const menuButton = () => screen.getByRole('button', { name: 'Menu della conversazione' });

describe('ConversationDialogShell — il fuoco alla chiusura', () => {
  it('chiusa con un pulsante, il fuoco torna dove dice chi l’ha aperta', async () => {
    const user = userEvent.setup();
    render(<Host />);

    await user.click(screen.getByRole('button', { name: 'Rinomina' }));
    await screen.findByRole('dialog', { name: 'Rinomina la conversazione' });
    await user.click(screen.getByRole('button', { name: 'Annulla' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(menuButton()).toHaveFocus());
  });

  it('chiusa con Esc, lo stesso', async () => {
    const user = userEvent.setup();
    render(<Host />);

    await user.click(screen.getByRole('button', { name: 'Rinomina' }));
    await screen.findByRole('dialog', { name: 'Rinomina la conversazione' });
    await user.keyboard('{Escape}');

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(menuButton()).toHaveFocus());
  });
});
