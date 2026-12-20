import { render, screen, fireEvent, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, it, expect, vi } from 'vitest';

vi.mock('next/link', () => ({
  default: ({ children, href, ...props }: any) => (
    <a href={href} {...props}>
      {children}
    </a>
  ),
}));

let mockPathname = '/library';
vi.mock('next/navigation', () => ({
  usePathname: () => mockPathname,
}));

let mockRole = 'user';
vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => ({
    data: { displayName: 'Aaron', email: 'aaron@test.com', role: mockRole },
  }),
}));

vi.mock('@/components/layout/UserMenuDropdown', () => ({
  UserMenuDropdown: ({ variant }: { variant?: string }) => (
    <div data-testid="user-menu" data-variant={variant}>
      Avatar
    </div>
  ),
}));

import { AppTopBar } from '@/components/layout/AppNav/AppTopBar';
import { PRIMARY_SECTIONS } from '@/config/navigation';
import { ItalianIntl } from '@/test-utils/intl-wrapper';

function renderBar(props: React.ComponentProps<typeof AppTopBar> = {}) {
  return render(<AppTopBar {...props} />, { wrapper: ItalianIntl });
}

/** Opens «Altro» with the real dropdown primitive and returns the menu. */
async function openAltro() {
  const user = userEvent.setup();
  await user.click(screen.getByTestId('app-top-bar-overflow'));
  return screen.getByRole('menu');
}

describe('AppTopBar — le tre sezioni (#5464)', () => {
  beforeEach(() => {
    mockPathname = '/library';
    mockRole = 'user';
  });

  it('il logo porta a /library', () => {
    renderBar();
    const logo = screen.getByRole('link', { name: /meepleai/i });
    expect(logo.getAttribute('href')).toBe('/library');
  });

  it('mostra i link Giochi, Serate e Tu con gli href delle sezioni, in ordine', () => {
    renderBar();
    const nav = screen.getByRole('navigation', { name: 'Navigazione principale' });
    const links = within(nav).getAllByRole('link');

    expect(links.map(link => link.textContent)).toEqual(['Giochi', 'Serate', 'Tu']);
    expect(links.map(link => link.getAttribute('href'))).toEqual([
      '/library',
      '/game-nights',
      '/me',
    ]);
    expect(links.map(link => link.getAttribute('data-testid'))).toEqual(
      PRIMARY_SECTIONS.map(section => section.testId)
    );
  });

  it('non mostra più le cinque voci di prima', () => {
    renderBar();
    for (const gone of ['Dashboard', 'Libreria', 'Games', 'Sessioni']) {
      expect(screen.queryByRole('link', { name: gone })).toBeNull();
    }
  });

  it.each([
    ['/library', 'Giochi'],
    ['/library/wishlist', 'Giochi'],
    ['/game-nights/n1', 'Serate'],
    ['/me', 'Tu'],
    ['/chat', 'Tu'],
  ])('su %s segna «%s» con aria-current="page", e nessun\'altra', (pathname, label) => {
    mockPathname = pathname;
    renderBar();

    const nav = screen.getByRole('navigation', { name: 'Navigazione principale' });
    const current = within(nav)
      .getAllByRole('link')
      .filter(link => link.getAttribute('aria-current') === 'page');
    expect(current.map(link => link.textContent)).toEqual([label]);
  });

  it('su una rotta senza sezione nessun link è corrente', () => {
    mockPathname = '/notfound-section';
    renderBar();
    const nav = screen.getByRole('navigation', { name: 'Navigazione principale' });
    expect(
      within(nav)
        .getAllByRole('link')
        .filter(l => l.hasAttribute('aria-current'))
    ).toEqual([]);
  });

  it('«Altro» aperto mostra i collegamenti meno frequenti di un utente, con il loro href', async () => {
    renderBar();
    const menu = await openAltro();

    const items = within(menu).getAllByRole('menuitem');
    expect(items.map(item => item.textContent)).toEqual([
      'Catalogo',
      'Storico partite',
      'Wishlist',
      'Librogame',
      'Toolkit',
    ]);
    expect(items.map(item => item.getAttribute('href'))).toEqual([
      '/games',
      '/play-records',
      '/library/wishlist',
      '/gamebook',
      '/toolkit',
    ]);
    expect(within(menu).queryByText('Editor delle regole')).toBeNull();
    expect(within(menu).queryByText('Amministrazione')).toBeNull();
  });

  it('«Altro» mostra anche «Editor delle regole» a un editor, ma non «Amministrazione»', async () => {
    mockRole = 'editor';
    renderBar();
    const menu = await openAltro();

    expect(within(menu).getByText('Editor delle regole')).toBeDefined();
    expect(within(menu).queryByText('Amministrazione')).toBeNull();
  });

  it('«Altro» mostra «Editor delle regole» e «Amministrazione» a un admin', async () => {
    mockRole = 'admin';
    renderBar();
    const menu = await openAltro();

    expect(within(menu).getByText('Editor delle regole').closest('a')?.getAttribute('href')).toBe(
      '/editor'
    );
    expect(within(menu).getByText('Amministrazione').closest('a')?.getAttribute('href')).toBe(
      '/admin/overview'
    );
  });

  it("l'etichetta del pulsante «Altro» viene dal catalogo, non dal codice", () => {
    renderBar();
    expect(screen.getByTestId('app-top-bar-overflow').textContent).toBe('Altro');
  });

  it('non mostra più la pillola della partita in corso', () => {
    renderBar();
    expect(screen.queryByTestId('live-session-pill')).toBeNull();
  });

  it("mostra il menu dell'avatar come pillola", () => {
    renderBar();
    const menu = screen.getByTestId('user-menu');
    expect(menu).toBeDefined();
    expect(menu.getAttribute('data-variant')).toBe('pill');
  });

  describe('adminMode', () => {
    it('il logo porta a /library, e il badge Admin è visibile', () => {
      renderBar({ adminMode: true });
      expect(screen.getByRole('link', { name: /meepleai/i }).getAttribute('href')).toBe('/library');
      expect(screen.getByText('Admin')).toBeDefined();
    });

    it('non mostra le sezioni né «Altro»', () => {
      renderBar({ adminMode: true });
      expect(screen.queryByTestId('nav-section-games')).toBeNull();
      expect(screen.queryByText('Giochi')).toBeNull();
      expect(screen.queryByTestId('app-top-bar-overflow')).toBeNull();
    });

    it('mostra il pulsante del menu che chiama onMenuClick', () => {
      const onMenuClick = vi.fn();
      renderBar({ adminMode: true, onMenuClick });
      fireEvent.click(screen.getByRole('button', { name: /menu/i }));
      expect(onMenuClick).toHaveBeenCalledTimes(1);
    });
  });
});
