'use client';

import { Bell, Menu } from 'lucide-react';
import Link from 'next/link';
import { usePathname } from 'next/navigation';

import { Button } from '@/components/ui/primitives/button';
import { PRIMARY_SECTIONS, activeSection } from '@/config/navigation';
import { useTranslation } from '@/hooks/useTranslation';
import { cn } from '@/lib/utils';
import { selectUnreadCount, useNotificationStore } from '@/stores/notification/store';

/**
 * #5487: the class for the h1 of a page whose title this bar already shows, the root page of a section (`/library`,
 * `/game-nights`, `/me`). On the phone one title row is visible, the bar's; the h1 stays in the document, out of view,
 * so screen readers and the route announcer still find it. The breakpoint is the bar's: it is hidden from `md` up,
 * and there the h1 is the only title again.
 */
export const SHOWN_BY_MOBILE_TOP_BAR = 'max-md:sr-only';

interface MobileTopBarProps {
  /** Open the admin navigation drawer (☰). Used only with `adminMode`. */
  onHamburgerClick?: () => void;
  /** Admin shell: forces the title to "Admin" and shows the ☰ that opens the admin drawer. */
  adminMode?: boolean;
  className?: string;
}

/**
 * Mobile top bar: contextual page title + 🔔. Hidden at `md` and above — desktop uses
 * {@link AppTopBar}.
 *
 * #5464: a user's phone has no ☰ menu — the three sections are in the bottom bar and the
 * rest is under «Tu». The ☰ stays only in the admin shell (`adminMode`), where it opens
 * `AdminSideDrawer`.
 */
export function MobileTopBar({ onHamburgerClick, adminMode, className }: MobileTopBarProps) {
  const pathname = usePathname();
  const { t } = useTranslation();
  const unreadCount = useNotificationStore(selectUnreadCount);

  // Contextual title = label of the primary section the page belongs to.
  const currentId = activeSection(pathname);
  const currentSection = PRIMARY_SECTIONS.find(section => section.id === currentId);
  const title = adminMode ? 'Admin' : currentSection ? t(currentSection.labelKey) : 'MeepleAI';

  return (
    <header
      data-testid="mobile-top-bar"
      className={cn(
        'sticky top-0 z-40 flex h-14 items-center gap-2 border-b px-3 md:hidden',
        className
      )}
      style={{
        backdropFilter: 'blur(12px)',
        WebkitBackdropFilter: 'blur(12px)',
        background: 'var(--glass-bg)',
        borderColor: 'var(--border)',
      }}
    >
      {adminMode && (
        <Button
          variant="ghost"
          size="icon"
          aria-label="Menu navigazione"
          onClick={onHamburgerClick}
          className="shrink-0"
        >
          <Menu className="h-5 w-5" />
        </Button>
      )}

      {/* Centred between the ☰ and the 🔔 in the admin shell; with no ☰ the title starts the bar. */}
      <div
        className={cn('flex-1 truncate text-sm font-bold', adminMode ? 'text-center' : 'text-left')}
      >
        {title}
      </div>

      <Link
        href="/notifications"
        aria-label="Notifiche"
        data-testid="mobile-top-bar-notifications"
        className="relative inline-flex h-9 w-9 shrink-0 items-center justify-center rounded-md text-foreground transition-colors hover:bg-muted focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2"
      >
        <Bell className="h-5 w-5" />
        {unreadCount > 0 && (
          <span className="absolute -right-0.5 -top-0.5 flex h-4 min-w-[1rem] items-center justify-center rounded-full bg-destructive px-1 text-[9px] font-bold text-destructive-foreground">
            {unreadCount > 9 ? '9+' : unreadCount}
          </span>
        )}
      </Link>
    </header>
  );
}
