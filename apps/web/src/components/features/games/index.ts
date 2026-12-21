/**
 * Wave B.1 (Issue #633) — library-view v2 component barrel.
 *
 * Re-exports the feature components of the `sp4-games-index` library mockup
 * that still exist, plus their public type contracts.
 *
 * NOTE (Issue #1521): these components were originally wired into the
 * `/games?tab=library` orchestrator (`GamesLibraryView`), which was removed when
 * `/games` was consolidated into a redirect to `/library`, and then into the
 * games tab of the `/library` hub (#1566). Since #5464 `/library` is the
 * `LibraryHome` («I miei giochi»): the filters, the results grid and the empty
 * state of that tab were removed with the hub. `GamesHero` and `GamesRecentRail`
 * stay shelf-ready.
 */

export { GamesHero } from '@/components/features/games/GamesHero';
export type {
  GamesHeroLabels,
  GamesHeroProps,
  GamesHeroStat,
} from '@/components/features/games/GamesHero';

export { GamesRecentRail } from '@/components/features/games/GamesRecentRail';
export type {
  GamesRecentRailItem,
  GamesRecentRailLabels,
  GamesRecentRailProps,
  RecentKbBadge,
} from '@/components/features/games/GamesRecentRail';
