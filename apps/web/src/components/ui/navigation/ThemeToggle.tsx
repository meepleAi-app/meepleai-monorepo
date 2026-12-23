'use client';

/**
 * ThemeToggle Component - Issue #2965 Wave 1
 *
 * Theme toggle button for switching between light and dark modes.
 * Uses next-themes for theme management with icons for visual feedback.
 *
 * Features:
 * - Visual indicators (Sun/Moon icons)
 * - Smooth transitions
 * - Accessible (keyboard + screen reader)
 * - Mobile-friendly
 *
 * Usage:
 * - TopNav user dropdown
 * - Mobile settings menu
 * - Admin dashboard header
 */

import { useCallback, useEffect, useState } from 'react';

import { Moon, Sun } from 'lucide-react';
import { useTheme } from 'next-themes';

import { Button } from '@/components/ui/primitives/button';
import { useTranslation } from '@/hooks/useTranslation';

export interface ThemeToggleProps {
  /** Show as icon button (default) or with label */
  showLabel?: boolean;
  /** Size variant */
  size?: 'sm' | 'md' | 'lg';
  /** Custom className */
  className?: string;
}

/**
 * The binary light/dark switch, without any markup: the one place that reads and sets the theme.
 *
 * `ThemeToggle` renders it as a button; the avatar menu renders it as a menu item, so the keyboard
 * reaches it (a button nested in a menu item is invalid, and Radix keeps Tab and the arrow keys on
 * the items). Both toggle through here, so there is one source of truth for the theme.
 */
export function useThemeToggle() {
  const { theme, setTheme } = useTheme();
  // #5487: the words come from the catalogue, as the rest of the menus; they were Italian in any language.
  const { t } = useTranslation();
  const [mounted, setMounted] = useState(false);

  // Avoid hydration mismatch - theme is only available on client
  useEffect(() => {
    setMounted(true);
  }, []);

  const isDark = theme === 'dark';

  const toggle = useCallback(() => {
    setTheme(isDark ? 'light' : 'dark');
  }, [isDark, setTheme]);

  return {
    mounted,
    isDark,
    toggle,
    /** What the control does: the accessible name of whatever renders it. */
    actionLabel: isDark
      ? t('navigation.me.themeSwitchToLight')
      : t('navigation.me.themeSwitchToDark'),
    /** The theme it switches to, as a short word. */
    nextLabel: isDark ? t('navigation.me.themeLight') : t('navigation.me.themeDark'),
    /** The name of the setting, while the theme is not known yet. */
    themeLabel: t('navigation.me.theme'),
  };
}

export function ThemeToggle({ showLabel = false, size = 'md', className }: ThemeToggleProps) {
  const { mounted, isDark, toggle, actionLabel, nextLabel, themeLabel } = useThemeToggle();

  if (!mounted) {
    // Return placeholder button during SSR to prevent layout shift
    return (
      <Button
        variant="ghost"
        size={size === 'sm' ? 'sm' : size === 'lg' ? 'lg' : 'icon'}
        className={className}
        aria-label={themeLabel}
        disabled
      >
        <Sun className="h-5 w-5" />
        {showLabel && <span className="ml-2">{themeLabel}</span>}
      </Button>
    );
  }

  return (
    <Button
      variant="ghost"
      size={size === 'sm' ? 'sm' : size === 'lg' ? 'lg' : 'icon'}
      onClick={toggle}
      className={className}
      aria-label={actionLabel}
      title={actionLabel}
    >
      {isDark ? (
        <Sun className="h-5 w-5 text-amber-400" />
      ) : (
        <Moon className="h-5 w-5 text-foreground" />
      )}
      {showLabel && <span className="ml-2 text-sm font-medium">{nextLabel}</span>}
    </Button>
  );
}
