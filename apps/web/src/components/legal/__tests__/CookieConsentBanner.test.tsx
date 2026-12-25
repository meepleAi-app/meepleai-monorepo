/**
 * CookieConsentBanner Component Tests
 *
 * Tests cookie consent UI: rendering, checkbox behavior, consent persistence.
 */

import { render, screen, act } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';

const mockT = vi.fn((key: string) => {
  const translations: Record<string, string> = {
    'legal.cookieBanner.title': 'This site uses cookies',
    'legal.cookieBanner.description': 'We use essential technical cookies.',
    'legal.cookieBanner.readPolicy': 'Read Cookie Policy',
    'legal.cookieBanner.ariaLabel': 'Cookie consent',
    'legal.cookieBanner.essential': 'Essential',
    'legal.cookieBanner.essentialAlways': 'always active',
    'legal.cookieBanner.essentialAriaLabel': 'Essential cookies (always active)',
    'legal.cookieBanner.analytics': 'Analytics',
    'legal.cookieBanner.analyticsDescription': 'help us understand usage',
    'legal.cookieBanner.analyticsAriaLabel': 'Analytics cookies',
    'legal.cookieBanner.functional': 'Functional',
    'legal.cookieBanner.functionalDescription': 'remember your preferences',
    'legal.cookieBanner.functionalAriaLabel': 'Functional cookies',
    'legal.cookieBanner.customize': 'Customize',
    'legal.cookieBanner.essentialOnly': 'Essential only',
    'legal.cookieBanner.acceptAll': 'Accept all',
    'legal.cookieBanner.back': 'Back',
    'legal.cookieBanner.savePreferences': 'Save preferences',
  };
  return translations[key] ?? key;
});

vi.mock('@/hooks/useTranslation', () => ({
  useTranslation: () => ({
    t: mockT,
    locale: 'en',
    formatMessage: vi.fn(),
    formatNumber: vi.fn(),
    formatDate: vi.fn(),
    formatTime: vi.fn(),
    formatRelativeTime: vi.fn(),
  }),
}));

let mockPathname = '/library';
vi.mock('next/navigation', () => ({ usePathname: () => mockPathname }));

// Must import after mock
import { CookieConsentBanner, openCookiePreferences } from '../CookieConsentBanner';

const CONSENT_KEY = 'meepleai-cookie-consent';

describe('CookieConsentBanner', () => {
  beforeEach(() => {
    localStorage.clear();
  });

  it('renders banner when no consent stored', () => {
    render(<CookieConsentBanner />);
    expect(screen.getByTestId('cookie-consent-banner')).toBeInTheDocument();
    expect(screen.getByText('This site uses cookies')).toBeInTheDocument();
  });

  it('does not render when consent already stored', () => {
    localStorage.setItem(
      CONSENT_KEY,
      JSON.stringify({
        version: '1.0',
        essential: true,
        analytics: false,
        functional: false,
        timestamp: new Date().toISOString(),
      })
    );
    render(<CookieConsentBanner />);
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();
  });

  it('hides banner after clicking "Accept all"', async () => {
    const user = userEvent.setup();
    render(<CookieConsentBanner />);

    await user.click(screen.getByText('Accept all'));
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();

    const stored = JSON.parse(localStorage.getItem(CONSENT_KEY)!);
    expect(stored.analytics).toBe(true);
    expect(stored.functional).toBe(true);
  });

  it('hides banner after clicking "Essential only"', async () => {
    const user = userEvent.setup();
    render(<CookieConsentBanner />);

    await user.click(screen.getByText('Essential only'));
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();

    const stored = JSON.parse(localStorage.getItem(CONSENT_KEY)!);
    expect(stored.analytics).toBe(false);
    expect(stored.functional).toBe(false);
  });

  it('shows detail checkboxes on "Customize" click', async () => {
    const user = userEvent.setup();
    render(<CookieConsentBanner />);

    await user.click(screen.getByText('Customize'));
    expect(screen.getByLabelText('Analytics cookies')).toBeInTheDocument();
    expect(screen.getByLabelText('Functional cookies')).toBeInTheDocument();
  });

  it('checkboxes use local state and do NOT persist until Save', async () => {
    const user = userEvent.setup();
    render(<CookieConsentBanner />);

    await user.click(screen.getByText('Customize'));

    // Toggle analytics checkbox
    const analyticsCheckbox = screen.getByLabelText('Analytics cookies');
    await user.click(analyticsCheckbox);
    expect(analyticsCheckbox).toBeChecked();

    // Banner should still be visible — not persisted yet
    expect(screen.getByTestId('cookie-consent-banner')).toBeInTheDocument();
    expect(localStorage.getItem(CONSENT_KEY)).toBeNull();
  });

  it('saves preferences on "Save preferences" with local state', async () => {
    const user = userEvent.setup();
    render(<CookieConsentBanner />);

    await user.click(screen.getByText('Customize'));

    // Enable analytics, leave functional unchecked
    await user.click(screen.getByLabelText('Analytics cookies'));
    await user.click(screen.getByText('Save preferences'));

    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();

    const stored = JSON.parse(localStorage.getItem(CONSENT_KEY)!);
    expect(stored.analytics).toBe(true);
    expect(stored.functional).toBe(false);
  });

  it('has correct aria attributes', () => {
    render(<CookieConsentBanner />);
    const dialog = screen.getByTestId('cookie-consent-banner');
    expect(dialog).toHaveAttribute('role', 'dialog');
    expect(dialog).toHaveAttribute('aria-label', 'Cookie consent');
  });

  it('uses i18n keys for all strings', () => {
    render(<CookieConsentBanner />);
    // Verify t() was called with expected keys
    expect(mockT).toHaveBeenCalledWith('legal.cookieBanner.title');
    expect(mockT).toHaveBeenCalledWith('legal.cookieBanner.description');
    expect(mockT).toHaveBeenCalledWith('legal.cookieBanner.readPolicy');
  });
});

/**
 * #4060: the banner stays at the bottom, over the page, and the page has to make room for it — a
 * control under the banner gets the banner's click instead of its own. While the banner is on
 * screen it marks the document root, and globals.css turns the marked page into a scroll area
 * that ends where the banner begins. That rule is checked in
 * `styles/__tests__/cookie-banner-room.test.ts`.
 */
describe('CookieConsentBanner — the page makes room for it (#4060)', () => {
  const root = () => document.documentElement;
  const storeConsent = () =>
    localStorage.setItem(
      CONSENT_KEY,
      JSON.stringify({
        version: '1.0',
        essential: true,
        analytics: false,
        functional: false,
        timestamp: new Date().toISOString(),
      })
    );

  beforeEach(() => {
    localStorage.clear();
  });

  it('marks the document root while it is on screen, and unmarks it once a choice is made', async () => {
    const user = userEvent.setup();
    render(<CookieConsentBanner />);
    expect(root()).toHaveAttribute('data-cookie-banner');

    await user.click(screen.getByText('Essential only'));
    expect(root()).not.toHaveAttribute('data-cookie-banner');
    expect(root().style.getPropertyValue('--cookie-banner-height')).toBe('');
  });

  it('does not mark the root when consent was already given', () => {
    storeConsent();
    render(<CookieConsentBanner />);
    expect(root()).not.toHaveAttribute('data-cookie-banner');
  });

  it('unmarks the root when it unmounts while on screen', () => {
    const { unmount } = render(<CookieConsentBanner />);
    expect(root()).toHaveAttribute('data-cookie-banner');
    unmount();
    expect(root()).not.toHaveAttribute('data-cookie-banner');
  });

  it('opens again on request after consent was given, and a choice closes it for good', async () => {
    const user = userEvent.setup();
    storeConsent();
    const { unmount } = render(<CookieConsentBanner />);
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();

    act(() => openCookiePreferences());
    expect(screen.getByTestId('cookie-consent-banner')).toBeInTheDocument();
    expect(root()).toHaveAttribute('data-cookie-banner');

    await user.click(screen.getByText('Accept all'));
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();
    expect(root()).not.toHaveAttribute('data-cookie-banner');

    // The request is spent: a banner mounted later, with consent given, stays closed.
    unmount();
    render(<CookieConsentBanner />);
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();
  });

  describe('when the banner changes size', () => {
    // vitest.setup.tsx stubs ResizeObserver as a no-op, so without this one a test only ever sees
    // the first measurement — never the resize, the wrapped button row or the expanded checkboxes
    // that are the reason the height is measured at run time.
    // Like the real one, it reports only on what it observes.
    let watched: Element | null = null;
    let observed: (() => void) | null = null;
    const original = globalThis.ResizeObserver;

    beforeEach(() => {
      watched = null;
      observed = null;
      globalThis.ResizeObserver = class {
        constructor(callback: ResizeObserverCallback) {
          observed = () => {
            if (watched) callback([], this as unknown as ResizeObserver);
          };
        }
        observe(target: Element) {
          watched = target;
        }
        unobserve() {
          watched = null;
        }
        disconnect() {
          watched = null;
          observed = null;
        }
      } as unknown as typeof ResizeObserver;
    });

    afterEach(() => {
      globalThis.ResizeObserver = original;
    });

    it('publishes the new height', () => {
      render(<CookieConsentBanner />);
      const banner = screen.getByTestId('cookie-consent-banner');
      expect(watched).toBe(banner);
      let height = 169;
      Object.defineProperty(banner, 'offsetHeight', { configurable: true, get: () => height });

      act(() => observed?.());
      expect(root().style.getPropertyValue('--cookie-banner-height')).toBe('169px');

      height = 281;
      act(() => observed?.());
      expect(root().style.getPropertyValue('--cookie-banner-height')).toBe('281px');
    });
  });

  describe('the reading position', () => {
    let bodyScrollTop = 0;
    const writes: number[] = [];

    beforeEach(() => {
      bodyScrollTop = 0;
      writes.length = 0;
      mockPathname = '/library';
      Object.defineProperty(document.body, 'scrollTop', {
        configurable: true,
        get: () => bodyScrollTop,
        set: (value: number) => {
          writes.push(value);
          bodyScrollTop = value;
        },
      });
      Object.defineProperty(window, 'scrollY', { configurable: true, value: 0 });
      window.location.hash = '';
    });

    afterEach(() => {
      // Back to the prototype's accessors.
      delete (document.body as { scrollTop?: number }).scrollTop;
      delete (window as { scrollY?: number }).scrollY;
      vi.restoreAllMocks();
    });

    it('moves from the window to the page when the room opens, so the page does not jump to its top', () => {
      Object.defineProperty(window, 'scrollY', { configurable: true, value: 640 });
      render(<CookieConsentBanner />);
      expect(writes).toEqual([640]);
    });

    it('goes back to the window when a choice closes the room', async () => {
      const user = userEvent.setup();
      const scrollTo = vi.spyOn(window, 'scrollTo').mockImplementation(() => {});
      render(<CookieConsentBanner />);
      bodyScrollTop = 900;

      await user.click(screen.getByText('Accept all'));
      expect(scrollTo).toHaveBeenCalledWith({ top: 900, behavior: 'instant' });
    });

    it('goes back to the top of the page on a new page', () => {
      const { rerender } = render(<CookieConsentBanner />);
      bodyScrollTop = 1200;
      writes.length = 0;

      mockPathname = '/library/game-1';
      rerender(<CookieConsentBanner />);
      expect(writes).toEqual([0]);
    });

    it('keeps the position on a new page reached through an anchor', () => {
      const { rerender } = render(<CookieConsentBanner />);
      bodyScrollTop = 1200;
      writes.length = 0;

      window.location.hash = '#analytics';
      mockPathname = '/cookies';
      rerender(<CookieConsentBanner />);
      expect(writes).toEqual([]);
    });

    it('is left alone on a new page once consent was given', () => {
      localStorage.setItem(
        CONSENT_KEY,
        JSON.stringify({
          version: '1.0',
          essential: true,
          analytics: false,
          functional: false,
          timestamp: new Date().toISOString(),
        })
      );
      const { rerender } = render(<CookieConsentBanner />);
      bodyScrollTop = 1200;

      mockPathname = '/library/game-1';
      rerender(<CookieConsentBanner />);
      expect(writes).toEqual([]);
    });
  });
});
