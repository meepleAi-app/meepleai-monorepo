/**
 * MePage — la pagina «Tu» (`/me`), #5464 tappa 4.
 *
 * Sul telefono «Tu» è la terza scheda in basso e prende il posto del menu ☰: qui trova le sue conversazioni,
 * le partite, i giocatori, le notifiche, le impostazioni, le voci rare sotto «Altro», il tema e «Esci».
 * Stato 04 del mockup `page-library-home-and-nav.html`.
 */

import type { ReactNode } from 'react';

import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'jest-axe';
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

let mockUser: { displayName?: string | null; email: string; role: string } | null = null;
vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => ({ data: mockUser, isLoading: false }),
}));

const mockLogoutAction = vi.fn();
vi.mock('@/actions/auth', () => ({
  logoutAction: () => mockLogoutAction(),
}));

import { MePage } from '@/components/features/me/MePage';
import { SHOWN_BY_MOBILE_TOP_BAR } from '@/components/layout/AppNav/MobileTopBar';
import { ME_DAILY_LINKS, ME_MORE_LINKS } from '@/config/navigation';
import { useNotificationStore } from '@/stores/notification/store';
import { ItalianIntl } from '@/test-utils/intl-wrapper';

// The real next-themes provider, so the toggle can be observed on <html> instead of on a spy.
function Providers({ children }: { children: ReactNode }) {
  return (
    <ThemeProvider attribute="class" defaultTheme="light" enableSystem={false}>
      <ItalianIntl>{children}</ItalianIntl>
    </ThemeProvider>
  );
}

function renderPage() {
  return render(<MePage />, { wrapper: Providers });
}

const linkByTestId = (id: string) => screen.getByTestId(`nav-me-${id}`);

describe('MePage — la pagina «Tu» (#5464)', () => {
  beforeEach(() => {
    mockPush.mockReset();
    mockLogoutAction.mockReset();
    mockLogoutAction.mockResolvedValue({ success: true });
    mockUser = { displayName: 'Luca Rinaldi', email: 'luca@example.com', role: 'user' };
    useNotificationStore.setState({ unreadCount: 0 });
    window.localStorage.removeItem('theme');
    document.documentElement.className = '';
  });

  describe('la struttura', () => {
    it('ha un solo h1 «Tu» e «Altro» come h2', () => {
      renderPage();

      expect(screen.getAllByRole('heading', { level: 1 }).map(h => h.textContent)).toEqual(['Tu']);
      expect(screen.getAllByRole('heading', { level: 2 }).map(h => h.textContent)).toEqual([
        'Altro',
      ]);
    });

    it("sul telefono l'h1 «Tu» è fuori vista, perché la barra in alto dice già «Tu» (#5487)", () => {
      renderPage();

      expect(screen.getByRole('heading', { level: 1, name: 'Tu' })).toHaveClass(
        SHOWN_BY_MOBILE_TOP_BAR
      );
    });

    it('mette in ordine: intestazione, voci di tutti i giorni, «Altro», tema, «Esci»', () => {
      renderPage();

      const nodes = [
        screen.getByRole('heading', { level: 1 }),
        screen.getByTestId('me-profile-link'),
        linkByTestId('chat'),
        linkByTestId('settings'),
        screen.getByRole('heading', { level: 2 }),
        linkByTestId('catalog'),
        linkByTestId('toolkit'),
        screen.getByText('Tema'),
        screen.getByRole('button', { name: 'Esci' }),
      ];

      for (let i = 1; i < nodes.length; i += 1) {
        // DOCUMENT_POSITION_FOLLOWING: nodes[i] comes after nodes[i - 1] in the document.
        expect(
          nodes[i - 1].compareDocumentPosition(nodes[i]) & Node.DOCUMENT_POSITION_FOLLOWING
        ).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
      }
    });

    it('su desktop ha due colonne da lg in su', () => {
      renderPage();

      expect(screen.getByTestId('me-columns')).toHaveClass('lg:grid-cols-2');
    });

    it('su desktop le voci di tutti i giorni stanno a sinistra e «Altro» a destra', () => {
      renderPage();

      expect(screen.getByTestId('me-daily')).toHaveClass('lg:col-start-1');
      expect(screen.getByTestId('me-more')).toHaveClass('lg:col-start-2');
    });

    it('su desktop tema e «Esci» stanno a sinistra, nella riga sotto le voci e «Altro»', () => {
      renderPage();

      expect(screen.getByTestId('me-account')).toHaveClass('lg:col-start-1', 'lg:row-start-2');
      expect(screen.getByTestId('me-daily')).toHaveClass('lg:row-start-1');
      expect(screen.getByTestId('me-more')).toHaveClass('lg:row-start-1');
    });

    // WCAG 2.4.3: il focus segue il DOM, non la griglia. Se la posizione sulla griglia di un elemento non cresce
    // con la sua posizione nel DOM (per righe, poi per colonne), chi tabula salta avanti e indietro.
    it('su desktop l’ordine sulla griglia (per righe) è quello del DOM: l’ordine del focus è quello della lettura', () => {
      renderPage();

      const placement = (el: HTMLElement) => {
        const classes = Array.from(el.classList);
        const start = (axis: 'row' | 'col') => {
          const match = classes.find(c => new RegExp(`^lg:${axis}-start-\\d+$`).test(c));
          return match ? Number(match.split('-').at(-1)) : Number.NaN;
        };
        return { row: start('row'), col: start('col'), classes };
      };

      // The direct children of the grid, in DOM order.
      const children = Array.from(screen.getByTestId('me-columns').children) as HTMLElement[];
      expect(children.map(child => child.getAttribute('data-testid'))).toEqual([
        'me-daily',
        'me-more',
        'me-account',
      ]);

      const cells = children.map(placement);
      for (const cell of cells) {
        expect(Number.isInteger(cell.row) && Number.isInteger(cell.col)).toBe(true);
        // Nothing that moves an element out of its DOM position, or makes it cover two rows or columns.
        expect(cell.classes.filter(c => /(^|:)(order-|row-span-|col-span-)/.test(c))).toEqual([]);
      }
      // The grid has no `grid-rows-*`, `grid-flow-*`: the rows are the implicit ones, in reading order.
      expect(
        Array.from(screen.getByTestId('me-columns').classList).filter(c =>
          /(^|:)grid-(rows|flow)-/.test(c)
        )
      ).toEqual([]);

      const rowMajor = [...cells].sort((a, b) => a.row - b.row || a.col - b.col);
      expect(rowMajor).toEqual(cells);
    });
  });

  describe("l'intestazione", () => {
    it('porta a /profile e mostra iniziali, nome ed email', () => {
      renderPage();

      const header = screen.getByTestId('me-profile-link');
      expect(header.tagName).toBe('A');
      expect(header.getAttribute('href')).toBe('/profile');
      expect(header.textContent).toContain('Luca Rinaldi');
      expect(header.textContent).toContain('luca@example.com');
      expect(within(header).getByText('LR')).toBeDefined();
    });

    it("senza nome, usa l'email per le iniziali e per il nome", () => {
      mockUser = { displayName: null, email: 'giulia@example.com', role: 'user' };
      renderPage();

      const header = screen.getByTestId('me-profile-link');
      expect(within(header).getByText('G')).toBeDefined();
      expect(within(header).getAllByText('giulia@example.com')).toHaveLength(2);
    });

    it('tronca nome ed email lunghi invece di uscire dalla pagina', () => {
      mockUser = {
        displayName: 'Luca con un nome davvero molto lungo che non ci sta',
        email: 'un.indirizzo.email.davvero.molto.lungo@un-dominio-lunghissimo.example.com',
        role: 'user',
      };
      renderPage();

      const header = screen.getByTestId('me-profile-link');
      expect(header).toHaveClass('min-w-0');
      for (const text of [mockUser.displayName as string, mockUser.email]) {
        expect(within(header).getByText(text)).toHaveClass('truncate');
      }
    });

    it("senza un utente non mostra l'intestazione, ma la pagina c'è", () => {
      mockUser = null;
      renderPage();

      expect(screen.queryByTestId('me-profile-link')).toBeNull();
      expect(screen.getByRole('heading', { level: 1 }).textContent).toBe('Tu');
    });
  });

  describe('le voci di tutti i giorni', () => {
    it('sono i link di ME_DAILY_LINKS, con i loro href, nell’ordine', () => {
      renderPage();

      const daily = within(screen.getByTestId('me-daily')).getAllByRole('link');
      expect(daily.map(link => link.textContent)).toEqual([
        'Le tue conversazioni',
        'Partite',
        'Giocatori',
        'Notifiche',
        'Impostazioni',
      ]);
      expect(daily.map(link => link.getAttribute('href'))).toEqual([
        '/chat',
        '/sessions',
        '/players',
        '/notifications',
        '/settings',
      ]);
      expect(daily.map(link => link.getAttribute('data-testid'))).toEqual(
        ME_DAILY_LINKS.map(link => link.testId)
      );
    });

    it('senza notifiche non lette, «Notifiche» non ha numero né aria-label', () => {
      renderPage();

      const link = linkByTestId('notifications');
      expect(link.getAttribute('aria-label')).toBeNull();
      expect(screen.queryByTestId('me-unread-count')).toBeNull();
      expect(screen.getByRole('link', { name: 'Notifiche' })).toBe(link);
    });

    it('con 2 notifiche non lette, il link si chiama «Notifiche, 2 nuove» e mostra 2', () => {
      useNotificationStore.setState({ unreadCount: 2 });
      renderPage();

      const link = screen.getByRole('link', { name: 'Notifiche, 2 nuove' });
      expect(link).toBe(linkByTestId('notifications'));
      expect(within(link).getByTestId('me-unread-count').textContent).toBe('2');
    });

    it('con 1 notifica non letta, il link dice «1 nuova» (singolare)', () => {
      useNotificationStore.setState({ unreadCount: 1 });
      renderPage();

      expect(screen.getByRole('link', { name: 'Notifiche, 1 nuova' })).toBe(
        linkByTestId('notifications')
      );
    });

    it('oltre 9 non lette, il numero visibile diventa 9+ e il nome dice il numero vero', () => {
      useNotificationStore.setState({ unreadCount: 12 });
      renderPage();

      const link = screen.getByRole('link', { name: 'Notifiche, 12 nuove' });
      expect(within(link).getByTestId('me-unread-count').textContent).toBe('9+');
    });

    it('il numero sta solo sulle notifiche', () => {
      useNotificationStore.setState({ unreadCount: 3 });
      renderPage();

      expect(screen.getAllByTestId('me-unread-count')).toHaveLength(1);
    });
  });

  describe('«Altro» e i ruoli', () => {
    it('un utente vede le voci rare, ma non l’editor né l’amministrazione', () => {
      renderPage();

      const more = within(screen.getByTestId('me-more')).getAllByRole('link');
      expect(more.map(link => link.textContent)).toEqual([
        'Catalogo',
        'Storico partite',
        'Wishlist',
        'Librogame',
        'Toolkit',
      ]);
      expect(more.map(link => link.getAttribute('href'))).toEqual([
        '/games',
        '/play-records',
        '/library/wishlist',
        '/gamebook',
        '/toolkit',
      ]);
      expect(screen.queryByText('Editor delle regole')).toBeNull();
      expect(screen.queryByText('Amministrazione')).toBeNull();
    });

    it('un admin vede «Editor delle regole» e «Amministrazione», in fondo a «Altro»', () => {
      mockUser = { displayName: 'Ada', email: 'ada@example.com', role: 'admin' };
      renderPage();

      const more = within(screen.getByTestId('me-more')).getAllByRole('link');
      expect(more.map(link => link.textContent).slice(-2)).toEqual([
        'Editor delle regole',
        'Amministrazione',
      ]);
      expect(linkByTestId('editor').getAttribute('href')).toBe('/editor');
      expect(linkByTestId('admin').getAttribute('href')).toBe('/admin/overview');
      expect(more).toHaveLength(ME_MORE_LINKS.length);
    });

    it('un editor vede l’editor delle regole, ma non l’amministrazione', () => {
      mockUser = { displayName: 'Ed', email: 'ed@example.com', role: 'Editor' };
      renderPage();

      expect(screen.getByText('Editor delle regole')).toBeDefined();
      expect(screen.queryByText('Amministrazione')).toBeNull();
    });
  });

  describe('il tema e «Esci»', () => {
    it('la riga «Tema» ha un pulsante che cambia il tema', async () => {
      const user = userEvent.setup();
      renderPage();

      const toggle = await screen.findByRole('button', { name: 'Attiva tema scuro' });
      expect(document.documentElement.classList.contains('dark')).toBe(false);

      await user.click(toggle);

      await waitFor(() => expect(document.documentElement.classList.contains('dark')).toBe(true));
      expect(screen.getByRole('button', { name: 'Attiva tema chiaro' })).toBeDefined();
    });

    it('«Esci» è rosso: ha il colore di pericolo e nessun altro colore del testo', () => {
      renderPage();

      const classes = Array.from(screen.getByRole('button', { name: 'Esci' }).classList);
      expect(classes).toContain('text-destructive-text');
      // Due classi di colore sullo stesso elemento: vince quella che sta dopo nel CSS compilato, non nella stringa.
      expect(classes).not.toContain('text-foreground');
      expect(classes.filter(c => /^text-(foreground|muted-foreground|primary)/.test(c))).toEqual(
        []
      );
    });

    it('la riga «Tema» mostra il tema di adesso, «Chiaro», e il pulsante offre «scuro»', async () => {
      renderPage();

      const value = await screen.findByTestId('me-theme-value');
      expect(value.textContent).toBe('Chiaro');
      expect(within(screen.getByTestId('me-account')).getByText('Tema')).toBeDefined();
      expect(screen.getByRole('button', { name: 'Attiva tema scuro' })).toBeDefined();
    });

    it('la riga «Tema» mostra «Scuro» quando il tema è scuro, e il pulsante offre «chiaro»', async () => {
      window.localStorage.setItem('theme', 'dark');
      renderPage();

      await waitFor(() => expect(screen.getByTestId('me-theme-value').textContent).toBe('Scuro'));
      expect(screen.getByRole('button', { name: 'Attiva tema chiaro' })).toBeDefined();
    });

    it('un clic sul pulsante cambia il valore mostrato, da «Chiaro» a «Scuro»', async () => {
      const user = userEvent.setup();
      renderPage();

      await user.click(await screen.findByRole('button', { name: 'Attiva tema scuro' }));

      await waitFor(() => expect(screen.getByTestId('me-theme-value').textContent).toBe('Scuro'));
    });

    it('la riga «Tema» ha un solo elemento interattivo', () => {
      renderPage();

      const row = within(screen.getByTestId('me-account')).getByText('Tema').closest('li');
      expect(row).not.toBeNull();
      expect(within(row as HTMLElement).getAllByRole('button')).toHaveLength(1);
      expect(within(row as HTMLElement).queryAllByRole('link')).toHaveLength(0);
    });

    it('«Esci» chiama logoutAction e poi manda a /login', async () => {
      const user = userEvent.setup();
      renderPage();

      await user.click(screen.getByRole('button', { name: 'Esci' }));

      await waitFor(() => expect(mockPush).toHaveBeenCalledWith('/login'));
      expect(mockLogoutAction).toHaveBeenCalledTimes(1);
      // logoutAction ran before the navigation.
      expect(mockLogoutAction.mock.invocationCallOrder[0]).toBeLessThan(
        mockPush.mock.invocationCallOrder[0]
      );
    });

    it('se il logout non riesce, non manda a /login', async () => {
      mockLogoutAction.mockResolvedValue({ success: false });
      const user = userEvent.setup();
      renderPage();

      await user.click(screen.getByRole('button', { name: 'Esci' }));

      await waitFor(() => expect(mockLogoutAction).toHaveBeenCalledTimes(1));
      expect(mockPush).not.toHaveBeenCalled();
    });

    it('mentre il logout è in corso il pulsante è disabilitato e dice «Disconnessione…»', async () => {
      let finish: (value: { success: boolean }) => void = () => {};
      mockLogoutAction.mockReturnValue(
        new Promise(resolve => {
          finish = resolve;
        })
      );
      const user = userEvent.setup();
      renderPage();

      await user.click(screen.getByRole('button', { name: 'Esci' }));

      const pending = await screen.findByRole('button', { name: 'Disconnessione…' });
      expect(pending).toBeDisabled();

      finish({ success: false });
      await waitFor(() => expect(screen.getByRole('button', { name: 'Esci' })).toBeEnabled());
    });
  });

  describe('accessibilità', () => {
    it('nessun link o pulsante ne contiene un altro', () => {
      useNotificationStore.setState({ unreadCount: 2 });
      renderPage();

      for (const interactive of screen.getAllByRole('link').concat(screen.getAllByRole('button'))) {
        expect(interactive.querySelector('a, button')).toBeNull();
      }
    });

    it('non ha violazioni axe, con notifiche non lette e un admin', async () => {
      useNotificationStore.setState({ unreadCount: 2 });
      mockUser = { displayName: 'Ada', email: 'ada@example.com', role: 'admin' };
      const { container } = renderPage();

      expect(await axe(container)).toHaveNoViolations();
    });
  });
});
