/**
 * CookieConsentBanner - GDPR-compliant cookie consent UI
 *
 * Displays a bottom banner on first visit asking for cookie consent.
 * Required by ePrivacy Directive Art. 5(3) for non-essential cookies.
 *
 * Consent levels:
 * - Essential: Always active (no consent needed)
 * - Analytics: Requires explicit consent
 * - Functional: Requires explicit consent
 */

'use client';

import { useState, useEffect, useCallback, useRef } from 'react';

import Link from 'next/link';

import { Button } from '@/components/ui/primitives/button';
import { useTranslation } from '@/hooks/useTranslation';
import {
  type CookieConsent,
  clearStoredConsent,
  getStoredConsent,
  setStoredConsent,
} from '@/lib/cookie-consent';
import { cn } from '@/lib/utils';

// Re-export the type so `import { CookieConsent } from '@/components/legal'` keeps working.
export type { CookieConsent };

/**
 * Hook to access cookie consent state
 */
export function useCookieConsent() {
  const [consent, setConsent] = useState<CookieConsent | null>(null);

  useEffect(() => {
    setConsent(getStoredConsent());
  }, []);

  const updateConsent = useCallback(
    (partial: { analytics?: boolean; functional?: boolean }) => {
      const analytics = partial.analytics ?? consent?.analytics ?? false;
      const functional = partial.functional ?? consent?.functional ?? false;
      const newConsent = setStoredConsent({ analytics, functional });
      if (newConsent !== null) {
        setConsent(newConsent);
      }
      return newConsent;
    },
    [consent]
  );

  const resetConsent = useCallback(() => {
    clearStoredConsent();
    setConsent(null);
  }, []);

  return { consent, updateConsent, resetConsent, hasConsented: consent !== null };
}

/**
 * CSS custom property through which the banner tells the rest of the layout how
 * much vertical space it is occupying. Read by `body { padding-bottom }`
 * (globals.css) and by the bottom-fixed chrome (`MobileBottomBar`); its 0px
 * default lives in design-tokens.css.
 */
const BANNER_HEIGHT_VAR = '--cookie-banner-height';

/**
 * Publishes the banner's own height to {@link BANNER_HEIGHT_VAR} for as long as
 * it is on screen, so the layout can reserve space instead of being overlapped.
 *
 * The height has to be measured rather than hardcoded: the same banner is 169px
 * tall at 1366px of viewport width and 281px at 390px (the action row wraps),
 * and it grows again when "Customize" expands the three checkboxes — a constant
 * would be wrong in at least two of those three states. The ResizeObserver
 * covers all of them with one mechanism (resize, wrap, expand).
 */
function usePublishedBannerHeight(isVisible: boolean) {
  const bannerRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    const el = bannerRef.current;
    // `isVisible` is in the dep array precisely so this cleanup runs the moment
    // the banner stops rendering (consent given): otherwise the reserved space
    // would outlive the banner as a permanent dead strip at the page bottom.
    const release = () => document.documentElement.style.removeProperty(BANNER_HEIGHT_VAR);
    if (!isVisible || !el) {
      release();
      return;
    }

    // `offsetHeight` rather than getBoundingClientRect(): both report the same
    // number here — `slide-in-from-bottom` is a pure translation, so it moves the
    // rect's position but leaves its `height` at the layout height. offsetHeight is
    // chosen because it is the layout box by definition and rounds to an integer
    // pixel, which is what a CSS length consumer wants; a future entrance animation
    // that scales instead of translating would make the rect's height wrong, and
    // this one would not notice.
    const publish = () => {
      document.documentElement.style.setProperty(BANNER_HEIGHT_VAR, `${el.offsetHeight}px`);
    };

    publish();

    if (typeof ResizeObserver === 'undefined') return release;
    const observer = new ResizeObserver(publish);
    observer.observe(el);
    return () => {
      observer.disconnect();
      release();
    };
  }, [isVisible]);

  return bannerRef;
}

interface CookieConsentBannerProps {
  className?: string;
  /** Force show even if user already consented (for "Manage Cookies" flow) */
  forceShow?: boolean;
  /** Called when banner is dismissed after forceShow */
  onDismiss?: () => void;
}

export function CookieConsentBanner({ className, forceShow, onDismiss }: CookieConsentBannerProps) {
  const { t } = useTranslation();
  const { consent, updateConsent, hasConsented } = useCookieConsent();
  const [showDetails, setShowDetails] = useState(false);
  const [mounted, setMounted] = useState(false);

  // Local state for checkboxes — only persisted when user clicks "Save preferences"
  // Pre-fill from existing consent when re-managing
  const [localAnalytics, setLocalAnalytics] = useState(consent?.analytics ?? false);
  const [localFunctional, setLocalFunctional] = useState(consent?.functional ?? false);

  useEffect(() => {
    setMounted(true);
  }, []);

  // Sync local state when consent changes (e.g. forceShow with existing consent)
  useEffect(() => {
    if (consent) {
      setLocalAnalytics(consent.analytics);
      setLocalFunctional(consent.functional);
    }
  }, [consent]);

  // Don't render anything until mounted (avoid hydration mismatch)
  // Don't render if user already consented (unless forceShow)
  const isVisible = mounted && (!hasConsented || Boolean(forceShow));
  const bannerRef = usePublishedBannerHeight(isVisible);

  if (!isVisible) return null;

  const handleAcceptAll = () => {
    updateConsent({ analytics: true, functional: true });
    onDismiss?.();
  };

  const handleAcceptEssentialOnly = () => {
    updateConsent({ analytics: false, functional: false });
    onDismiss?.();
  };

  const handleSavePreferences = () => {
    updateConsent({ analytics: localAnalytics, functional: localFunctional });
    onDismiss?.();
  };

  return (
    <div
      ref={bannerRef}
      className={cn(
        'fixed bottom-0 inset-x-0 z-50 p-4 md:p-6',
        'bg-background/95 backdrop-blur-sm border-t shadow-lg',
        'animate-in slide-in-from-bottom duration-300',
        className
      )}
      role="dialog"
      aria-label={t('legal.cookieBanner.ariaLabel')}
      data-testid="cookie-consent-banner"
    >
      <div className="max-w-4xl mx-auto">
        <div className="flex flex-col gap-4">
          {/* Main message */}
          <div>
            <h3 className="font-semibold text-foreground mb-1">{t('legal.cookieBanner.title')}</h3>
            <p className="text-sm text-muted-foreground">
              {t('legal.cookieBanner.description')}{' '}
              <Link
                href="/cookies"
                className="text-blue-600 dark:text-blue-400 underline hover:text-blue-800"
              >
                {t('legal.cookieBanner.readPolicy')}
              </Link>
            </p>
          </div>

          {/* Detailed preferences (expandable) */}
          {showDetails && (
            <div className="space-y-3 py-3 border-y border-border">
              <label className="flex items-center gap-3 text-sm">
                <input
                  type="checkbox"
                  checked={true}
                  disabled
                  className="rounded border-input"
                  aria-label={t('legal.cookieBanner.essentialAriaLabel')}
                />
                <div>
                  <span className="font-medium text-foreground">
                    {t('legal.cookieBanner.essential')}
                  </span>
                  <span className="text-muted-foreground ml-1">
                    ({t('legal.cookieBanner.essentialAlways')})
                  </span>
                </div>
              </label>

              <label className="flex items-center gap-3 text-sm cursor-pointer">
                <input
                  type="checkbox"
                  checked={localAnalytics}
                  onChange={e => setLocalAnalytics(e.target.checked)}
                  className="rounded border-input"
                  aria-label={t('legal.cookieBanner.analyticsAriaLabel')}
                />
                <div>
                  <span className="font-medium text-foreground">
                    {t('legal.cookieBanner.analytics')}
                  </span>
                  <span className="text-muted-foreground ml-1">
                    — {t('legal.cookieBanner.analyticsDescription')}
                  </span>
                </div>
              </label>

              <label className="flex items-center gap-3 text-sm cursor-pointer">
                <input
                  type="checkbox"
                  checked={localFunctional}
                  onChange={e => setLocalFunctional(e.target.checked)}
                  className="rounded border-input"
                  aria-label={t('legal.cookieBanner.functionalAriaLabel')}
                />
                <div>
                  <span className="font-medium text-foreground">
                    {t('legal.cookieBanner.functional')}
                  </span>
                  <span className="text-muted-foreground ml-1">
                    — {t('legal.cookieBanner.functionalDescription')}
                  </span>
                </div>
              </label>
            </div>
          )}

          {/* Action buttons */}
          <div className="flex flex-col sm:flex-row gap-2 sm:items-center sm:justify-end">
            {!showDetails ? (
              <>
                <Button
                  variant="ghost"
                  size="sm"
                  onClick={() => setShowDetails(true)}
                  className="text-muted-foreground"
                >
                  {t('legal.cookieBanner.customize')}
                </Button>
                <Button variant="outline" size="sm" onClick={handleAcceptEssentialOnly}>
                  {t('legal.cookieBanner.essentialOnly')}
                </Button>
                <Button size="sm" onClick={handleAcceptAll}>
                  {t('legal.cookieBanner.acceptAll')}
                </Button>
              </>
            ) : (
              <>
                <Button
                  variant="ghost"
                  size="sm"
                  onClick={() => setShowDetails(false)}
                  className="text-muted-foreground"
                >
                  {t('legal.cookieBanner.back')}
                </Button>
                <Button size="sm" onClick={handleSavePreferences}>
                  {t('legal.cookieBanner.savePreferences')}
                </Button>
              </>
            )}
          </div>
        </div>
      </div>
    </div>
  );
}
