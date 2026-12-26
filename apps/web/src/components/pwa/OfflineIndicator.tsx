'use client';

/**
 * Offline Indicator Component (Issue #3346)
 *
 * Shows a banner when the user is offline with sync status.
 *
 * #5443: the words come from the catalogue (`pwa.offlineIndicator`); the notice sits in a live region that is on the
 * page before the network drops, so a screen reader hears the change; every state has the same text pair, an opaque
 * popover surface and its foreground, with the state in the accent border and the icon; «Sync» is a 44 px target.
 */

import { useEffect, useState } from 'react';

import { motion, AnimatePresence } from 'framer-motion';
import { WifiOff, RefreshCw, CloudOff, Check, AlertTriangle } from 'lucide-react';

import { Button } from '@/components/ui/primitives/button';
import { useTranslation } from '@/hooks/useTranslation';
import { usePWA } from '@/lib/domain-hooks/usePWA';
import { cn } from '@/lib/utils';

// ============================================================================
// Types
// ============================================================================

export interface OfflineIndicatorProps {
  /** Position of the banner */
  position?: 'top' | 'bottom';

  /** Whether to show sync status */
  showSyncStatus?: boolean;

  /** Custom class name */
  className?: string;
}

// ============================================================================
// Component
// ============================================================================

export function OfflineIndicator({
  position = 'bottom',
  showSyncStatus = true,
  className,
}: OfflineIndicatorProps) {
  const { t } = useTranslation();
  const { isOnline, syncState, actions } = usePWA();
  const [showBanner, setShowBanner] = useState(false);
  const [syncing, setSyncing] = useState(false);

  // Show banner when offline or syncing
  useEffect(() => {
    if (!isOnline) {
      setShowBanner(true);
    } else if (syncState.pendingCount > 0 && showSyncStatus) {
      setShowBanner(true);
    } else {
      // Delay hiding to show success message
      const timeout = setTimeout(() => setShowBanner(false), 2000);
      return () => clearTimeout(timeout);
    }
  }, [isOnline, syncState.pendingCount, showSyncStatus]);

  const handleSync = async () => {
    setSyncing(true);
    await actions.sync();
    setSyncing(false);
  };

  const count = syncState.pendingCount;

  const getBannerContent = () => {
    if (!isOnline) {
      return {
        icon: <WifiOff className="h-4 w-4" aria-hidden="true" />,
        message: t('pwa.offlineIndicator.offline'),
        subMessage:
          count > 0
            ? t('pwa.offlineIndicator.pendingCount', { count })
            : t('pwa.offlineIndicator.willSync'),
        variant: 'offline' as const,
      };
    }

    if (syncing || syncState.status === 'syncing') {
      return {
        icon: <RefreshCw className="h-4 w-4 animate-spin" aria-hidden="true" />,
        message: t('pwa.offlineIndicator.syncing'),
        subMessage: t('pwa.offlineIndicator.remainingCount', { count }),
        variant: 'syncing' as const,
      };
    }

    if (syncState.status === 'failed') {
      return {
        icon: <AlertTriangle className="h-4 w-4" aria-hidden="true" />,
        message: t('pwa.offlineIndicator.failed'),
        subMessage: t('pwa.offlineIndicator.failedDetail'),
        variant: 'error' as const,
      };
    }

    if (count > 0) {
      return {
        icon: <CloudOff className="h-4 w-4" aria-hidden="true" />,
        message: t('pwa.offlineIndicator.waiting'),
        subMessage: t('pwa.offlineIndicator.waitingCount', { count }),
        variant: 'pending' as const,
      };
    }

    if (syncState.status === 'completed') {
      return {
        icon: <Check className="h-4 w-4" aria-hidden="true" />,
        message: t('pwa.offlineIndicator.synced'),
        subMessage: t('pwa.offlineIndicator.syncedDetail'),
        variant: 'success' as const,
      };
    }

    return null;
  };

  const content = getBannerContent();

  // The state shows in the accent border and in the icon. The words keep the one pair every state shares, measured
  // at AA in both themes (#5443): the hue fills of before put almost white text on yellow, 1.77:1.
  const variantStyles = {
    offline: 'border-l-amber-500 [&_svg]:text-amber-700 dark:[&_svg]:text-amber-400',
    syncing: 'border-l-blue-500 [&_svg]:text-blue-700 dark:[&_svg]:text-blue-400',
    error: 'border-l-destructive [&_svg]:text-destructive-text',
    pending: 'border-l-orange-500 [&_svg]:text-orange-700 dark:[&_svg]:text-orange-400',
    success: 'border-l-green-500 [&_svg]:text-green-700 dark:[&_svg]:text-green-400',
  };

  return (
    // The live region stays on the page, empty while there is nothing to say: a region that appears together with
    // its message is often not announced. It lets the clicks through; only the notice takes them.
    //
    // At the bottom it stands above the fixed chrome, as the `play-records` CTA does: with `bottom-0` the notice (z-50)
    // covered every tab of MobileBottomBar (z-40) at 390 × 844, so offline no section could be opened (#5443). The bar
    // is `md:hidden`; the cookie banner is at the bottom at every width, and both consume `--cookie-banner-height`.
    // Where the bar is not mounted (immersive routes) the notice is 72 px higher than it needs to be, over the page.
    <div
      role="status"
      data-slot="offline-indicator"
      className={cn(
        'pointer-events-none fixed left-0 right-0 z-50 px-4',
        position === 'top'
          ? 'top-0'
          : 'bottom-[calc(var(--size-mobile-nav-height,4.5rem)+var(--cookie-banner-height,0px))] md:bottom-[var(--cookie-banner-height,0px)]',
        className
      )}
    >
      <AnimatePresence>
        {showBanner && content && (
          <motion.div
            initial={{ opacity: 0, y: position === 'top' ? -20 : 20 }}
            animate={{ opacity: 1, y: 0 }}
            exit={{ opacity: 0, y: position === 'top' ? -20 : 20 }}
            transition={{ duration: 0.2 }}
            data-testid="offline-indicator-notice"
            className={cn(
              'pointer-events-auto mx-auto max-w-md rounded-lg border border-l-4 border-border bg-popover px-4 py-3 text-popover-foreground shadow-lg',
              position === 'bottom' ? 'mb-4' : 'mt-4',
              variantStyles[content.variant]
            )}
          >
            <div className="flex items-center justify-between gap-3">
              <div className="flex items-center gap-3">
                {content.icon}
                <div className="flex flex-col">
                  <span className="text-sm font-medium">{content.message}</span>
                  <span
                    data-testid="offline-indicator-detail"
                    className="text-xs text-muted-foreground"
                  >
                    {content.subMessage}
                  </span>
                </div>
              </div>

              {/* Sync button */}
              {isOnline && count > 0 && !syncing && (
                <Button
                  variant="ghost"
                  size="sm"
                  onClick={handleSync}
                  className="h-11 min-w-11 px-3 text-current hover:bg-muted"
                >
                  <RefreshCw className="h-4 w-4 mr-1" aria-hidden="true" />
                  {t('pwa.offlineIndicator.sync')}
                </Button>
              )}
            </div>
          </motion.div>
        )}
      </AnimatePresence>
    </div>
  );
}

export default OfflineIndicator;
