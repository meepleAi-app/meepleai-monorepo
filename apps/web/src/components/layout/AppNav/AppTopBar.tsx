'use client';

import { ChevronDown, Menu } from 'lucide-react';
import Link from 'next/link';
import { usePathname } from 'next/navigation';

import { SearchPill } from '@/components/layout/AppNav/SearchPill';
import { UserMenuDropdown } from '@/components/layout/UserMenuDropdown';
import { BrandMark } from '@/components/ui/brand';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from '@/components/ui/navigation/dropdown-menu';
import { Button } from '@/components/ui/primitives/button';
import { ME_MORE_LINKS, PRIMARY_SECTIONS, activeSection, linksForRole } from '@/config/navigation';
import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import { useTranslation } from '@/hooks/useTranslation';
import { cn } from '@/lib/utils';

interface AppTopBarProps {
  /** Admin shell: hide the user-shell primary links (admin nav lives in the sidebar) + show Admin badge. */
  adminMode?: boolean;
  /** Admin shell: opens the admin drawer on the md–lg range (where the sidebar is hidden). */
  onMenuClick?: () => void;
  className?: string;
}

/**
 * Desktop/tablet top bar (#5464, stage 4).
 * Logo (→ /library) + the three sections (Giochi, Serate, Tu) + «Altro» with the less frequent
 * links (role-filtered) + search + the avatar menu.
 * Hidden below `md` — mobile uses {@link MobileTopBar} + {@link MobileBottomBar}.
 *
 * The game in progress is not here: it gets its own full-width bar, not a pill in this one.
 */
export function AppTopBar({ adminMode, onMenuClick, className }: AppTopBarProps) {
  const pathname = usePathname();
  const { t } = useTranslation();
  const { data: user } = useCurrentUser();

  const current = activeSection(pathname);
  const moreLinks = linksForRole(ME_MORE_LINKS, user?.role);

  return (
    <header
      data-testid="app-top-bar"
      className={cn(
        'sticky top-0 z-40 hidden h-14 items-center gap-4 border-b px-5 md:flex',
        className
      )}
      style={{
        backdropFilter: 'blur(12px)',
        WebkitBackdropFilter: 'blur(12px)',
        background: 'var(--glass-bg)',
        borderColor: 'var(--border)',
      }}
    >
      {/* Admin: hamburger for the md–lg range where the sidebar is hidden */}
      {adminMode && onMenuClick && (
        <Button
          variant="ghost"
          size="icon"
          aria-label="Menu navigazione"
          onClick={onMenuClick}
          className="shrink-0 lg:hidden"
        >
          <Menu className="h-5 w-5" />
        </Button>
      )}

      {/* Logo */}
      <Link href="/library" aria-label="MeepleAI" className="flex shrink-0 items-center">
        <BrandMark variant="full" size="sm" adminBadge={adminMode} />
      </Link>

      {/* The three sections + overflow (user shell only) */}
      {!adminMode && (
        <nav aria-label="Navigazione principale" className="flex items-center gap-0.5">
          {PRIMARY_SECTIONS.map(section => {
            const active = section.id === current;
            return (
              <Link
                key={section.id}
                href={section.href}
                data-testid={section.testId}
                aria-current={active ? 'page' : undefined}
                className={cn(
                  'rounded-[10px] px-3 py-1.5 text-[13px] font-bold transition-colors',
                  active
                    ? 'bg-entity-game/10 text-entity-game-text'
                    : 'text-foreground/70 hover:bg-muted hover:text-foreground'
                )}
              >
                {t(section.labelKey)}
              </Link>
            );
          })}

          {moreLinks.length > 0 && (
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <button
                  type="button"
                  data-testid="app-top-bar-overflow"
                  className="flex items-center gap-1 rounded-[10px] px-3 py-1.5 text-[13px] font-bold text-foreground/70 transition-colors hover:bg-muted hover:text-foreground"
                >
                  {t('navigation.me.more')}
                  <ChevronDown className="h-3.5 w-3.5" />
                </button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="start" className="w-56">
                {moreLinks.map(link => {
                  const Icon = link.icon;
                  return (
                    <DropdownMenuItem key={link.id} asChild>
                      <Link
                        href={link.href}
                        data-testid={link.testId}
                        className="flex cursor-pointer items-center gap-2"
                      >
                        <Icon className="h-4 w-4" />
                        <span>{t(link.labelKey)}</span>
                      </Link>
                    </DropdownMenuItem>
                  );
                })}
              </DropdownMenuContent>
            </DropdownMenu>
          )}
        </nav>
      )}

      <div className="flex-1" />

      {/* Issue #2320 — D5 search slot trigger. Click dispatches a window
          event that the CommandPalette host in `providers.tsx` listens for.
          Keyboard shortcut (Cmd/Ctrl+K) is wired in `useGlobalKeyboardShortcuts`
          and opens the same modal. Visible in both user and admin shells. */}
      <SearchPill />

      <UserMenuDropdown variant="pill" />
    </header>
  );
}
