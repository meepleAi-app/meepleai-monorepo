/**
 * #4060: «Gestisci Cookie» used to mount a second banner, with `forceShow`, next to the one the
 * app already mounts in providers.tsx. The two did not see each other's consent, and accepting on
 * one could leave the other on screen with no room made for it. Now the footer asks the app's
 * banner to open: there is one banner, wherever the request comes from.
 */

import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('@/hooks/useTranslation', () => ({
  useTranslation: () => ({ t: (key: string) => key }),
}));

vi.mock('next/link', () => ({
  default: ({ children, href, ...props }: { children: React.ReactNode; href: string }) => (
    <a href={href} {...props}>
      {children}
    </a>
  ),
}));

vi.mock('@/components/ui/brand', () => ({
  BrandMark: () => <div data-testid="brand-mark">MeepleAI</div>,
}));

import { CookieConsentBanner } from '@/components/legal/CookieConsentBanner';

import { PublicFooter } from '../PublicFooter';

describe('PublicFooter — «Gestisci Cookie» opens the one banner (#4060)', () => {
  beforeEach(() => {
    localStorage.clear();
    localStorage.setItem(
      'meepleai-cookie-consent',
      JSON.stringify({
        version: '1.0',
        essential: true,
        analytics: false,
        functional: false,
        timestamp: new Date().toISOString(),
      })
    );
  });

  it('on a first visit, with the banner already open, still shows one banner, and a choice closes it', async () => {
    localStorage.clear();
    const user = userEvent.setup();
    render(
      <>
        <PublicFooter />
        <CookieConsentBanner />
      </>
    );
    expect(screen.getAllByTestId('cookie-consent-banner')).toHaveLength(1);

    await user.click(screen.getByRole('button', { name: 'Gestisci Cookie' }));
    expect(screen.getAllByTestId('cookie-consent-banner')).toHaveLength(1);

    await user.click(screen.getByText('legal.cookieBanner.acceptAll'));
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();
    expect(document.documentElement).not.toHaveAttribute('data-cookie-banner');
  });

  it('after consent, opens the one banner again, and a choice closes it and gives the page its room back', async () => {
    const user = userEvent.setup();
    render(
      <>
        <PublicFooter />
        <CookieConsentBanner />
      </>
    );
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Gestisci Cookie' }));
    expect(screen.getAllByTestId('cookie-consent-banner')).toHaveLength(1);

    await user.click(screen.getByText('legal.cookieBanner.essentialOnly'));
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();
    expect(document.documentElement).not.toHaveAttribute('data-cookie-banner');
  });

  it("does not mount a banner of its own: the request waits for the app's banner", async () => {
    const user = userEvent.setup();
    const { unmount } = render(<PublicFooter />);

    await user.click(screen.getByRole('button', { name: 'Gestisci Cookie' }));
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();

    // The request reached the one banner; the choice spends it, so nothing leaks to the next test.
    unmount();
    render(<CookieConsentBanner />);
    expect(screen.getByTestId('cookie-consent-banner')).toBeInTheDocument();
    await user.click(screen.getByText('legal.cookieBanner.essentialOnly'));
    expect(screen.queryByTestId('cookie-consent-banner')).not.toBeInTheDocument();
  });
});
