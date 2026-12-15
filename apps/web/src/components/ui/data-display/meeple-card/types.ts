import type { ReactNode } from 'react';

import type { ManaPip } from './parts/ManaPips';

// 10 entity types (#1929 WP2: added 'gameNightEvent' for cascade drawer flow)
export type MeepleEntityType =
  | 'game'
  | 'player'
  | 'session'
  | 'agent'
  | 'kb'
  | 'chat'
  | 'event'
  | 'toolkit'
  | 'tool'
  | 'gameNightEvent';

// 5 variants
export type MeepleCardVariant = 'grid' | 'list' | 'compact' | 'featured' | 'hero';

export interface MeepleCardMetadata {
  icon?: ReactNode;
  label: string;
  value?: string;
}

export interface MeepleCardAction {
  icon: ReactNode;
  label: string;
  onClick: () => void;
  variant?: 'default' | 'primary' | 'danger';
  disabled?: boolean;
}

export type CardStatus =
  | 'owned'
  | 'wishlist'
  | 'active'
  | 'idle'
  | 'archived'
  | 'processing'
  | 'indexed'
  | 'failed'
  | 'inprogress'
  | 'setup'
  | 'completed'
  | 'paused';

export interface ConnectionItem {
  id: string;
  label: string;
  href: string;
}

export interface ConnectionChipProps {
  entityType: MeepleEntityType;
  count?: number;
  items?: ConnectionItem[];
  size?: 'sm' | 'md';
  showLabel?: boolean;
  label?: string;
  onCreate?: () => void;
  createLabel?: string;
  /** Click handler for chip activation. Lower precedence than items (popover) and onCreate; higher precedence than href. When both `onClick` and `href` are provided, the chip renders as a Link and onClick fires on left-click while href preserves middle-click semantics. */
  onClick?: () => void;
  href?: string;
  colorOverride?: string;
  disabled?: boolean;
  loading?: boolean;
  /**
   * Optional icon node to render instead of the default Lucide icon for `entityType`.
   */
  iconOverride?: import('react').ReactNode;
}

export interface CoverLabel {
  text: string;
  color?: string;
}

export interface MeepleCardProps {
  entity: MeepleEntityType;
  title: string;
  variant?: MeepleCardVariant;
  id?: string;
  subtitle?: string;
  imageUrl?: string;
  /**
   * UTF-8 emoji shown in the squat-band cover mode (when `imageUrl` is absent).
   * Falls back to `entityIcon[entity]` when omitted.
   * Example: 🎲 for game, 🎯 for session, 🤖 for agent.
   * Naming endorses existing FE convention (Toolkit.coverEmoji, play-records StatsHero.tsx:137).
   */
  coverEmoji?: string;
  /**
   * Semantic heading level for the card's title element (2, 3, or 4).
   * Default: 3 for the title-bearing variants (GridCard/ListCard/FeaturedCard/HeroCard).
   *
   * Pass `headingLevel={2}` when this card is rendered in a grid below an
   * `<h1>` hero — without this, axe-core flags `heading-order` (h1→h3 jump
   * skipping h2). See #1842 spec for the audit of 20 grid-below-hero
   * consumer surfaces that need `headingLevel={2}`.
   */
  headingLevel?: 2 | 3 | 4;
  rating?: number;
  ratingMax?: number;
  metadata?: MeepleCardMetadata[];
  /**
   * Render a small entity badge ABOVE the title (currently HeroCard only).
   * Mockup parity: `sp3-shared-game-detail.jsx` GameHero block — pill like
   * "🎲 GIOCO" / "🃏 SESSIONE" gives the reader a fast type signal before
   * the title. Opt-in so existing consumers keep their current rendering.
   */
  showEntityLabel?: boolean;
  /**
   * Display text for the entity badge (e.g. "Gioco", "Sessione"). When
   * omitted but `showEntityLabel` is true, the badge is hidden — callers
   * must pass the user-facing localized label explicitly to keep the design
   * system locale-agnostic.
   */
  entityLabel?: string;
  tags?: string[];
  status?: CardStatus;
  badge?: string;
  coverLabels?: CoverLabel[];
  actions?: MeepleCardAction[];
  manaPips?: ManaPip[];
  connections?: ConnectionChipProps[];
  connectionsVariant?: 'footer' | 'inline' | 'auto';
  onClick?: () => void;
  /**
   * Accessible name for the card root when `onClick` makes it interactive
   * (`role="button"`). Overrides the implicit name derived from the
   * rendered title/subtitle text — use when a screen-reader-only label
   * ("Open game detail {name}") is clearer than the visible title alone.
   * Currently honored by ListCard only; other variants ignore it.
   */
  ariaLabel?: string;
  /**
   * Issue #2858 (C1) — when present, the card root renders as a Next.js
   * `<Link href prefetch>` instead of a `<div role="button">`, giving real
   * anchor semantics (prefetch, middle-click / open-in-new-tab, native
   * keyboard focus, SEO) to navigable display cards on public routes.
   * Currently honored by GridCard and ListCard (#5367).
   */
  href?: string;
  flippable?: boolean;
  flipBackContent?: ReactNode;
  flipTrigger?: 'card' | 'button';
  draggable?: boolean;
  showQuickActions?: boolean;
  onWishlistToggle?: () => void;
  onDragStart?: () => void;
  onDragEnd?: () => void;
  className?: string;
  customColor?: string;
  /** Optional test id forwarded to the root wrapper element. */
  'data-testid'?: string;
  /**
   * Issue #3470 Slice 1d-c — optional cover-edit affordance (admin only) rendered
   * OUTSIDE the card's anchor/button root (to avoid axe nested-interactive) over the
   * cover. Currently honored by GridCard only. When omitted the card renders unchanged,
   * so existing consumers are unaffected.
   */
  coverEditSlot?: ReactNode;
  /**
   * #5081 — optional actions menu (e.g. Edit, Propose, Delete on a private game), rendered like
   * `coverEditSlot`: OUTSIDE the card's anchor/button root, so it is a real control without axe
   * nested-interactive. It replaces the decorative `MenuPlaceholder`. Currently honored by GridCard and by
   * ListCard (#5367), which sets it over the right end of the row.
   * `actions` + `showQuickActions` render the hover-only quick actions INSIDE the root instead.
   */
  actionsSlot?: ReactNode;
  /** #3611 — punto focale del crop, inoltrato a `Cover`. Assente = comportamento invariato. */
  coverFocal?: { x: number; y: number };
  /**
   * Issue #1823 Wave 3 M14 — license + attribution metadata for the cover
   * image. Renders a small footer chip under the title when present
   * (typically Wikidata-sourced covers per ADR DEC-3c whitelist).
   *
   * Surface depends on variant: GridCard/ListCard/CompactCard render an
   * inline `<small>` line; HeroCard/FeaturedCard get a more prominent
   * footer-row treatment. Variants that explicitly opt-out are responsible
   * for omitting the prop on their consumers.
   */
  attribution?: CoverAttribution;
  /**
   * Issue #2055 Phase G AC-G6 / epic #3470 Slice 3b — the WINNING cover source's
   * license + attribution (Wikidata or admin-attested Manual) rendered as a
   * plain-text footer beneath the card. Activated only for
   * `entity === 'game'`. All three fields are optional so the footer
   * gracefully degrades; when `coverLicense` is null/undefined the
   * footer renders nothing. BE strips HTML upstream per DEC-G6-1 LOCKED
   * 2026-06-20 — render as plain text only, do NOT use
   * `dangerouslySetInnerHTML`.
   */
  coverLicense?: string | null;
  coverAttribution?: string | null;
  coverSourceUrl?: string | null;
}

/**
 * Issue #1823 Wave 3 M14 — minimal license/attribution payload for cover
 * imagery sourced from external providers (Wikidata Commons, BGG, etc.).
 * All three fields are optional so the chip degrades gracefully when only
 * a subset is known.
 */
export interface CoverAttribution {
  /** Plain-text author / artist credit (e.g. "John Doe"). */
  author?: string | null;
  /** Whitelisted license identifier (e.g. "CC BY-SA 4.0"). */
  license?: string | null;
  /** Canonical source URL — rendered as a `target="_blank"` link on the license tag. */
  sourceUrl?: string | null;
}

export interface Carousel3DProps {
  cards: MeepleCardProps[];
  activeIndex?: number;
  onNavigate?: (index: number) => void;
  className?: string;
}
