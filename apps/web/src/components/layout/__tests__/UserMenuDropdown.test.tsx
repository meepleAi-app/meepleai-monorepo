/**
 * UserMenuDropdown — the avatar menu of the desktop top bar and the public header (#5464, stage 4).
 *
 * Order: a header with name and email (→ /profile), ME_DAILY_LINKS, the theme, «Esci». Editor and Admin
 * are not here any more: they live under «Altro» in the top bar.
 */

import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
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

async function openMenu(variant: 'icon' | 'pill' = 'pill') {
  const user = userEvent.setup();
  render(<UserMenuDropdown variant={variant} />, { wrapper: ItalianIntl });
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

    const items = within(menu).getAllByRole('menuitem');
    // header, the five daily links, «Esci» — the theme is a toggle, not a menu item.
    expect(items.slice(1, -1).map(item => item.textContent)).toEqual([
      'Le tue conversazioni',
      'Partite',
      'Giocatori',
      'Notifiche',
      'Impostazioni',
    ]);
    expect(items.at(-1)?.textContent).toBe('Esci');

    const settings = items[items.length - 2];
    const theme = within(menu).getByTestId('theme-menu-item');
    const logout = items[items.length - 1];
    expect(settings.compareDocumentPosition(theme) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(theme.compareDocumentPosition(logout) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(within(theme).getByText('Tema')).toBeDefined();
  });

  it('le voci di ogni giorno vengono da ME_DAILY_LINKS, con i loro href', async () => {
    const { menu } = await openMenu();

    const items = within(menu).getAllByRole('menuitem');
    expect(items.slice(1, -1).map(item => item.getAttribute('href'))).toEqual(
      ME_DAILY_LINKS.map(link => link.href)
    );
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
    render(<UserMenuDropdown />, { wrapper: ItalianIntl });
    expect(screen.getByRole('link', { name: 'Accedi' }).getAttribute('href')).toBe('/login');
  });
});
