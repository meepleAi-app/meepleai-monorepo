/**
 * @vitest-environment jsdom
 *
 * ThreadMenu — il menu «⋯» della testata della chat (#5367, tappa 3 di #5297, compito C17, D14). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (state-03-thread-controls: «Nuova conversazione», «Rinomina»,
 * «Cancella», una riga, «Tutte le conversazioni»; state-06-rules-not-ready: senza regole pronte il menu «⋯» resta, con
 * la sola «Tutte le conversazioni»).
 *
 * Il menu non apre finestre: chiama i gestori che gli si danno. Le finestre di rinomina e di cancellazione sono di
 * `features/conversations`, e le monta la pagina.
 */

import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import { ThreadMenu, type ThreadMenuActions } from '../ThreadMenu';

type Handlers = Pick<ThreadMenuActions, 'onNew' | 'onRename' | 'onDelete'>;

function renderMenu(state: Partial<ThreadMenuActions> | null = {}) {
  const handlers: Handlers = { onNew: vi.fn(), onRename: vi.fn(), onDelete: vi.fn() };
  render(
    <ThreadMenu
      actions={
        state === null ? null : { ...handlers, canEditThread: true, disabled: false, ...state }
      }
    />
  );
  return { handlers, user: userEvent.setup() };
}

/** Le utility `text-*` che non sono un colore: dimensioni, allineamento, a capo. */
const TEXT_NOT_COLOUR =
  /^text-(?:xs|sm|base|lg|[2-9]?xl|\[\d[^\]]*\]|left|center|right|start|end|justify|ellipsis|clip|wrap|nowrap|balance|pretty)$/;

/** Le classi di un elemento che danno un colore al testo, varianti comprese (`lg:text-…`, `dark:text-…`). */
function textColourClasses(el: Element): string[] {
  return [...el.classList].filter(c => {
    const utility = c.split(':').pop() ?? c;
    return utility.startsWith('text-') && !TEXT_NOT_COLOUR.test(utility);
  });
}

async function openMenu(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('button', { name: 'Menu della conversazione' }));
  return screen.findByRole('menu');
}

describe('ThreadMenu', () => {
  it('«Menu della conversazione» apre le quattro voci, in quest’ordine', async () => {
    const { user } = renderMenu();
    const menu = await openMenu(user);

    expect(
      within(menu)
        .getAllByRole('menuitem')
        .map(item => item.textContent?.trim())
    ).toEqual(['＋Nuova conversazione', '✎Rinomina', '🗑Cancella', '☰Tutte le conversazioni']);
    // Le icone sono un segno: il nome di ogni voce è solo il suo testo.
    for (const name of ['Nuova conversazione', 'Rinomina', 'Cancella', 'Tutte le conversazioni']) {
      expect(within(menu).getByRole('menuitem', { name })).toBeInTheDocument();
    }
  });

  it('«Tutte le conversazioni» porta a /chat', async () => {
    const { user } = renderMenu();
    await openMenu(user);
    expect(screen.getByRole('menuitem', { name: 'Tutte le conversazioni' })).toHaveAttribute(
      'href',
      '/chat'
    );
  });

  it.each([
    ['Nuova conversazione', 'onNew'],
    ['Rinomina', 'onRename'],
    ['Cancella', 'onDelete'],
  ] as const)('«%s» chiama %s, e nessun altro gestore', async (name, handler) => {
    const { handlers, user } = renderMenu();
    await openMenu(user);

    await user.click(screen.getByRole('menuitem', { name }));

    expect(handlers[handler]).toHaveBeenCalledOnce();
    for (const other of Object.values(handlers).filter(fn => fn !== handlers[handler])) {
      expect(other).not.toHaveBeenCalled();
    }
    // Scelta una voce, il menu si chiude.
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });

  it('senza thread salvato Rinomina e Cancella sono spenti, Nuova conversazione no', async () => {
    const { handlers, user } = renderMenu({ canEditThread: false });
    await openMenu(user);

    const rename = screen.getByRole('menuitem', { name: 'Rinomina' });
    const remove = screen.getByRole('menuitem', { name: 'Cancella' });
    expect(rename).toHaveAttribute('aria-disabled', 'true');
    expect(remove).toHaveAttribute('aria-disabled', 'true');
    expect(screen.getByRole('menuitem', { name: 'Nuova conversazione' })).not.toHaveAttribute(
      'aria-disabled'
    );
    expect(screen.getByRole('menuitem', { name: 'Tutte le conversazioni' })).not.toHaveAttribute(
      'aria-disabled'
    );

    await user.click(rename);
    await user.click(remove);
    expect(handlers.onRename).not.toHaveBeenCalled();
    expect(handlers.onDelete).not.toHaveBeenCalled();
  });

  it('con disabled è spento tutto tranne «Tutte le conversazioni»', async () => {
    const { handlers, user } = renderMenu({ disabled: true });
    await openMenu(user);

    for (const name of ['Nuova conversazione', 'Rinomina', 'Cancella']) {
      const item = screen.getByRole('menuitem', { name });
      expect(item, name).toHaveAttribute('aria-disabled', 'true');
      await user.click(item);
    }
    expect(handlers.onNew).not.toHaveBeenCalled();
    expect(handlers.onRename).not.toHaveBeenCalled();
    expect(handlers.onDelete).not.toHaveBeenCalled();

    const all = screen.getByRole('menuitem', { name: 'Tutte le conversazioni' });
    expect(all).not.toHaveAttribute('aria-disabled');
    expect(all).toHaveAttribute('href', '/chat');
  });

  it('con actions null resta solo «Tutte le conversazioni»', async () => {
    const { user } = renderMenu(null);
    const menu = await openMenu(user);

    const items = within(menu).getAllByRole('menuitem');
    expect(items).toHaveLength(1);
    expect(items[0]).toHaveAccessibleName('Tutte le conversazioni');
    expect(items[0]).toHaveAttribute('href', '/chat');
  });

  describe('i bersagli e i colori', () => {
    it('«⋯» è un bersaglio da 44 px, nel colore della testata che lo ospita', () => {
      renderMenu();
      const trigger = screen.getByRole('button', { name: 'Menu della conversazione' });
      expect(trigger).toHaveClass('h-11', 'w-11');
      // Sta sulla tinta del gioco: il colore del testo è quello ereditato dalla testata (`text-tint-fg`).
      expect(textColourClasses(trigger)).toEqual([]);
    });

    it('ogni voce è alta almeno 44 px', async () => {
      const { user } = renderMenu();
      await openMenu(user);
      for (const item of screen.getAllByRole('menuitem')) {
        expect(item, item.textContent ?? '').toHaveClass('min-h-11');
      }
    });
  });
});
