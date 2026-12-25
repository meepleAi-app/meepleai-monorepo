/**
 * GameDetailView — Wave C.1 (Issue #581) orchestrator.
 *
 * Phase 0.5 contract enforced (docs/frontend/contracts/games-id-hooks.md):
 *   - gameId normalized to string|null at page boundary (NEVER undefined)
 *   - useLibraryGameDetail (parent hook) gated by !!gameId
 *   - 5-state FSM via deriveGameDetailUiState (gameId null check FIRST per Cell 1 contract)
 *   - Visual fixture short-circuit for CI prod build (IS_VISUAL_TEST_BUILD)
 *   - ?state= URL override (dev + visual-test only)
 *
 * REWRITE from PR #697 commit 15b63e86c — fixes /api/v1/agents/undefined cascade.
 * Anti-pattern eliminated:
 *   ❌ const id = params?.id ?? '';  // string(undefined) → 'undefined' → !!id === true
 *   ❌ enabled: !!id && (fixture == null ? detailQuery.data != null : true)  // fixture bypass
 *
 * Tab state lives here (useState) — pure presentation in child components.
 *
 * #5315 (tappa 2 di #5297, task C5): un gioco che ha la sua pagina ci va, con `router.replace` — un gioco nella
 * libreria (anche nella lista dei desideri) a `/library/[gameId]`, un gioco privato a `/library/private/[id]` — salvo
 * `?vista=catalogo`, il «Vedi nel catalogo ›» della pagina del gioco. Lo decide `gameDetailRoute`, su una risposta letta
 * con la pagina montata; una lettura in cui solo la libreria fallisce è un errore, con «Riprova». Chi non ha il gioco
 * trova nella scheda della chat «Aggiungi alla libreria»; dopo l'aggiunta la pagina porta alla pagina del gioco.
 *
 * Refs #581.
 */

'use client';

import { useEffect, useMemo, useState, type ReactElement } from 'react';

import Link from 'next/link';
import { useRouter, useSearchParams } from 'next/navigation';

import {
  GameDetailChatTab,
  GameDetailCommunityGate,
  GameDetailFaqList,
  GameDetailHero,
  GameDetailHouseRulesList,
  GameDetailKbDocList,
  GameDetailKpiCards,
  GameDetailLeaderboard,
  GameDetailRulesAccordion,
  GameDetailSessionsRail,
  GameDetailSpecsCard,
  GameDetailTabsAnimated,
  buildSpecsItems,
  panelIdFor,
  tabIdFor,
  type GameDetailHeroMeta,
  type TabKey,
} from '@/components/features/game-detail';
import { useHouseRuleWrites } from '@/components/features/game-detail/useHouseRuleWrites';
import { DetailPageContainer } from '@/components/layout/PageContainer';
import { toast } from '@/components/layout/Toast';
import {
  useAddGameToLibrary,
  useLibraryGameDetail,
  type LibraryGameDetail,
} from '@/hooks/queries/useLibrary';
import { useDocumentTitle } from '@/hooks/useDocumentTitle';
import { useSharedGameDetail } from '@/hooks/useSharedGameDetail';
import { useTranslation } from '@/hooks/useTranslation';
import { trackEvent } from '@/lib/analytics/track-event';
import type { OwnershipResult } from '@/lib/api/schemas/ownership.schemas';
import { useGameLeaderboard } from '@/lib/domain-hooks/useGameLeaderboard';
import { useGameMemory } from '@/lib/domain-hooks/useGameMemory';
import { useGameRules, mapRuleSpecsToSections } from '@/lib/domain-hooks/useGameRules';
import { deriveGameDetailUiState } from '@/lib/games/game-detail-state';
import {
  IS_VISUAL_TEST_BUILD,
  tryLoadVisualTestFixture,
} from '@/lib/games/game-detail-visual-test-fixture';
import { addToLibraryErrorMessage } from '@/lib/library/add-game-errors';

import { GameDetailOwnershipCta } from './GameDetailOwnershipCta';
import { gameDetailRoute } from '../_lib/game-detail-route';

// ─── State override hatch (dev / visual-test only) ─────────────────────────

const VALID_OVERRIDES = ['loading', 'error', 'not-found', 'empty'] as const;
type StateOverride = (typeof VALID_OVERRIDES)[number];

const STATE_OVERRIDE_ENABLED = process.env.NODE_ENV !== 'production' || IS_VISUAL_TEST_BUILD;

function parseStateOverride(raw: string | null): StateOverride | null {
  if (!STATE_OVERRIDE_ENABLED) return null;
  if (raw == null) return null;
  return (VALID_OVERRIDES as readonly string[]).includes(raw) ? (raw as StateOverride) : null;
}

// ─── Props ─────────────────────────────────────────────────────────────────

export interface GameDetailViewProps {
  /**
   * Normalized gameId from URL params.
   * MUST be string | null — NEVER undefined or the string 'undefined'.
   * See Phase 0.5 contract sez. 2.1.
   */
  readonly gameId: string | null;
}

// ─── Tab config ────────────────────────────────────────────────────────────

/**
 * Hybrid 7-tab config (Issue #1466): preserves the 6 codebase tabs and adds `stats`
 * after `sessions` (mockup-required). In `community` variant, `sessions` and `stats`
 * are locked (require the game to be in the user's library): a locked tab is a disabled
 * button, which the keyboard skips too, so its panel never opens and holds nothing (#5315).
 * Other tabs (info/rules/faqs/chat/documents) remain accessible as public information.
 */
function buildTabsConfig(
  t: ReturnType<typeof useTranslation>['t'],
  variant: 'own' | 'community'
): ReadonlyArray<{
  key: TabKey;
  label: string;
  locked?: boolean;
}> {
  const lockedInCommunity = variant === 'community';
  return [
    { key: 'info' as TabKey, label: t('pages.gameDetail.tabs.info') },
    { key: 'rules' as TabKey, label: t('pages.gameDetail.tabs.rules') },
    { key: 'faqs' as TabKey, label: t('pages.gameDetail.tabs.faqs') },
    {
      key: 'sessions' as TabKey,
      label: t('pages.gameDetail.tabs.sessions'),
      locked: lockedInCommunity,
    },
    {
      key: 'stats' as TabKey,
      label: t('pages.gameDetail.tabs.stats'),
      locked: lockedInCommunity,
    },
    // #5315: open in the community variant too, where it offers «Aggiungi alla libreria». A locked tab is a disabled
    // button, and its panel cannot be reached.
    { key: 'chat' as TabKey, label: t('pages.gameDetail.tabs.chat') },
    { key: 'documents' as TabKey, label: t('pages.gameDetail.tabs.documents') },
  ];
}

// ─── Stats-tab KPI builder (Issue #1466) ───────────────────────────────────

/**
 * Builds the 3 play-stats KPI cards shown above the leaderboard in the Stats tab.
 * Data source: LibraryGameDetail.winRate / timesPlayed / lastPlayed (already populated).
 */
function buildStatsKpiCards(
  detail: LibraryGameDetail,
  t: ReturnType<typeof useTranslation>['t']
): ReadonlyArray<{
  key: string;
  label: string;
  value: string;
  unit?: string;
  accent?: 'rating' | 'complexity' | 'players' | 'time';
  icon?: string;
}> {
  const na = t('pages.gameDetail.kpi.notAvailable');

  // Win rate — winRate is already a formatted string from the BE ("60%"), or null.
  const winRateValue = detail.winRate ?? na;

  // Plays — integer.
  const playsValue = String(detail.timesPlayed);

  // Last played — render "Nd g fa" if recent, else "Mai" when null.
  let lastValue: string;
  let lastUnit: string | undefined;
  if (detail.lastPlayed == null) {
    lastValue = t('pages.gameDetail.stats.lastPlayedNever');
  } else {
    const lastDate = new Date(detail.lastPlayed);
    const days = Math.max(0, Math.floor((Date.now() - lastDate.getTime()) / 86400000));
    lastValue = String(days);
    lastUnit = t('pages.gameDetail.stats.lastPlayedDaysAgoUnit');
  }

  return [
    {
      key: 'winRate',
      label: t('pages.gameDetail.stats.winRate'),
      value: winRateValue,
      accent: 'rating' as const,
      icon: '🏆',
    },
    {
      key: 'timesPlayed',
      label: t('pages.gameDetail.stats.timesPlayed'),
      value: playsValue,
      accent: 'players' as const,
      icon: '🎯',
    },
    {
      key: 'lastPlayed',
      label: t('pages.gameDetail.stats.lastPlayed'),
      value: lastValue,
      unit: lastUnit,
      accent: 'time' as const,
      icon: '📅',
    },
  ];
}

// ─── Shells ────────────────────────────────────────────────────────────────

function LoadingShell({ label }: { label: string }): ReactElement {
  // #5315: the label in a status, which a screen reader announces. An aria-label on a div without a role is not
  // announced, and ARIA forbids it there.
  return (
    <div
      data-slot="game-detail-loading"
      aria-busy="true"
      className="flex min-h-[60vh] flex-col gap-4 p-4 sm:p-8"
    >
      <p role="status" className="sr-only">
        {label}
      </p>
      <div className="h-[240px] w-full animate-pulse rounded-2xl bg-muted" />
      <div className="h-12 w-full animate-pulse rounded-xl bg-muted" />
      <div className="h-40 w-full animate-pulse rounded-2xl bg-muted" />
    </div>
  );
}

function ErrorShell({
  title,
  subtitle,
  cta,
  onRetry,
}: {
  title: string;
  subtitle: string;
  cta: string;
  onRetry: () => void;
}): ReactElement {
  return (
    <div
      data-slot="game-detail-error"
      className="flex min-h-[60vh] flex-col items-center justify-center gap-4 p-4 text-center sm:p-8"
    >
      <span aria-hidden="true" className="text-4xl">
        ⚠️
      </span>
      <h1 className="text-[20px] font-extrabold text-foreground">{title}</h1>
      <p className="max-w-sm text-[14px] text-muted-foreground">{subtitle}</p>
      <button
        type="button"
        onClick={onRetry}
        data-slot="game-detail-error-retry"
        className="rounded-md border border-border bg-transparent px-4 py-2 text-[13px] font-bold text-foreground transition-colors hover:bg-muted focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      >
        {cta}
      </button>
    </div>
  );
}

function NotFoundShell({
  title,
  subtitle,
  cta,
}: {
  title: string;
  subtitle: string;
  cta: string;
}): ReactElement {
  return (
    <div
      data-slot="game-detail-not-found"
      className="flex min-h-[60vh] flex-col items-center justify-center gap-4 p-4 text-center sm:p-8"
    >
      <span aria-hidden="true" className="text-5xl">
        🎲
      </span>
      <h1 className="text-[20px] font-extrabold text-foreground">{title}</h1>
      <p className="max-w-sm text-[14px] text-muted-foreground">{subtitle}</p>
      <Link
        href="/games"
        data-slot="game-detail-not-found-cta"
        className="inline-flex items-center gap-1.5 rounded-md border-none bg-amber-700 px-4 py-2.5 text-[13px] font-extrabold text-white shadow-md transition-shadow hover:shadow-lg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      >
        {cta}
      </Link>
    </div>
  );
}

// ─── Hero meta builder ─────────────────────────────────────────────────────

function buildHeroMeta(detail: LibraryGameDetail): GameDetailHeroMeta {
  const { minPlayers, maxPlayers, playingTimeMinutes, complexityRating, averageRating } = detail;

  let players: string | null = null;
  if (minPlayers != null && maxPlayers != null) {
    players = minPlayers === maxPlayers ? String(minPlayers) : `${minPlayers}–${maxPlayers}`;
  }

  const duration = playingTimeMinutes != null ? `${playingTimeMinutes}m` : null;
  const complexity = complexityRating != null ? String(complexityRating.toFixed(1)) : null;
  const rating = averageRating != null ? String(averageRating.toFixed(1)) : null;

  const designerName = detail.designers?.[0]?.name ?? null;

  return {
    designer: designerName,
    year: detail.gameYearPublished ?? null,
    players,
    duration,
    complexity,
    rating,
  };
}

// ─── KPI cards builder ─────────────────────────────────────────────────────

function buildKpiCards(
  detail: LibraryGameDetail,
  t: ReturnType<typeof useTranslation>['t']
): ReadonlyArray<{
  key: string;
  label: string;
  value: string;
  unit?: string;
  accent?: 'rating' | 'complexity' | 'players' | 'time';
}> {
  const na = t('pages.gameDetail.kpi.notAvailable');
  return [
    {
      key: 'rating',
      label: t('pages.gameDetail.kpi.rating'),
      value: detail.averageRating != null ? String(detail.averageRating.toFixed(1)) : na,
      unit: detail.averageRating != null ? t('pages.gameDetail.kpi.ratingUnit') : undefined,
      accent: 'rating' as const,
    },
    {
      key: 'complexity',
      label: t('pages.gameDetail.kpi.complexity'),
      value: detail.complexityRating != null ? String(detail.complexityRating.toFixed(1)) : na,
      unit: detail.complexityRating != null ? t('pages.gameDetail.kpi.complexityUnit') : undefined,
      accent: 'complexity' as const,
    },
    {
      key: 'players',
      label: t('pages.gameDetail.kpi.players'),
      value:
        detail.minPlayers != null && detail.maxPlayers != null
          ? detail.minPlayers === detail.maxPlayers
            ? String(detail.minPlayers)
            : `${detail.minPlayers}–${detail.maxPlayers}`
          : na,
      accent: 'players' as const,
    },
    {
      key: 'time',
      label: t('pages.gameDetail.kpi.playTime'),
      value: detail.playingTimeMinutes != null ? String(detail.playingTimeMinutes) : na,
      unit: detail.playingTimeMinutes != null ? t('pages.gameDetail.kpi.playTimeUnit') : undefined,
      accent: 'time' as const,
    },
  ];
}

// ─── Main orchestrator ─────────────────────────────────────────────────────

/**
 * GameDetailView — orchestrator for /games/[id] v2 surface.
 *
 * Accepts `gameId: string | null` (normalized at page boundary by page.tsx).
 * Never accepts undefined — page.tsx is responsible for the normalization:
 *   const rawId = params?.id;
 *   const gameId = typeof rawId === 'string' && rawId.length > 0 ? rawId : null;
 */
export function GameDetailView({ gameId }: GameDetailViewProps): ReactElement {
  const { t } = useTranslation();
  const router = useRouter();
  const searchParams = useSearchParams();

  // ── Tab state ────────────────────────────────────────────────────────────
  const [tab, setTab] = useState<TabKey>('info');

  // ── URL override hatch ───────────────────────────────────────────────────
  const stateOverride = parseStateOverride(searchParams.get('state'));

  // ── Visual fixture short-circuit (CI prod build) ─────────────────────────
  // Fixture is loaded when IS_VISUAL_TEST_BUILD === true and override is not
  // 'not-found' or 'empty'. Dead-code-eliminated in production builds.
  const fixture = useMemo(() => {
    if (!IS_VISUAL_TEST_BUILD) return null;
    if (stateOverride === 'not-found' || stateOverride === 'empty') return null;
    return tryLoadVisualTestFixture('default');
  }, [stateOverride]);

  // ── Parent hook (Phase 0.5 sez. 2.2) ────────────────────────────────────
  // ⚠️ CRITICAL: gameId is string|null. Hook accepts string but gates internally
  // via `enabled && !!gameId`. We pass gameId ?? '' to satisfy the type while
  // keeping the null-safe gate. The empty string is falsy → enabled=false.
  const detailQuery = useLibraryGameDetail(gameId ?? '');

  // G1 SMART goal · POST /api/v1/library/games/{gameId} con toast + redirect
  // alla canonical detail page. Idempotency: heroVariant === 'community' è già
  // false quando l'utente possiede già l'entry (libraryEntryId presente).
  const addToLibrary = useAddGameToLibrary();

  // ── Sub-hook (Phase 0.5 sez. 2.2 — lazy, gated by parent + tab) ─────────
  // Issue #4138: la sub-query useGameAgents e il suo lazy-gating su tab==='agents'
  // escono con la lista agenti. La tab e' ora 'chat' e porta solo l'anteprima
  // della conversazione, che non ha bisogno di sapere quali agenti esistono.

  // Documents tab KB list (#2309 DEC-A + DEC-B).
  // `LibraryGameDetail` does not carry the published KB list; `SharedGameDetail`
  // does (`kbs: PublishedKbPreviewSchema[]`). Fetched lazily only when the user
  // opens the Documents tab — most never do. The hook's stale-while-revalidate
  // (60s) means re-opening the tab within a minute hits cache, no refetch.
  const sharedGameDetailQuery = useSharedGameDetail({
    id: gameId ?? '',
    enabled: !!gameId && tab === 'documents',
  });

  // #4084: Rules tab preview, lazy-gated the same way as Documents above. Before this
  // the tab passed a hardcoded `sections={[]}` literal — no hook, no query — so the tab
  // rendered identically whether `rule_specs` held zero rows or a thousand.
  const rulesQuery = useGameRules(gameId ?? '', {
    enabled: !!gameId && tab === 'rules',
  });

  // Leaderboard hook (Issue #1466 — lazy, gated by parent + tab + own variant).
  // Only fetches on the Stats tab AND when the game is in the user's library
  // (libraryEntryId present). Community variant locks the tab → no fetch.
  const leaderboardQuery = useGameLeaderboard(gameId ?? '', {
    enabled:
      !!gameId &&
      detailQuery.isSuccess &&
      detailQuery.data != null &&
      // Truthy check mirrors the variant derivation (libraryEntryId is '' for community).
      !!detailQuery.data.libraryEntryId &&
      tab === 'stats',
  });

  // Game memory hooks (Issue #1464 — house rules CRUD). Query gated on info tab + own
  // variant; mutations stay unconditional (fire only via callbacks).
  const memoryQuery = useGameMemory(gameId ?? '', {
    enabled:
      !!gameId &&
      detailQuery.isSuccess &&
      detailQuery.data != null &&
      !!detailQuery.data.libraryEntryId &&
      tab === 'info',
  });
  // #5419: a refused write says why, and the rule comes back with its text.
  const houseRuleWrites = useHouseRuleWrites(gameId ?? '');

  // ── Effective detail (fixture takes priority over real data) ─────────────
  const detail = fixture ?? detailQuery.data ?? null;

  // Documents tab adapter (#2309). Maps PublishedKbPreview from SharedGameDetail
  // to GameDetailKbDocEntry. `PublishedKbPreview` only carries id/language/
  // totalChunks/indexedAt — sizeFormatted + pages are placeholders until
  // #2311 (sp4-kb-detail) exposes richer chunk metadata. `href` deep-links to
  // the KB document detail surface (route exists; layout iteration in #2311).
  // Declared here (above the FSM conditional renders) to comply with
  // react-hooks/rules-of-hooks.
  const documentsTabDocs = useMemo(
    () =>
      (sharedGameDetailQuery.data?.kbs ?? []).map(kb => ({
        id: kb.id,
        title: `KB ${kb.language.toUpperCase()}`,
        status: 'indexed' as const,
        sizeFormatted: '—',
        pages: 0,
        chunks: kb.totalChunks,
        href: `/knowledge-base/${kb.id}`,
      })),
    [sharedGameDetailQuery.data]
  );

  // Telemetry for the edge case where kbStatus='ready' but the published KB
  // list comes back empty (#2309 DEC-C). Surfaces transient indexing-finalization
  // races so we can spot real backend inconsistency vs cache lag. Declared
  // unconditionally per react-hooks/rules-of-hooks; the body itself guards on
  // detail availability + tab state.
  useEffect(() => {
    if (
      tab === 'documents' &&
      detail?.kbStatus === 'ready' &&
      sharedGameDetailQuery.data !== undefined &&
      documentsTabDocs.length === 0 &&
      gameId
    ) {
      trackEvent('documents_tab_empty_when_kb_ready', { gameId });
    }
  }, [tab, detail?.kbStatus, sharedGameDetailQuery.data, documentsTabDocs.length, gameId]);

  // ── Where the page sends the user (#5315) ────────────────────────────────
  // A game with its own page goes there, decided on an answer read with the page mounted: with an answer from the
  // cache the page reads the game again first (`verify`). The app does not reread on mount by itself
  // (`refetchOnMount: false`). The visual-test fixture and a state forced by `?state=` replace the read: they send
  // nobody anywhere.
  const route =
    fixture == null && stateOverride == null
      ? gameDetailRoute(
          gameId,
          {
            data: detailQuery.data,
            isError: detailQuery.isError,
            isFresh: detailQuery.isFetchedAfterMount,
          },
          { vista: searchParams.get('vista') }
        )
      : null;
  const { refetch: refetchDetail, isFetching: isFetchingDetail } = detailQuery;
  const verify = route?.kind === 'verify';
  useEffect(() => {
    if (verify && !isFetchingDetail) void refetchDetail();
  }, [verify, isFetchingDetail, refetchDetail]);
  const redirectHref = route?.kind === 'redirect' ? route.href : null;
  useEffect(() => {
    if (redirectHref) router.replace(redirectHref);
  }, [redirectHref, router]);

  // ── FSM state derivation ─────────────────────────────────────────────────
  const realKind = useMemo(() => {
    // Fixture overrides the FSM when IS_VISUAL_TEST_BUILD — render 'default' directly.
    if (fixture != null) return 'default' as const;
    return deriveGameDetailUiState({
      gameId,
      isLoading: detailQuery.isLoading,
      isError: detailQuery.isError,
      hasData: detailQuery.data != null,
    });
  }, [fixture, gameId, detailQuery.isLoading, detailQuery.isError, detailQuery.data]);

  // URL override maps 'empty' → 'not-found' (alias per contract sez. 3)
  const effectiveKind =
    stateOverride === 'empty' ? 'not-found' : stateOverride != null ? stateOverride : realKind;

  // ── Shell renders (FSM cells 1, 2, 3, 4) ─────────────────────────────────
  // #5315: the catalog page does not show while the page reads the game again or leaves; nor when the library could
  // not be read (`route.kind === 'error'`), where it would offer «Aggiungi alla libreria» to a user who may have the game.
  const shell =
    effectiveKind === 'loading' || verify || redirectHref
      ? 'loading'
      : effectiveKind === 'error' || route?.kind === 'error'
        ? 'error'
        : effectiveKind;

  // #5357: the tab says what the page shows (WCAG 2.4.2), from the same state. The catalog page names the catalog: the
  // game page of the same game says only the game's name. While the page reads the game again or leaves for the game
  // page, it is loading: that page names the game.
  let documentTitle = t('pages.gameDetail.documentTitle.notFound');
  if (shell === 'loading') documentTitle = t('pages.gameDetail.documentTitle.loading');
  else if (shell === 'error') documentTitle = t('pages.gameDetail.documentTitle.error');
  else if (shell === 'default' && detail) {
    documentTitle = t('pages.gameDetail.documentTitle.format', { gameName: detail.gameTitle });
  }
  useDocumentTitle(documentTitle);

  if (shell === 'loading') {
    return <LoadingShell label={t('pages.gameDetail.states.loading.ariaLabel')} />;
  }

  if (shell === 'error') {
    return (
      <ErrorShell
        title={t('pages.gameDetail.states.error.title')}
        subtitle={t('pages.gameDetail.states.error.subtitle')}
        cta={t('pages.gameDetail.states.error.cta')}
        onRetry={() => detailQuery.refetch()}
      />
    );
  }

  if (shell === 'not-found') {
    return (
      <NotFoundShell
        title={t('pages.gameDetail.states.notFound.title')}
        subtitle={t('pages.gameDetail.states.notFound.subtitle')}
        cta={t('pages.gameDetail.states.notFound.cta')}
      />
    );
  }

  // ── Default render — detail guaranteed non-null (FSM cells 5-9) ──────────
  // TypeScript: effectiveKind === 'default' → real FSM ensures detail != null.
  // The fixture branch also guarantees detail != null. The non-null assertion
  // is intentional and safe: deriveGameDetailUiState has validated detail.
  // eslint-disable-next-line @typescript-eslint/no-non-null-assertion -- FSM invariant
  const safeDetail = detail!;

  const heroVariant: 'own' | 'community' = safeDetail.libraryEntryId ? 'own' : 'community';
  const isCommunityVariant = heroVariant === 'community';

  const tabsConfig = buildTabsConfig(t, heroVariant);
  const heroMeta = buildHeroMeta(safeDetail);
  const kpiCards = buildKpiCards(safeDetail, t);
  const statsKpiCards = buildStatsKpiCards(safeDetail, t);
  const specsItems = buildSpecsItems(safeDetail, t);
  const specsTitle = t('pages.gameDetail.info.specsTitle');
  const heroLabels = {
    back: t('pages.gameDetail.hero.back'),
    backAriaLabel: t('pages.gameDetail.hero.backAriaLabel'),
    ownedBadge: t('pages.gameDetail.hero.ownedBadge'),
    communityBadge: t('pages.gameDetail.hero.communityBadge'),
    ctaPlay: t('pages.gameDetail.hero.ctaPlay'),
    ctaEdit: t('pages.gameDetail.hero.ctaEdit'),
    ctaShare: t('pages.gameDetail.hero.ctaShare'),
    ctaShareAriaLabel: t('pages.gameDetail.hero.ctaShareAriaLabel'),
    ctaAddToLibrary: t('pages.gameDetail.hero.ctaAddToLibrary'),
    ctaSimilar: t('pages.gameDetail.hero.ctaSimilar'),
    favoriteAriaLabel: t('pages.gameDetail.hero.favoriteAriaLabel'),
  };

  const faqLabels = {
    title: t('pages.gameDetail.faqs.title'),
    subtitle: t('pages.gameDetail.faqs.subtitle'),
    viewAll: t('pages.gameDetail.faqs.viewAll'),
    viewAllAriaLabel: t('pages.gameDetail.faqs.viewAllAriaLabel'),
    empty: t('pages.gameDetail.faqs.empty'),
    // Template string: component calls .replace('{question}', ...)
    questionAriaLabel: 'Domanda: {question}',
  };

  const rulesLabels = {
    title: t('pages.gameDetail.rules.title'),
    subtitle: t('pages.gameDetail.rules.subtitle'),
    viewAll: t('pages.gameDetail.rules.viewAll'),
    viewAllAriaLabel: t('pages.gameDetail.rules.viewAllAriaLabel'),
    empty: t('pages.gameDetail.rules.empty'),
  };

  const sessionsLabels = {
    title: t('pages.gameDetail.sessions.title'),
    subtitle: t('pages.gameDetail.sessions.subtitle'),
    viewAll: t('pages.gameDetail.sessions.viewAll'),
    viewAllAriaLabel: t('pages.gameDetail.sessions.viewAllAriaLabel'),
    empty: t('pages.gameDetail.sessions.empty'),
    emptySubtitle: t('pages.gameDetail.sessions.emptySubtitle'),
    newSession: t('pages.gameDetail.sessions.newSession'),
    winLabel: t('pages.gameDetail.sessions.winLabel'),
    lossLabel: t('pages.gameDetail.sessions.lossLabel'),
  };

  const kbDocLabels = {
    title: t('pages.gameDetail.documents.title'),
    subtitle: t('pages.gameDetail.documents.subtitle'),
    empty: t('pages.gameDetail.documents.empty'),
    emptySubtitle: t('pages.gameDetail.documents.emptySubtitle'),
    uploadCta: t('pages.gameDetail.documents.uploadCta'),
    openCta: t('pages.gameDetail.documents.openCta'),
    // Template string: component calls .replace('{name}', ...)
    openAriaLabel: 'Apri documento {name}',
    statusIndexed: t('pages.gameDetail.documents.statusIndexed'),
    statusProcessing: t('pages.gameDetail.documents.statusProcessing'),
    statusFailed: t('pages.gameDetail.documents.statusFailed'),
    // Template string: component calls .replace('{pages}', ...) etc.
    statsLineTemplate: '{pages} pag · {chunks} chunk · {size}',
  };

  const statsLeaderboardLabels = {
    plays: t('pages.gameDetail.stats.leaderboardPlays'),
    avgScore: t('pages.gameDetail.stats.leaderboardAvg'),
    wins: t('pages.gameDetail.stats.leaderboardWins'),
    empty: t('pages.gameDetail.stats.leaderboardEmpty'),
  };

  const chatTabLabels = {
    title: t('pages.gameDetail.chat.title'),
    empty: t('pages.gameDetail.chat.empty'),
    openCta: t('pages.gameDetail.chat.openCta'),
    userPrefix: t('pages.gameDetail.chat.userPrefix'),
    assistantPrefix: t('pages.gameDetail.chat.assistantPrefix'),
  };

  const houseRulesLabels = {
    title: t('pages.gameDetail.houseRules.title'),
    addCta: t('pages.gameDetail.houseRules.addCta'),
    addPlaceholder: t('pages.gameDetail.houseRules.addPlaceholder'),
    addSubmit: t('pages.gameDetail.houseRules.addSubmit'),
    editLabel: t('pages.gameDetail.houseRules.editLabel'),
    editSubmit: t('pages.gameDetail.houseRules.editSubmit'),
    cancel: t('pages.gameDetail.houseRules.cancel'),
    deleteLabel: t('pages.gameDetail.houseRules.deleteLabel'),
    deleteConfirmTitle: t('pages.gameDetail.houseRules.deleteConfirmTitle'),
    deleteConfirmMessage: t('pages.gameDetail.houseRules.deleteConfirmMessage'),
    deleteConfirm: t('pages.gameDetail.houseRules.deleteConfirm'),
    empty: t('pages.gameDetail.houseRules.empty'),
  };

  const handleAddToLibrary = (): void => {
    if (!gameId || addToLibrary.isPending) return;
    addToLibrary.mutate(
      { gameId },
      {
        onSuccess: () => {
          toast.success(`${safeDetail.gameTitle} aggiunto alla tua libreria.`);
          // #5315: the game is in the library now, and has its own page. Replaced, not pushed: this page would send
          // the user on, so it does not stay in the history.
          router.replace(`/library/${gameId}`);
        },
        // #5397: the library full is said in the app's words, recognized by the code of the answer.
        onError: error => {
          toast.error(addToLibraryErrorMessage(error));
        },
      }
    );
  };

  // #4155: dichiarato il possesso, il dettaglio va riletto: porta hasRagAccess, che il backend
  // calcola fuori dalla cache, quindi al refetch la CTA sparisce. Senza manuale caricato lo si dice:
  // la dichiarazione è registrata, ma l'assistente non ha ancora niente da consultare.
  const handleOwnershipDeclared = (result: OwnershipResult): void => {
    const gameTitle = safeDetail.gameTitle;
    toast.success(
      result.kbCardCount === 0
        ? t('pages.gameDetail.ownership.declaredNoManual', { gameTitle })
        : t('pages.gameDetail.ownership.declared', { gameTitle })
    );
    void detailQuery.refetch();
  };

  // #4084: real data, honest empty state. `rulesQuery.data` is `undefined` while the
  // tab-gated query hasn't fired or hasn't resolved yet — `mapRuleSpecsToSections`
  // treats that the same as an empty array, which is correct: an empty accordion is
  // what a never-fetched or genuinely-empty rule spec both look like here.
  const ruleSections = mapRuleSpecsToSections(rulesQuery.data, rulesLabels.title);

  // Sessions from recent sessions fixture/data
  const recentSessions = (safeDetail.recentSessions ?? []).map(s => ({
    id: s.id,
    playedAt: s.playedAt,
    durationFormatted: s.durationFormatted,
    didWin: s.didWin,
    playersLine: s.players ?? '',
  }));

  // #5315: a game starts in one way, the «Chi gioca?» sheet of the game page, which `?play=1` opens on arrival.
  const playHref = `/library/${gameId}?play=1`;

  return (
    <div data-slot="game-detail-view" className="flex min-h-screen flex-col bg-background">
      {/* Hero (A11y: aria-label on section inside component) */}
      <GameDetailHero
        title={safeDetail.gameTitle}
        imageUrl={safeDetail.gameImageUrl ?? null}
        variant={heroVariant}
        meta={heroMeta}
        isFavorite={safeDetail.isFavorite}
        labels={heroLabels}
        onBack={() => router.push('/games')}
        onPlay={heroVariant === 'own' ? () => router.push(playHref) : undefined}
        // Edit is admin-only; on /games/{id} (catalog/library view) we don't expose it
        // (the route /library/{id}/edit doesn't exist, and SharedGame edit is in /admin/shared-games/{id})
        onEdit={undefined}
        onShare={() => {
          if (typeof navigator !== 'undefined' && navigator.share) {
            void navigator.share({ title: safeDetail.gameTitle, url: window.location.href });
          }
        }}
        onAddToLibrary={heroVariant === 'community' ? handleAddToLibrary : undefined}
      />

      {/* #4155: non in wishlist, dove il dominio rifiuta la dichiarazione */}
      {heroVariant === 'own' &&
        !safeDetail.hasRagAccess &&
        safeDetail.currentState !== 'Wishlist' &&
        gameId && (
          <GameDetailOwnershipCta
            gameId={gameId}
            gameTitle={safeDetail.gameTitle}
            onOwnershipDeclared={handleOwnershipDeclared}
          />
        )}

      {/* Tab navigation — A11y: role=tablist inside component, role=tabpanel on panels below */}
      <GameDetailTabsAnimated
        tabs={tabsConfig}
        active={tab}
        onChange={setTab}
        ariaLabel={t('pages.gameDetail.tabs.ariaLabel')}
      />

      {/* Tab panels — role=tabpanel, aria-labelledby wired to tabIdFor */}
      <DetailPageContainer>
        {/* Cell 5: info tab */}
        <div
          role="tabpanel"
          id={panelIdFor('info')}
          aria-labelledby={tabIdFor('info')}
          hidden={tab !== 'info'}
          data-slot="game-detail-panel-info"
        >
          <div className="flex flex-col gap-6">
            <GameDetailKpiCards cards={kpiCards} />
            <GameDetailSpecsCard items={specsItems} title={specsTitle} />
            {/* FAQ inline preview (CTA links to subroute) */}
            <GameDetailFaqList faqs={[]} viewAllHref={`/games/${gameId}/faqs`} labels={faqLabels} />
            {/* House rules CRUD (#1464) — own variant only */}
            {!isCommunityVariant && (
              <GameDetailHouseRulesList
                rules={memoryQuery.data?.houseRules ?? []}
                labels={houseRulesLabels}
                {...houseRuleWrites}
              />
            )}
          </div>
        </div>

        {/* Rules tab */}
        <div
          role="tabpanel"
          id={panelIdFor('rules')}
          aria-labelledby={tabIdFor('rules')}
          hidden={tab !== 'rules'}
          data-slot="game-detail-panel-rules"
        >
          <GameDetailRulesAccordion
            sections={ruleSections}
            viewAllHref={`/games/${gameId}/rules`}
            labels={rulesLabels}
          />
        </div>

        {/* FAQs tab */}
        <div
          role="tabpanel"
          id={panelIdFor('faqs')}
          aria-labelledby={tabIdFor('faqs')}
          hidden={tab !== 'faqs'}
          data-slot="game-detail-panel-faqs"
        >
          <GameDetailFaqList faqs={[]} viewAllHref={`/games/${gameId}/faqs`} labels={faqLabels} />
        </div>

        {/* Sessions tab — locked in community variant (#1466): it never opens, and holds nothing (#5315) */}
        <div
          role="tabpanel"
          id={panelIdFor('sessions')}
          aria-labelledby={tabIdFor('sessions')}
          hidden={tab !== 'sessions'}
          data-slot="game-detail-panel-sessions"
        >
          {isCommunityVariant ? null : (
            <GameDetailSessionsRail
              sessions={recentSessions}
              viewAllHref={`/games/${gameId}/sessions`}
              labels={sessionsLabels}
              onNewSession={() => router.push(playHref)}
            />
          )}
        </div>

        {/* Stats tab — play-KPI + leaderboard; locked in community variant (#1466): it never opens, and holds
            nothing (#5315) */}
        <div
          role="tabpanel"
          id={panelIdFor('stats')}
          aria-labelledby={tabIdFor('stats')}
          hidden={tab !== 'stats'}
          data-slot="game-detail-panel-stats"
        >
          {isCommunityVariant ? null : (
            <div className="flex flex-col gap-6">
              <GameDetailKpiCards cards={statsKpiCards} />
              {leaderboardQuery.isLoading ? (
                <div
                  data-slot="game-detail-stats-leaderboard-loading"
                  aria-busy="true"
                  className="h-40 w-full animate-pulse rounded-2xl bg-muted"
                />
              ) : leaderboardQuery.isError ? (
                <div
                  data-slot="game-detail-stats-leaderboard-error"
                  className="rounded-2xl border border-border bg-card p-4 text-center text-[13px] text-muted-foreground"
                >
                  {t('pages.gameDetail.states.error.title')}
                </div>
              ) : (
                <GameDetailLeaderboard
                  entries={leaderboardQuery.data?.entries ?? []}
                  title={t('pages.gameDetail.stats.leaderboardTitle')}
                  labels={statsLeaderboardLabels}
                />
              )}
            </div>
          )}
        </div>

        {/* Chat tab — Issue #4138: era la tab Agents. La lista agenti e' uscita
            con il concetto di agente per gioco; resta l'anteprima della chat,
            che era il suo valore. #5315: la chat è nella pagina del gioco, che si
            apre a chi ha il gioco nella libreria. Chi non ce l'ha trova qui
            «Aggiungi alla libreria», con le parole del pulsante dell'hero; chi ce
            l'ha (?vista=catalogo) va alla chat del gioco, `/library/{id}/agent`,
            che dice da sé se le regole sono in preparazione, da caricare o da
            dichiarare, o che sono di chi ha il gioco (lista dei desideri). */}
        <div
          role="tabpanel"
          id={panelIdFor('chat')}
          aria-labelledby={tabIdFor('chat')}
          hidden={tab !== 'chat'}
          data-slot="game-detail-panel-chat"
        >
          {isCommunityVariant ? (
            <GameDetailCommunityGate
              icon="💬"
              title={t('pages.gameDetail.chat.communityGateTitle')}
              description={t('pages.gameDetail.chat.communityGateDescription')}
              ctaLabel={heroLabels.ctaAddToLibrary}
              onAdd={handleAddToLibrary}
            />
          ) : (
            <div className="flex flex-col gap-6">
              {/* Inline chat preview (#1471) — `messages={[]}` stays empty: this is
                  the catalogue preview, not a live thread. #5315: so its empty line
                  says where the questions are, which holds whether or not the user
                  has asked any («Le tue domande» are on the game page). */}
              <GameDetailChatTab
                messages={[]}
                openHref={`/library/${gameId}/agent`}
                labels={chatTabLabels}
              />
            </div>
          )}
        </div>

        {/* Documents tab — wired via lazy useSharedGameDetail (#2309 DEC-A+B).
            Hook gated on `tab === 'documents'` so users who never open the tab
            don't pay the fetch cost; stale-while-revalidate (60s) absorbs
            re-opens within the cache window. `PublishedKbPreview` only carries
            id/language/totalChunks/indexedAt — pages and sizeFormatted are
            display-only placeholders until #2311 (sp4-kb-detail) exposes the
            richer metadata. Empty state (DEC-C) is the generic
            `kbDocLabels.empty` already handled by GameDetailKbDocList. */}
        <div
          role="tabpanel"
          id={panelIdFor('documents')}
          aria-labelledby={tabIdFor('documents')}
          hidden={tab !== 'documents'}
          data-slot="game-detail-panel-documents"
        >
          <GameDetailKbDocList docs={documentsTabDocs} labels={kbDocLabels} />
        </div>
      </DetailPageContainer>
    </div>
  );
}
