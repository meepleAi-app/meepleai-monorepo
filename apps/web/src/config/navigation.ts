/**
 * Unified Navigation Configuration
 * Single source of truth for ALL navigation items across the app.
 *
 * Replaces 5 divergent NAV_ITEMS definitions:
 * - config/navigation.ts (ActionBar) — this file
 * - components/layout/UnifiedHeader.tsx (desktop header)
 * - components/layout/Navbar/Navbar.tsx (old desktop nav)
 * - components/layout/Navbar/HamburgerMenu.tsx (old mobile menu)
 * - components/layout/BottomNav.tsx (removed)
 *
 * Consumers should use the `useNavigationItems` hook, NOT import directly.
 */

import {
  Bell,
  BookOpen,
  Brain,
  Calendar,
  CalendarDays,
  Clock,
  Dices,
  Globe,
  Heart,
  LayoutDashboard,
  Library,
  type LucideIcon,
  MessageSquare,
  PenTool,
  Settings,
  ShieldIcon,
  User,
  Users2,
  Wrench,
} from 'lucide-react';

import { canUseEditor, isAdminRole } from '@/lib/utils/roles';

import type { UnifiedNavItem, UnifiedNavSubItem, NavItemVisibility } from './navigation.types';

// Re-export types for backward compatibility
export type { UnifiedNavItem, UnifiedNavSubItem, NavItemVisibility };

/**
 * Legacy NavItem type for backward compatibility with ActionBar.
 * New code should use UnifiedNavItem via useNavigationItems hook.
 */
export interface NavItem {
  id: string;
  href: string;
  icon: string;
  label: string;
  ariaLabel: string;
  priority: number;
  testId: string;
  activePattern?: RegExp;
}

/**
 * Unified navigation items — single source of truth.
 *
 * | id        | label     | priority | visibility   | note                     |
 * |-----------|-----------|----------|-------------|--------------------------|
 * | welcome       | Welcome   | 0        | anonOnly    | landing page only        |
 * | library       | Libreria  | 2        | authOnly    | Hub landing              |
 * | chat          | Chat      | 3        | authOnly    |                          |
 * | notifications | Notifiche | 4        | authOnly    | hideFromMainNav          |
 * | game-nights   | Serate    | 5        | authOnly    |                          |
 * | profile       | Profilo   | 6        | authOnly    |                          |
 * | sessions      | Sessioni  | 8        | authOnly    |                          |
 */
/** Unified navigation items — single source of truth */
export const UNIFIED_NAV_ITEMS: UnifiedNavItem[] = [
  {
    id: 'welcome',
    href: '/',
    icon: LayoutDashboard,
    iconName: 'layout-dashboard',
    label: 'Welcome',
    ariaLabel: 'Navigate to welcome page',
    priority: 0,
    testId: 'nav-welcome',
    activePattern: /^\/$/,
    visibility: { anonOnly: true },
  },
  {
    id: 'dashboard',
    href: '/dashboard',
    icon: LayoutDashboard,
    iconName: 'layout-dashboard',
    label: 'Dashboard',
    ariaLabel: 'Navigate to dashboard',
    priority: 1,
    testId: 'nav-dashboard',
    activePattern: /^\/dashboard$/,
    visibility: { authOnly: true },
  },
  {
    id: 'library',
    href: '/library',
    icon: BookOpen,
    iconName: 'book-open',
    label: 'Libreria',
    ariaLabel: 'Navigate to your game library',
    priority: 2,
    testId: 'nav-library',
    activePattern: /^\/library/,
    visibility: { authOnly: true },
  },
  {
    id: 'chat',
    href: '/chat',
    icon: MessageSquare,
    iconName: 'message-square',
    label: 'Chat',
    ariaLabel: 'Navigate to chat history',
    priority: 3,
    testId: 'nav-chat',
    activePattern: /^\/chat/,
    visibility: { authOnly: true },
  },
  {
    id: 'notifications',
    href: '/notifications',
    icon: Bell,
    iconName: 'bell',
    label: 'Notifiche',
    ariaLabel: 'Navigate to notifications',
    priority: 4,
    testId: 'nav-notifications',
    activePattern: /^\/notifications/,
    visibility: { authOnly: true },
    hideFromMainNav: true,
  },
  {
    id: 'game-nights',
    href: '/game-nights',
    icon: Calendar,
    iconName: 'calendar',
    label: 'Serate',
    ariaLabel: 'Navigate to game nights',
    priority: 5,
    testId: 'nav-game-nights',
    activePattern: /^\/game-nights/,
    visibility: { authOnly: true },
  },
  {
    id: 'profile',
    href: '/profile',
    icon: User,
    iconName: 'user',
    label: 'Profilo',
    ariaLabel: 'Navigate to your profile',
    priority: 6,
    testId: 'nav-profile',
    activePattern: /^\/profile/,
    visibility: { authOnly: true },
    hideFromMainNav: true,
  },
  {
    id: 'sessions',
    href: '/sessions',
    icon: Calendar,
    iconName: 'calendar',
    label: 'Sessioni',
    ariaLabel: 'Navigate to play sessions',
    priority: 8,
    testId: 'nav-sessions',
    activePattern: /^\/sessions/,
    visibility: { authOnly: true },
    group: 'strumenti',
  },
  {
    id: 'play-records',
    href: '/play-records',
    icon: Clock,
    iconName: 'clock',
    label: 'Sessioni recenti',
    ariaLabel: 'Navigate to recent play records',
    priority: 9,
    testId: 'nav-play-records',
    activePattern: /^\/play-records/,
    visibility: { authOnly: true },
    group: 'strumenti',
  },
  {
    id: 'players',
    href: '/players',
    icon: Users2,
    iconName: 'users-2',
    label: 'Giocatori',
    ariaLabel: 'Navigate to players list',
    priority: 10,
    testId: 'nav-players',
    activePattern: /^\/players/,
    visibility: { authOnly: true },
    group: 'strumenti',
  },
  {
    id: 'knowledge-base',
    href: '/knowledge-base',
    icon: Brain,
    iconName: 'brain',
    label: 'Knowledge Base',
    ariaLabel: 'Navigate to knowledge base',
    priority: 11,
    testId: 'nav-knowledge-base',
    activePattern: /^\/knowledge-base/,
    visibility: { authOnly: true },
    group: 'strumenti',
  },
  {
    id: 'admin',
    href: '/admin',
    icon: ShieldIcon,
    iconName: 'shield',
    label: 'Admin Hub',
    ariaLabel: 'Navigate to admin hub',
    priority: 12,
    testId: 'nav-admin',
    activePattern: /^\/admin/,
    visibility: { authOnly: true, minRole: 'admin' },
    group: 'admin',
  },
  {
    id: 'hub',
    // Issue #2190: /hub/games was retired by Stage 3 #1026 + superseded by
    // /games multi-tab hub (Asse D P2 #1899, default tab=discover). Voice
    // renamed "Hub" → "Games" 2026-06-13 for semantic clarity; nav id stays
    // "hub" to preserve TOP_BAR_NAV_IDS / BOTTOM_TAB_NAV_IDS wiring.
    href: '/games',
    icon: Globe,
    iconName: 'globe',
    label: 'Games',
    ariaLabel: 'Esplora il catalogo community',
    priority: 13,
    testId: 'nav-hub',
    activePattern: /^\/(games|hub)/,
    visibility: { authOnly: true },
  },
  {
    id: 'toolkit',
    href: '/toolkit',
    icon: Wrench,
    iconName: 'wrench',
    label: 'Toolkit',
    ariaLabel: 'Vai ai toolkit di gioco',
    priority: 14,
    testId: 'nav-toolkit',
    activePattern: /^\/toolkit(\/|$)/,
    visibility: { authOnly: true },
    group: 'strumenti',
  },
  {
    id: 'editor',
    href: '/editor',
    icon: PenTool,
    iconName: 'pen-tool',
    // Issue #4138: l'etichetta diceva 'Editor Agenti' ma /editor e' l'editor
    // dei RuleSpec; la sotto-sezione delle proposte di tipologia e' uscita con
    // le tipologie, quindi il nome ora nominava una cosa inesistente.
    label: 'Editor Regole',
    ariaLabel: 'Editor delle regole di gioco',
    priority: 15,
    testId: 'nav-editor',
    activePattern: /^\/editor/,
    visibility: { authOnly: true, minRole: 'editor' },
    group: 'strumenti',
  },
];

// ---------------------------------------------------------------------------
// Helper functions
// ---------------------------------------------------------------------------

/**
 * Filter navigation items by authentication state and user role.
 */
export function filterNavItemsByRole(
  items: UnifiedNavItem[],
  options: {
    isAuthenticated: boolean;
    isAuthLoading?: boolean;
    userRole?: string | null;
  }
): UnifiedNavItem[] {
  const { isAuthenticated, isAuthLoading = false, userRole } = options;

  // While auth is loading, only show items with no auth restrictions
  if (isAuthLoading) {
    return items.filter(item => !item.visibility?.authOnly && !item.visibility?.anonOnly);
  }

  const roleLower = userRole?.toLowerCase() ?? '';

  return items.filter(item => {
    const vis = item.visibility;
    if (!vis) return true;

    // Auth-only: only for authenticated users
    if (vis.authOnly && !isAuthenticated) return false;
    // Anon-only: only for non-authenticated users
    if (vis.anonOnly && isAuthenticated) return false;

    // Role check
    if (vis.minRole) {
      const minRole = vis.minRole.toLowerCase();
      if (minRole === 'admin') {
        if (roleLower !== 'admin' && roleLower !== 'superadmin') return false;
      } else if (minRole === 'editor') {
        if (roleLower !== 'editor' && roleLower !== 'admin' && roleLower !== 'superadmin')
          return false;
      }
    }

    return true;
  });
}

/**
 * Get navigation items for a specific breakpoint (for ActionBar).
 * Returns items sorted by priority, limited to max for breakpoint.
 */
export function getNavItemsForBreakpoint(breakpoint: 'mobile' | 'tablet' | 'desktop'): NavItem[] {
  const max = MAX_NAV_ITEMS[breakpoint];
  return [...NAV_ITEMS].sort((a, b) => a.priority - b.priority).slice(0, max);
}

/**
 * Get overflow navigation items for a specific breakpoint.
 */
export function getOverflowNavItems(breakpoint: 'mobile' | 'tablet' | 'desktop'): NavItem[] {
  const max = MAX_NAV_ITEMS[breakpoint];
  return [...NAV_ITEMS].sort((a, b) => a.priority - b.priority).slice(max);
}

/**
 * Check if a route matches a unified navigation item.
 */
export function isUnifiedNavItemActive(item: UnifiedNavItem, pathname: string): boolean {
  if (item.activePattern) {
    return item.activePattern.test(pathname);
  }
  if (item.href === '/' || item.href === '/library') {
    return pathname === item.href;
  }
  return pathname.startsWith(item.href);
}

/**
 * Check if a route matches a legacy navigation item.
 */
export function isNavItemActive(item: NavItem, pathname: string): boolean {
  if (item.activePattern) {
    return item.activePattern.test(pathname);
  }
  if (item.href === '/' || item.href === '/library') {
    return pathname === item.href;
  }
  return pathname.startsWith(item.href);
}

/**
 * Get context action slots available for a breakpoint.
 */
export function getContextActionSlots(breakpoint: 'mobile' | 'tablet' | 'desktop'): number {
  return TOTAL_SLOTS[breakpoint] - MAX_NAV_ITEMS[breakpoint] - 1;
}

// ---------------------------------------------------------------------------
// Legacy constants for ActionBar backward compatibility
// ---------------------------------------------------------------------------

/**
 * Legacy NAV_ITEMS for ActionBar (string-based icons).
 * ActionBar uses icon name strings, not LucideIcon components.
 */
export const NAV_ITEMS: NavItem[] = UNIFIED_NAV_ITEMS.filter(
  item => item.visibility?.authOnly || !item.visibility
) // ActionBar only for auth users
  .filter(item => !item.visibility?.anonOnly)
  .filter(item => ['dashboard', 'library', 'catalog'].includes(item.id)) // ActionBar subset (3 items + central FAB)
  .map(item => ({
    id: item.id === 'dashboard' ? 'home' : item.id,
    href: item.href,
    icon: item.iconName,
    label: item.id === 'dashboard' ? 'Home' : item.label,
    ariaLabel: item.ariaLabel,
    priority: item.priority,
    testId: item.testId,
    activePattern: item.activePattern,
  }));

/**
 * Maximum visible navigation items per breakpoint (ActionBar).
 */
export const MAX_NAV_ITEMS = {
  mobile: 3,
  tablet: 5,
  desktop: 6,
} as const;

/**
 * Total slots available per breakpoint (ActionBar).
 */
export const TOTAL_SLOTS = {
  mobile: 6,
  tablet: 7,
  desktop: 8,
} as const;

// ---------------------------------------------------------------------------
// sp4 navbar surface placement — single source of truth for which items
// appear on which navbar surface, and in which order.
//
// Grafica: admin-mockups/design_files/sp4-dashboard.jsx (DesktopAuthNav /
// MobileBottomBar). Le superfici sono asimmetriche per design:
//   - desktop top-bar  → TOP_BAR_NAV_IDS
//   - mobile bottom-bar → BOTTOM_TAB_NAV_IDS
// Tutto ciò che non è in queste liste (né nel pill utente) confluisce
// nell'overflow: dropdown "Altro" su desktop, drawer ☰ su mobile.
// ---------------------------------------------------------------------------

/** Ordered ids shown in the desktop top-bar primary link row. */
export const TOP_BAR_NAV_IDS = ['dashboard', 'library', 'hub', 'sessions', 'toolkit'] as const;

/** Ordered ids shown as the fixed mobile bottom-bar tabs. */
export const BOTTOM_TAB_NAV_IDS = ['dashboard', 'library', 'hub', 'chat', 'profile'] as const;

/** Ids surfaced via the user-menu pill / bell — never in the top row or drawer body. */
export const USER_PILL_NAV_IDS = ['profile', 'notifications'] as const;

/** Per-surface label overrides (e.g. Dashboard → "Home" in the bottom bar). */
export const BOTTOM_TAB_LABEL_OVERRIDES: Record<string, string> = { dashboard: 'Home' };

/**
 * Return the items whose id is in `ids`, ordered to match `ids`.
 * Items not present in `items` (e.g. filtered out by role) are skipped.
 */
export function pickNavItemsByIds(
  items: UnifiedNavItem[],
  ids: readonly string[]
): UnifiedNavItem[] {
  return ids
    .map(id => items.find(item => item.id === id))
    .filter((item): item is UnifiedNavItem => item !== undefined);
}

// ---------------------------------------------------------------------------
// Tre sezioni primarie (#5464, tappa 4): Giochi, Serate, Tu.
//
// Sostituiscono la barra a cinque voci, le tab in basso e l'overflow «Altro».
// Le etichette sono chiavi i18n, non testo: chi le mostra le risolve con
// `useTranslation`. Le esportazioni vecchie qui sopra restano finché i
// consumatori non sono migrati.
// ---------------------------------------------------------------------------

export type PrimarySectionId = 'games' | 'nights' | 'me';

export interface PrimarySection {
  readonly id: PrimarySectionId;
  readonly href: string;
  /** Chiave i18n dell'etichetta (`navigation.sections.<id>`). */
  readonly labelKey: string;
  readonly icon: LucideIcon;
  readonly testId: string;
  /** Percorsi che accendono la sezione; vale per `pathname`, senza query. */
  readonly activePattern: RegExp;
}

/** Le sezioni, nell'ordine in cui compaiono nella barra. */
export const PRIMARY_SECTIONS: readonly PrimarySection[] = [
  {
    id: 'games',
    href: '/library',
    labelKey: 'navigation.sections.games',
    icon: Library,
    testId: 'nav-section-games',
    activePattern: /^\/(library|games|discover)(\/|$)/,
  },
  {
    id: 'nights',
    href: '/game-nights',
    labelKey: 'navigation.sections.nights',
    icon: CalendarDays,
    testId: 'nav-section-nights',
    activePattern: /^\/game-nights(\/|$)/,
  },
  {
    id: 'me',
    href: '/me',
    labelKey: 'navigation.sections.me',
    icon: User,
    testId: 'nav-section-me',
    activePattern:
      /^\/(me|chat|sessions|players|notifications|settings|profile|play-records|gamebook|toolkit|toolkits|editor)(\/|$)/,
  },
];

/** Un collegamento della pagina «Tu». */
export interface MeLink {
  readonly id: string;
  readonly href: string;
  /** Chiave i18n dell'etichetta (`navigation.me.<id>`; `playRecords` in camelCase). */
  readonly labelKey: string;
  readonly icon: LucideIcon;
  readonly testId: string;
  /** Ruolo minimo per vederlo; assente = tutti. */
  readonly minRole?: 'editor' | 'admin';
}

/** I collegamenti di ogni giorno, sempre in vista. */
export const ME_DAILY_LINKS: readonly MeLink[] = [
  {
    id: 'chat',
    href: '/chat',
    labelKey: 'navigation.me.chat',
    icon: MessageSquare,
    testId: 'nav-me-chat',
  },
  {
    id: 'sessions',
    href: '/sessions',
    labelKey: 'navigation.me.sessions',
    icon: Dices,
    testId: 'nav-me-sessions',
  },
  {
    id: 'players',
    href: '/players',
    labelKey: 'navigation.me.players',
    icon: Users2,
    testId: 'nav-me-players',
  },
  {
    id: 'notifications',
    href: '/notifications',
    labelKey: 'navigation.me.notifications',
    icon: Bell,
    testId: 'nav-me-notifications',
  },
  {
    id: 'settings',
    href: '/settings',
    labelKey: 'navigation.me.settings',
    icon: Settings,
    testId: 'nav-me-settings',
  },
];

/** I collegamenti meno frequenti, raccolti sotto «Altro». */
export const ME_MORE_LINKS: readonly MeLink[] = [
  {
    id: 'catalog',
    href: '/games',
    labelKey: 'navigation.me.catalog',
    icon: Globe,
    testId: 'nav-me-catalog',
  },
  {
    id: 'play-records',
    href: '/play-records',
    labelKey: 'navigation.me.playRecords',
    icon: Clock,
    testId: 'nav-me-play-records',
  },
  {
    id: 'wishlist',
    href: '/library/wishlist',
    labelKey: 'navigation.me.wishlist',
    icon: Heart,
    testId: 'nav-me-wishlist',
  },
  {
    id: 'gamebook',
    href: '/gamebook',
    labelKey: 'navigation.me.gamebook',
    icon: BookOpen,
    testId: 'nav-me-gamebook',
  },
  {
    id: 'toolkit',
    href: '/toolkit',
    labelKey: 'navigation.me.toolkit',
    icon: Wrench,
    testId: 'nav-me-toolkit',
  },
  {
    id: 'editor',
    href: '/editor',
    labelKey: 'navigation.me.editor',
    icon: PenTool,
    testId: 'nav-me-editor',
    minRole: 'editor',
  },
  {
    id: 'admin',
    href: '/admin/overview',
    labelKey: 'navigation.me.admin',
    icon: ShieldIcon,
    testId: 'nav-me-admin',
    minRole: 'admin',
  },
];

/**
 * La sezione primaria a cui appartiene un percorso, o `null` se nessuna
 * (per esempio `/admin`, che ha la sua barra).
 */
export function activeSection(pathname: string): PrimarySectionId | null {
  const section = PRIMARY_SECTIONS.find(candidate => candidate.activePattern.test(pathname));
  return section ? section.id : null;
}

/**
 * I collegamenti che un ruolo può vedere, nell'ordine dell'elenco.
 * Il ruolo si legge senza badare alle maiuscole: `editor` vale per editor,
 * admin e superadmin; `admin` per admin e superadmin.
 */
export function linksForRole(links: readonly MeLink[], role: string | null | undefined): MeLink[] {
  return links.filter(link => {
    if (link.minRole === 'admin') return isAdminRole(role);
    if (link.minRole === 'editor') return canUseEditor(role);
    return true;
  });
}
