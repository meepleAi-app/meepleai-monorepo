/**
 * Navigation configuration — the single source of truth for the signed-in app.
 *
 * - `PRIMARY_SECTIONS`: the three primary sections (Giochi · Serate · Tu). The top bar
 *   (`AppTopBar`) and the phone tab bar (`MobileBottomBar`) both read it (#5464).
 * - `ME_DAILY_LINKS` / `ME_MORE_LINKS`: what lives under «Tu» on the phone and under «Altro»
 *   and the avatar menu on desktop, filtered per role with `linksForRole`.
 *
 * The older flat list of destinations (`UNIFIED_NAV_ITEMS`) and the ActionBar helpers that
 * hung off it were retired with the old navigation in #5464.
 */

import {
  Bell,
  BookOpen,
  CalendarDays,
  Clock,
  Dices,
  Globe,
  Heart,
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

// ---------------------------------------------------------------------------
// Tre sezioni primarie (#5464, tappa 4): Giochi, Serate, Tu.
//
// Sono la navigazione primaria: la barra in alto (`AppTopBar`) e le schede in
// basso (`MobileBottomBar`) le mostrano entrambe. Ciò che non è una sezione sta
// sotto «Tu» (telefono) o sotto «Altro» e nel menu dell'avatar (desktop).
// Le etichette sono chiavi i18n, non testo: chi le mostra le risolve con
// `useTranslation`.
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
