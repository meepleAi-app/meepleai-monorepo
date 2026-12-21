import { render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, it, expect, vi } from 'vitest';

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

import { MobileBottomBar, isImmersiveRoute } from '@/components/layout/AppNav/MobileBottomBar';
import { PRIMARY_SECTIONS } from '@/config/navigation';
import { useLiveSessionStore } from '@/lib/stores/live-session-store';
import { ItalianIntl } from '@/test-utils/intl-wrapper';

function renderBar() {
  return render(<MobileBottomBar />, { wrapper: ItalianIntl });
}

describe('MobileBottomBar — le tre sezioni (#5464)', () => {
  beforeEach(() => {
    mockPathname = '/library';
  });

  it('mostra tre link — Giochi, Serate e Tu — con gli href delle sezioni, in ordine', () => {
    renderBar();
    const links = within(screen.getByTestId('mobile-bottom-bar')).getAllByRole('link');

    expect(links.map(link => link.textContent)).toEqual(['Giochi', 'Serate', 'Tu']);
    expect(links.map(link => link.getAttribute('href'))).toEqual(
      PRIMARY_SECTIONS.map(section => section.href)
    );
    expect(links.map(link => link.getAttribute('href'))).toEqual([
      '/library',
      '/game-nights',
      '/me',
    ]);
  });

  it('non mostra più le cinque schede di prima', () => {
    renderBar();
    for (const gone of ['Home', 'Libreria', 'Games', 'Chat', 'Profilo', 'Live']) {
      expect(screen.queryByText(gone)).toBeNull();
    }
  });

  it.each([
    ['/library', 'Giochi'],
    ['/library/g1', 'Giochi'],
    ['/game-nights/n1', 'Serate'],
    ['/me', 'Tu'],
    ['/chat', 'Tu'],
  ])('su %s segna «%s» con aria-current="page", e nessun\'altra', (pathname, label) => {
    mockPathname = pathname;
    renderBar();

    const current = screen
      .getAllByRole('link')
      .filter(link => link.getAttribute('aria-current') === 'page');
    expect(current.map(link => link.textContent)).toEqual([label]);
  });

  it('su una rotta senza sezione (/admin) nessuna scheda è corrente', () => {
    mockPathname = '/admin/overview';
    renderBar();
    expect(screen.getAllByRole('link').filter(l => l.hasAttribute('aria-current'))).toHaveLength(0);
  });

  it('ogni scheda ha un testid proprio col prefisso bottom-tab-', () => {
    renderBar();
    expect(screen.getByTestId('bottom-tab-games')).toHaveTextContent('Giochi');
    expect(screen.getByTestId('bottom-tab-nights')).toHaveTextContent('Serate');
    expect(screen.getByTestId('bottom-tab-me')).toHaveTextContent('Tu');
  });
});

describe('MobileBottomBar — niente scheda «Live» (#5464)', () => {
  // La partita in corso non è più una scheda: se ne occupa la barra «partita in corso» (tappa 4,
  // Task 9). Lo store reale di Zustand si guida con `setState`/`reset`, senza doppi.
  afterEach(() => {
    useLiveSessionStore.getState().reset();
  });

  it.each(['InProgress', 'Paused', 'Completed'] as const)(
    'con una sessione %s nello store, nessun link comincia con /sessions/',
    status => {
      useLiveSessionStore.setState({ sessionId: 'sess-1', status, gameName: 'Catan' });
      renderBar();

      const hrefs = screen.getAllByRole('link').map(link => link.getAttribute('href') ?? '');
      expect(hrefs.filter(href => href.startsWith('/sessions/'))).toEqual([]);
      expect(screen.queryByTestId('bottom-tab-live')).toBeNull();
      expect(hrefs).toHaveLength(3);
    }
  );
});

describe('MobileBottomBar — rotte immersive', () => {
  it.each(['/sessions/abc-123/live', '/library/catan/play', '/game-nights/n1/live'])(
    'resta nascosta su %s',
    pathname => {
      mockPathname = pathname;
      renderBar();
      expect(screen.queryByTestId('mobile-bottom-bar')).toBeNull();
    }
  );
});

describe('MobileBottomBar — il banner cookie non deve coprirla (#4060)', () => {
  beforeEach(() => {
    mockPathname = '/library';
  });

  it('ancora il `bottom` a --cookie-banner-height invece che a 0', () => {
    renderBar();
    const nav = screen.getByTestId('mobile-bottom-bar');

    // 🔴 Il difetto che questa asserzione fissa, misurato con `document.elementFromPoint` sul
    // centro della barra a 390x844: con `bottom-0` il banner cookie (`fixed bottom-0 z-50`,
    // 281px a questa larghezza perche' la riga dei pulsanti va a capo) la copriva su TUTTE e
    // sei le rotte provate. Non e' un controllo secondario: e' la navigazione primaria mobile,
    // e finche' il consenso non e' dato l'utente non puo' cambiare sezione.
    //
    // Il banner e' a z-50 e questa barra a z-40: nessun ordine di DOM la salva, va spostata.
    expect(nav.className).toContain('bottom-[var(--cookie-banner-height,0px)]');

    // E il controllo che impedisce alla precedente di passare per sbaglio: `bottom-0` non deve
    // tornare. Senza questo, una regressione che AGGIUNGE `bottom-0` accanto alla variabile
    // lascerebbe il test verde mentre l'ultima classe vince.
    expect(nav.className).not.toMatch(/\bbottom-0\b/);
  });

  it('e alta quanto il margine che `main` tiene libero in fondo: lo stesso token (#5406)', () => {
    renderBar();
    // Data dal contenuto era di 68 px, contro i 64 di `pb-16` in `DesktopShell`: gli ultimi 4 px
    // di ogni pagina le finivano sotto. Lo spec `game-chat-fits-viewport` lo misura nel browser.
    expect(screen.getByTestId('mobile-bottom-bar').className).toContain(
      'h-[var(--size-mobile-nav-height)]'
    );
  });
});

describe('isImmersiveRoute', () => {
  it('is true on in-session routes', () => {
    expect(isImmersiveRoute('/sessions/abc-123/live')).toBe(true);
    expect(isImmersiveRoute('/library/catan/play')).toBe(true);
    expect(isImmersiveRoute('/library/catan/play/4')).toBe(true);
  });

  it('is false on normal routes', () => {
    expect(isImmersiveRoute('/library')).toBe(false);
    expect(isImmersiveRoute('/dashboard')).toBe(false);
    expect(isImmersiveRoute('/sessions')).toBe(false);
  });
});
