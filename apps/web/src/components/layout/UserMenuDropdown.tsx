'use client';

import { LogOut, Moon, Sun, UserIcon } from 'lucide-react';
import Link from 'next/link';

import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/navigation/dropdown-menu';
import { useThemeToggle } from '@/components/ui/navigation/ThemeToggle';
import { Button } from '@/components/ui/primitives/button';
import { ME_DAILY_LINKS } from '@/config/navigation';
import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import { useLogout } from '@/hooks/useLogout';
import { useNavigationItems } from '@/hooks/useNavigationItems';
import { useTranslation } from '@/hooks/useTranslation';
import { useNotificationStore, selectUnreadCount } from '@/stores/notification/store';

interface UserMenuDropdownProps {
  /** Trigger style: 'icon' (default, avatar-only button) or 'pill' (avatar + name, sp4 top bar). */
  variant?: 'icon' | 'pill';
}

/**
 * The avatar menu (#5464, stage 4), in this order:
 * a header with name and email (→ /profile), `ME_DAILY_LINKS` (the unread count on the
 * notifications as before), the theme, «Esci».
 *
 * Editor and Admin are not here: the desktop top bar lists them under «Altro».
 */
export function UserMenuDropdown({ variant = 'icon' }: UserMenuDropdownProps = {}) {
  const { t } = useTranslation();
  const { isAuthLoading, isAuthenticated } = useNavigationItems();
  const { data: user } = useCurrentUser();
  const { logout, isPending: isLoggingOut } = useLogout();
  const theme = useThemeToggle();
  const unreadCount = useNotificationStore(selectUnreadCount);

  const userInitial =
    user?.displayName?.charAt(0).toUpperCase() || user?.email?.charAt(0).toUpperCase() || 'U';

  if (isAuthLoading) {
    return (
      <div className="flex items-center" data-testid="user-menu-loading">
        <div className="w-8 h-8 rounded-full bg-muted animate-pulse" />
      </div>
    );
  }

  if (!isAuthenticated || !user) {
    return (
      <Link href="/login">
        <Button variant="default" size="sm">
          {t('navigation.login')}
        </Button>
      </Link>
    );
  }

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        {variant === 'pill' ? (
          <button
            type="button"
            aria-label="User menu"
            data-testid="user-menu-trigger"
            className="flex items-center gap-2 rounded-full border border-border bg-card px-2.5 py-1 text-sm font-semibold text-foreground transition-colors hover:bg-muted focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2"
          >
            <span className="flex h-6 w-6 items-center justify-center rounded-full bg-primary/20 text-xs font-bold text-primary">
              {userInitial}
            </span>
            <span className="max-w-[10rem] truncate">{user.displayName || 'Utente'}</span>
          </button>
        ) : (
          <Button
            variant="ghost"
            size="icon"
            aria-label="User menu"
            data-testid="user-menu-trigger"
          >
            {user.displayName ? (
              <div className="w-8 h-8 rounded-full bg-primary/20 flex items-center justify-center">
                <span className="text-sm font-semibold text-primary">{userInitial}</span>
              </div>
            ) : (
              <UserIcon className="h-5 w-5" />
            )}
          </Button>
        )}
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-56">
        <DropdownMenuItem asChild data-testid="profile-menu-item">
          <Link
            href="/profile"
            className="flex w-full min-w-0 cursor-pointer flex-col items-start gap-1"
          >
            <span className="block max-w-full truncate text-sm font-medium leading-none">
              {user.displayName || 'Utente'}
            </span>
            <span className="block max-w-full truncate text-xs leading-none text-muted-foreground">
              {user.email}
            </span>
          </Link>
        </DropdownMenuItem>

        <DropdownMenuSeparator />

        {ME_DAILY_LINKS.map(link => {
          const Icon = link.icon;
          const showUnread = link.id === 'notifications' && unreadCount > 0;
          return (
            <DropdownMenuItem key={link.id} asChild data-testid={`${link.id}-menu-item`}>
              <Link
                href={link.href}
                className="flex w-full cursor-pointer items-center justify-between"
              >
                <span className="flex items-center gap-2">
                  <Icon className="h-4 w-4" />
                  <span>{t(link.labelKey)}</span>
                </span>
                {showUnread && (
                  <span className="text-xs bg-destructive text-destructive-foreground px-1.5 py-0.5 rounded-full min-w-[1.25rem] text-center">
                    {unreadCount > 9 ? '9+' : unreadCount}
                  </span>
                )}
              </Link>
            </DropdownMenuItem>
          );
        })}

        <DropdownMenuSeparator />

        {/* A menu item, not a button inside the menu: Radix moves focus between items with the
            arrow keys and swallows Tab, so only an item is reachable from the keyboard. Enter and
            Space run `onSelect`; preventDefault keeps the menu open, so the change can be seen. */}
        <DropdownMenuItem
          data-testid="theme-menu-item"
          aria-label={theme.actionLabel}
          onSelect={event => {
            event.preventDefault();
            theme.toggle();
          }}
          className="flex cursor-pointer items-center justify-between gap-2"
        >
          <span className="flex items-center gap-2">
            {theme.isDark ? <Sun className="h-4 w-4" /> : <Moon className="h-4 w-4" />}
            <span>{t('navigation.me.theme')}</span>
          </span>
          {/* The theme as it is now, from i18n, like the «Tema» row of /me (#5464, ruling 20): «Scuro» in a light
              theme read as «the theme is dark». The item's name says what a click does («Attiva tema scuro»).
              Before mount the theme is not known: no value. */}
          {theme.mounted ? (
            <span data-testid="theme-menu-value" className="text-xs text-muted-foreground">
              {theme.isDark ? t('navigation.me.themeDark') : t('navigation.me.themeLight')}
            </span>
          ) : null}
        </DropdownMenuItem>

        <DropdownMenuSeparator />

        <DropdownMenuItem
          onClick={logout}
          disabled={isLoggingOut}
          className="flex items-center gap-2 cursor-pointer text-destructive-text focus:text-destructive-text"
          data-testid="logout-menu-item"
        >
          <LogOut className="h-4 w-4" />
          <span>{isLoggingOut ? t('navigation.loggingOut') : t('navigation.logout')}</span>
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}
