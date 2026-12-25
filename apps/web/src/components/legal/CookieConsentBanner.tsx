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

import { useState, useEffect, useCallback, useRef, useSyncExternalStore } from 'react';

import Link from 'next/link';
import { usePathname } from 'next/navigation';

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
 * much vertical space it is occupying. Read by the room rule in globals.css and
 * by the bottom-fixed chrome (`MobileBottomBar`); its 0px default lives in
 * design-tokens.css.
 */
const BANNER_HEIGHT_VAR = '--cookie-banner-height';

/**
 * #4060: set on the document root while the banner is on screen. globals.css
 * then stops the root from scrolling and makes `body` the scroll area, as tall
 * as the window minus {@link BANNER_HEIGHT_VAR}: the page ends where the banner
 * begins, so nothing in it sits under the banner, without scrolling. A
 * `padding-bottom` was not room: it lengthened the document and moved nothing,
 * so at scroll 0 the banner still took the clicks meant for what was in its band.
 */
const ROOM_ATTRIBUTE = 'data-cookie-banner';

/**
 * Marks the root. The reading position moves with the scroll area: when the root
 * stops scrolling, the document shrinks to the window and its scroll drops to 0,
 * so without the move the page would jump to its top — opening the preferences
 * from the footer, at the bottom of a long page, among others.
 */
function makeRoom() {
  const root = document.documentElement;
  if (root.hasAttribute(ROOM_ATTRIBUTE)) return;
  const y = window.scrollY;
  root.setAttribute(ROOM_ATTRIBUTE, '');
  if (y > 0) document.body.scrollTop = y;
}

/** Unmarks the root and hands the reading position back to the window. */
function giveRoomBack() {
  const root = document.documentElement;
  root.style.removeProperty(BANNER_HEIGHT_VAR);
  if (!root.hasAttribute(ROOM_ATTRIBUTE)) return;
  const y = document.body.scrollTop;
  root.removeAttribute(ROOM_ATTRIBUTE);
  if (y > 0) window.scrollTo({ top: y, behavior: 'instant' });
}

/**
 * Makes room for the banner for as long as it is on screen: publishes its height
 * to {@link BANNER_HEIGHT_VAR} and marks the root with {@link ROOM_ATTRIBUTE}.
 *
 * The height has to be measured rather than hardcoded: the same banner is 169px
 * tall at 1366px of viewport width and 281px at 390px (the action row wraps),
 * and it grows again when "Customize" expands the three checkboxes — a constant
 * would be wrong in at least two of those three states. The ResizeObserver
 * covers all of them with one mechanism (resize, wrap, expand).
 */
function useRoomForBanner(isVisible: boolean) {
  const bannerRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    const el = bannerRef.current;
    // `isVisible` is in the dep array precisely so this cleanup runs the moment
    // the banner stops rendering (consent given): otherwise the room would
    // outlive the banner as a permanent dead strip at the page bottom.
    if (!isVisible || !el) {
      giveRoomBack();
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

    // The height first, so the room rule never applies with the 0px default.
    publish();
    makeRoom();

    if (typeof ResizeObserver === 'undefined') return giveRoomBack;
    const observer = new ResizeObserver(publish);
    observer.observe(el);
    return () => {
      observer.disconnect();
      giveRoomBack();
    };
  }, [isVisible]);

  useTopOfNewPage(isVisible);

  return bannerRef;
}

/**
 * On a new page, the scroll area goes back to its top. Next brings a new page to
 * the top by scrolling `<html>`, which does not scroll while the room is made, and
 * then falls back to `scrollIntoView()` on the page's first element: the page
 * would open with its top under the sticky top bar (#5315). A link to an anchor
 * keeps the scroll Next gave it.
 */
function useTopOfNewPage(isVisible: boolean) {
  const pathname = usePathname();
  const previous = useRef(pathname);

  useEffect(() => {
    if (previous.current === pathname) return;
    previous.current = pathname;
    if (!isVisible || window.location.hash) return;
    document.body.scrollTop = 0;
  }, [pathname, isVisible]);
}

/**
 * #4060: the app mounts ONE banner, in providers.tsx. «Gestisci Cookie» used to
 * mount a second one with `forceShow`: the two kept separate consent state, and
 * accepting on one could leave the other on screen with no room made for it. A
 * request to open the preferences now goes to the one banner, and a choice made
 * on it spends the request.
 */
let preferencesRequested = false;
const requestListeners = new Set<() => void>();

function setPreferencesRequested(value: boolean) {
  if (preferencesRequested === value) return;
  preferencesRequested = value;
  requestListeners.forEach(listener => listener());
}

function subscribeToRequests(listener: () => void) {
  requestListeners.add(listener);
  return () => {
    requestListeners.delete(listener);
  };
}

/** Opens the app's cookie banner, consent given or not, until a choice is made on it. */
export function openCookiePreferences(): void {
  setPreferencesRequested(true);
}

function usePreferencesRequested(): boolean {
  return useSyncExternalStore(
    subscribeToRequests,
    () => preferencesRequested,
    () => false
  );
}

interface CookieConsentBannerProps {
  className?: string;
}

/**
 * Mount it once, in providers.tsx. To show it again after consent was given, call
 * {@link openCookiePreferences}.
 */
export function CookieConsentBanner({ className }: CookieConsentBannerProps) {
  const { t } = useTranslation();
  const { consent, updateConsent, hasConsented } = useCookieConsent();
  const requested = usePreferencesRequested();
  const [showDetails, setShowDetails] = useState(false);
  const [mounted, setMounted] = useState(false);

  // Local state for checkboxes — only persisted when user clicks "Save preferences"
  // Pre-fill from existing consent when re-managing
  const [localAnalytics, setLocalAnalytics] = useState(consent?.analytics ?? false);
  const [localFunctional, setLocalFunctional] = useState(consent?.functional ?? false);

  useEffect(() => {
    setMounted(true);
  }, []);

  // Sync local state when consent changes (e.g. preferences reopened with existing consent)
  useEffect(() => {
    if (consent) {
      setLocalAnalytics(consent.analytics);
      setLocalFunctional(consent.functional);
    }
  }, [consent]);

  // Don't render anything until mounted (avoid hydration mismatch)
  // Don't render if user already consented (unless the preferences were requested)
  const isVisible = mounted && (!hasConsented || requested);
  const bannerRef = useRoomForBanner(isVisible);

  if (!isVisible) return null;

  // The one banner stays mounted: a choice also folds the details back, for the next opening.
  const choose = (choice: { analytics: boolean; functional: boolean }) => {
    updateConsent(choice);
    setShowDetails(false);
    setPreferencesRequested(false);
  };

  const handleAcceptAll = () => choose({ analytics: true, functional: true });

  const handleAcceptEssentialOnly = () => choose({ analytics: false, functional: false });

  const handleSavePreferences = () =>
    choose({ analytics: localAnalytics, functional: localFunctional });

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
