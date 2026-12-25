import { render, screen } from '@testing-library/react';
import { beforeEach, describe, it, expect, vi } from 'vitest';

vi.mock('@/components/layout/AppNav/AppTopBar', () => ({
  AppTopBar: () => <div data-testid="app-top-bar" />,
}));

// The stub shows what the shell hands to the bar: since #5464 a user's phone has no ☰ and no drawer to open.
vi.mock('@/components/layout/AppNav/MobileTopBar', () => ({
  MobileTopBar: ({
    adminMode,
    onHamburgerClick,
  }: {
    adminMode?: boolean;
    onHamburgerClick?: () => void;
  }) => (
    <div
      data-testid="mobile-top-bar"
      data-admin-mode={String(Boolean(adminMode))}
      data-has-hamburger-handler={String(typeof onHamburgerClick === 'function')}
    />
  ),
}));

vi.mock('@/components/layout/AppNav/MobileBottomBar', () => ({
  MobileBottomBar: () => <div data-testid="mobile-bottom-bar" />,
}));

// #5464: the bar of the game in progress decides by itself where it shows (its own tests); the shell only places it.
vi.mock('@/components/layout/LiveSessionBar', () => ({
  LiveSessionBar: () => <div data-testid="live-session-bar" />,
}));

// #5464: the phone's hamburger drawer (`SideDrawer`) is gone: the bottom bar holds the three sections
// and the «Tu» page holds the rest. The shell mounts no drawer, so there is nothing to stub.

vi.mock('@/components/layout/UserShell/SessionBanner', () => ({
  SessionBanner: () => null,
}));

vi.mock('@/components/layout/UserShell/MiniNavSlot', () => ({
  MiniNavSlot: () => <div data-testid="mini-nav-slot" />,
}));

vi.mock('@/components/layout/UserShell/EmailVerificationBanner', () => ({
  EmailVerificationBanner: () => <div data-testid="email-verification-banner-stub" />,
}));

let mockPathname = '/dashboard';
vi.mock('next/navigation', () => ({
  usePathname: () => mockPathname,
}));

import { DesktopShell } from '../DesktopShell';

/** #5406: `main` keeps at the bottom the height of `MobileBottomBar`, the same token. */
const MOBILE_NAV_PADDING = 'pb-[var(--size-mobile-nav-height)]';

describe('DesktopShell', () => {
  beforeEach(() => {
    mockPathname = '/dashboard';
  });

  it('renders the desktop and mobile top bars plus children', () => {
    render(
      <DesktopShell>
        <div data-testid="content">hello</div>
      </DesktopShell>
    );
    expect(screen.getByTestId('app-top-bar')).toBeInTheDocument();
    expect(screen.getByTestId('mobile-top-bar')).toBeInTheDocument();
    expect(screen.getByTestId('content')).toBeInTheDocument();
  });

  it('mounts the bar of the game in progress right after the top bars, in the flow and before the page (#5464)', () => {
    render(
      <DesktopShell>
        <div data-testid="content">hello</div>
      </DesktopShell>
    );
    const bar = screen.getByTestId('live-session-bar');
    const mobileTopBar = screen.getByTestId('mobile-top-bar');
    const main = screen.getByRole('main');

    // Right under the phone's top bar, above the mini-nav and the banners, and outside `main`: not over the content.
    expect(mobileTopBar.nextElementSibling).toBe(bar);
    expect(main).not.toContainElement(bar);
    expect(bar.compareDocumentPosition(main) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    // The bar is a flex item of the shell column: no fixed or sticky wrapper around it.
    expect(bar.parentElement).toBe(mobileTopBar.parentElement);
  });

  it('mounts no drawer and hands the mobile top bar no hamburger (#5464)', () => {
    render(
      <DesktopShell>
        <div>child</div>
      </DesktopShell>
    );
    const topBar = screen.getByTestId('mobile-top-bar');
    // No ☰ for a user: the handler would open a drawer the shell no longer has, and `adminMode` is the admin shell's.
    expect(topBar).toHaveAttribute('data-has-hamburger-handler', 'false');
    expect(topBar).toHaveAttribute('data-admin-mode', 'false');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.queryByTestId('drawer-overlay')).toBeNull();
  });

  it('renders the mobile bottom bar', () => {
    render(
      <DesktopShell>
        <div>child</div>
      </DesktopShell>
    );
    expect(screen.getByTestId('mobile-bottom-bar')).toBeInTheDocument();
  });

  it('wraps children in a main landmark', () => {
    render(
      <DesktopShell>
        <div>child</div>
      </DesktopShell>
    );
    expect(screen.getByRole('main')).toBeInTheDocument();
  });

  it('applies bottom-bar clearance padding on non-immersive routes', () => {
    render(
      <DesktopShell>
        <div>child</div>
      </DesktopShell>
    );
    expect(screen.getByRole('main').className).toContain(MOBILE_NAV_PADDING);
    expect(screen.getByRole('main').className).not.toMatch(/\bpb-16\b/);
  });

  it('mounts the MiniNavSlot so per-page useMiniNavConfig renders (F23a #1974)', () => {
    // F23a regression guard: routes like /games + /library register a
    // mini-nav config via `useMiniNavConfig`, but pre-fix the shell never
    // mounted any consumer of that store, so the tab strip was silently
    // dropped. MiniNavSlot is a no-op when no page has registered, so the
    // shell can keep it mounted unconditionally.
    render(
      <DesktopShell>
        <div>child</div>
      </DesktopShell>
    );
    expect(screen.getByTestId('mini-nav-slot')).toBeInTheDocument();
  });

  it('mounts the EmailVerificationBanner so unverified users see the prompt (F1 #1974)', () => {
    // F1 regression guard: the banner is no-op when the BE flag is true or
    // missing, so it's safe to keep mounted globally. This test asserts the
    // shell wires the component; the banner's own suite covers behaviour.
    render(
      <DesktopShell>
        <div>child</div>
      </DesktopShell>
    );
    expect(screen.getByTestId('email-verification-banner-stub')).toBeInTheDocument();
  });

  // #4060: while the cookie banner is on screen the page scrolls in an area that ends where the banner begins
  // (globals.css), as tall as the window minus `--cookie-banner-height`. The shell measures itself on that area,
  // not on the window: the var is 0px without the banner, so the height is the window's.
  const ROOM_HEIGHT = 'h-[calc(100dvh-var(--cookie-banner-height,0px))]';
  const ROOM_MIN_HEIGHT = 'min-h-[calc(100dvh-var(--cookie-banner-height,0px))]';

  // #5406: the chat of the game fills the window under the bars and the banners. The root is as tall as the window,
  // `main` is a flex column that does not grow past it, and the chat takes what is left (`flex-1`).
  describe('on the chat of a game (fillsViewport, #5406)', () => {
    it('the root is as tall as the window, and `main` a flex column that can shrink', () => {
      mockPathname = '/library/g1/agent';
      const { container } = render(
        <DesktopShell>
          <div>child</div>
        </DesktopShell>
      );
      const root = container.firstElementChild as HTMLElement;
      expect(root.className.split(/\s+/)).toContain(ROOM_HEIGHT);
      expect(root.className.split(/\s+/)).not.toContain(ROOM_MIN_HEIGHT);

      const main = screen.getByRole('main').className.split(/\s+/);
      expect(main).toEqual(
        expect.arrayContaining(['flex', 'flex-col', 'min-h-0', MOBILE_NAV_PADDING, 'md:pb-0'])
      );
    });

    it('elsewhere the root grows with the page, and `main` is not a flex column', () => {
      mockPathname = '/library/g1';
      const { container } = render(
        <DesktopShell>
          <div>child</div>
        </DesktopShell>
      );
      const root = (container.firstElementChild as HTMLElement).className.split(/\s+/);
      expect(root).toContain(ROOM_MIN_HEIGHT);
      expect(root).not.toContain(ROOM_HEIGHT);

      const main = screen.getByRole('main').className.split(/\s+/);
      expect(main).not.toContain('flex-col');
      expect(main).not.toContain('min-h-0');
      expect(main).toContain(MOBILE_NAV_PADDING);
    });
  });
});
