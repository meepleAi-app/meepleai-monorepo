/**
 * UserMenuDropdown — the avatar menu of the desktop top bar and the public header (#5464, stage 4).
 *
 * Order: a header with name and email (→ /profile), ME_DAILY_LINKS, the theme, «Esci». Editor and Admin
 * are not here any more: they live under «Altro» in the top bar.
 */

import type { ReactNode } from 'react';

import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ThemeProvider } from 'next-themes';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const mockPush = vi.fn();
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: mockPush }),
}));

vi.mock('next/link', () => ({
  default: ({ children, href, ...props }: any) => (
    <a href={href} {...props}>
      {children}
    </a>
  ),
}));

let mockUser: { displayName?: string; email: string; role: string } | null = null;
vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => ({ data: mockUser, isLoading: false }),
}));

const mockLogoutAction = vi.fn();
vi.mock('@/actions/auth', () => ({
  logoutAction: () => mockLogoutAction(),
}));

import { UserMenuDropdown } from '@/components/layout/UserMenuDropdown';
import { ME_DAILY_LINKS } from '@/config/navigation';
import { useNotificationStore } from '@/stores/notification/store';
import { ItalianIntl } from '@/test-utils/intl-wrapper';

// The real next-themes provider, so a toggle can be observed on <html> instead of on a spy.
function Providers({ children }: { children: ReactNode }) {
  return (
    <ThemeProvider attribute="class" defaultTheme="light" enableSystem={false}>
      <ItalianIntl>{children}</ItalianIntl>
    </ThemeProvider>
  );
}

async function openMenu(variant: 'icon' | 'pill' = 'pill') {
  const user = userEvent.setup();
  render(<UserMenuDropdown variant={variant} />, { wrapper: Providers });
  await user.click(screen.getByTestId('user-menu-trigger'));
  return { user, menu: await screen.findByRole('menu') };
}

describe('UserMenuDropdown — il menu dell’avatar (#5464)', () => {
  beforeEach(() => {
    mockPush.mockReset();
    mockLogoutAction.mockReset();
    mockLogoutAction.mockResolvedValue({ success: true });
    mockUser = { displayName: 'Aaron', email: 'aaron@test.com', role: 'user' };
    useNotificationStore.setState({ unreadCount: 0 });
    window.localStorage.removeItem('theme');
    document.documentElement.className = '';
  });

  it("apre con l'intestazione (nome ed email) che porta a /profile", async () => {
    const { menu } = await openMenu();

    const header = within(menu).getByTestId('profile-menu-item');
    expect(header.getAttribute('href')).toBe('/profile');
    expect(header.textContent).toContain('Aaron');
    expect(header.textContent).toContain('aaron@test.com');
    // The header is the first thing in the menu.
    expect(within(menu).getAllByRole('menuitem')[0]).toBe(header);
  });

  it('mostra le voci di ogni giorno, il tema ed «Esci», in quest’ordine', async () => {
    const { menu } = await openMenu();

    // header, the five daily links, the theme, «Esci»: all of them menu items, so the keyboard
    // reaches each one.
    const items = within(menu).getAllByRole('menuitem');
    expect(items).toHaveLength(8);
    expect(items.slice(1, -2).map(item => item.textContent)).toEqual([
      'Le tue conversazioni',
      'Partite',
      'Giocatori',
      'Notifiche',
      'Impostazioni',
    ]);
    expect(items.at(-2)).toBe(within(menu).getByTestId('theme-menu-item'));
    expect(within(items.at(-2) as HTMLElement).getByText('Tema')).toBeDefined();
    expect(items.at(-1)?.textContent).toBe('Esci');
  });

  it('le voci di ogni giorno vengono da ME_DAILY_LINKS, con i loro href', async () => {
    const { menu } = await openMenu();

    const items = within(menu).getAllByRole('menuitem');
    expect(items.slice(1, -2).map(item => item.getAttribute('href'))).toEqual(
      ME_DAILY_LINKS.map(link => link.href)
    );
  });

  it("l'intestazione tronca nome ed email lunghi invece di uscire dal menu", async () => {
    mockUser = {
      displayName: 'Aaron con un nome davvero molto lungo',
      email: 'un.indirizzo.email.davvero.molto.lungo@un-dominio-lunghissimo.example.com',
      role: 'user',
    };
    const { menu } = await openMenu();

    const header = within(menu).getByTestId('profile-menu-item');
    expect(header).toHaveClass('min-w-0');
    for (const text of [mockUser.displayName as string, mockUser.email]) {
      expect(within(header).getByText(text)).toHaveClass('truncate');
    }
  });

  it.each(['admin', 'superadmin', 'editor'])(
    'non ha le voci Admin ed Editor nemmeno per il ruolo %s',
    async role => {
      mockUser = { displayName: 'Aaron', email: 'aaron@test.com', role };
      const { menu } = await openMenu();

      expect(within(menu).queryByText(/admin/i)).toBeNull();
      expect(within(menu).queryByText(/editor/i)).toBeNull();
      expect(within(menu).queryByTestId('admin-panel-menu-item')).toBeNull();
      expect(within(menu).queryByTestId('editor-panel-menu-item')).toBeNull();
    }
  );

  it('mostra il numero delle non lette sulle notifiche, e 9+ oltre nove', async () => {
    useNotificationStore.setState({ unreadCount: 3 });
    const { menu, user } = await openMenu();
    expect(within(menu).getByTestId('notifications-menu-item').textContent).toBe('Notifiche3');

    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('menu')).toBeNull());

    useNotificationStore.setState({ unreadCount: 12 });
    await user.click(screen.getByTestId('user-menu-trigger'));
    expect((await screen.findByTestId('notifications-menu-item')).textContent).toBe('Notifiche9+');
  });

  // La riga «Tema» dice il tema di adesso, come /me (#5464, ruling 20), e il suo nome dice cosa fa un clic. Mostrava
  // invece il tema a cui passa, in italiano fisso: «Scuro» in un tema chiaro si legge come «il tema è scuro».
  describe('il valore della riga «Tema»', () => {
    const value = (menu: HTMLElement) => within(menu).getByTestId('theme-menu-value');

    it('con il tema chiaro dice «Chiaro», e il nome della voce offre «scuro»', async () => {
      const { menu } = await openMenu();

      expect(value(menu).textContent).toBe('Chiaro');
      expect(within(menu).getByTestId('theme-menu-item')).toHaveAttribute(
        'aria-label',
        'Attiva tema scuro'
      );
    });

    it('con il tema scuro dice «Scuro», e il nome della voce offre «chiaro»', async () => {
      window.localStorage.setItem('theme', 'dark');
      const { menu } = await openMenu();

      await waitFor(() => expect(value(menu).textContent).toBe('Scuro'));
      expect(within(menu).getByTestId('theme-menu-item')).toHaveAttribute(
        'aria-label',
        'Attiva tema chiaro'
      );
    });

    it('un clic cambia il tema e il valore lo segue, con il menu aperto', async () => {
      const { user, menu } = await openMenu();

      await user.click(within(menu).getByTestId('theme-menu-item'));

      await waitFor(() => expect(document.documentElement).toHaveClass('dark'));
      await waitFor(() => expect(value(menu).textContent).toBe('Scuro'));
      expect(screen.getByRole('menu')).toBeInTheDocument();
    });
  });

  describe('il tema, da tastiera', () => {
    async function openByKeyboard() {
      const user = userEvent.setup();
      render(<UserMenuDropdown variant="pill" />, { wrapper: Providers });
      screen.getByTestId('user-menu-trigger').focus();
      await user.keyboard('{ArrowDown}');
      const menu = await screen.findByRole('menu');
      return { user, menu, theme: within(menu).getByTestId('theme-menu-item') };
    }

    async function arrowDownTo(user: ReturnType<typeof userEvent.setup>, target: HTMLElement) {
      // One key per menu item at most: the menu has eight, so ten presses cover a full lap.
      for (let presses = 0; presses < 10 && document.activeElement !== target; presses++) {
        await user.keyboard('{ArrowDown}');
      }
    }

    it('è una voce del menu, e non contiene altri controlli', async () => {
      const { theme } = await openByKeyboard();

      expect(theme).toHaveAttribute('role', 'menuitem');
      expect(within(theme).queryByRole('button')).toBeNull();
    });

    it('le frecce lo raggiungono; Invio cambia il tema e il menu resta aperto', async () => {
      const { user, menu, theme } = await openByKeyboard();
      expect(document.documentElement).not.toHaveClass('dark');

      await arrowDownTo(user, theme);
      expect(theme).toHaveFocus();

      await user.keyboard('{Enter}');

      await waitFor(() => expect(document.documentElement).toHaveClass('dark'));
      expect(menu).toBeInTheDocument();
      expect(screen.getByRole('menu')).toBeInTheDocument();
      expect(theme).toHaveFocus();
    });

    it('Spazio lo cambia di nuovo, sempre a menu aperto', async () => {
      const { user, theme } = await openByKeyboard();
      await arrowDownTo(user, theme);

      await user.keyboard('{Enter}');
      await waitFor(() => expect(document.documentElement).toHaveClass('dark'));

      await user.keyboard(' ');
      await waitFor(() => expect(document.documentElement).not.toHaveClass('dark'));
      expect(screen.getByRole('menu')).toBeInTheDocument();
    });

    it('un clic lo cambia allo stesso modo, e il menu resta aperto', async () => {
      const { user, theme } = await openByKeyboard();

      await user.click(theme);

      await waitFor(() => expect(document.documentElement).toHaveClass('dark'));
      expect(screen.getByRole('menu')).toBeInTheDocument();
    });
  });

  it('«Esci» chiama logoutAction, e se riesce porta a /login', async () => {
    const { menu, user } = await openMenu();

    await user.click(within(menu).getByTestId('logout-menu-item'));

    await waitFor(() => expect(mockLogoutAction).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(mockPush).toHaveBeenCalledWith('/login'));
  });

  it('«Esci» non porta a /login se logoutAction non riesce', async () => {
    mockLogoutAction.mockResolvedValue({ success: false });
    const { menu, user } = await openMenu();

    await user.click(within(menu).getByTestId('logout-menu-item'));

    await waitFor(() => expect(mockLogoutAction).toHaveBeenCalledTimes(1));
    expect(mockPush).not.toHaveBeenCalled();
  });

  it('senza utente mostra il pulsante «Accedi»', () => {
    mockUser = null;
    render(<UserMenuDropdown />, { wrapper: Providers });
    expect(screen.getByRole('link', { name: 'Accedi' }).getAttribute('href')).toBe('/login');
  });
});
