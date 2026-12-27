/**
 * SessionLiveView — Wave D.2 Interactions sub-PR (Issue #750).
 *
 * Orchestrator for `/sessions/[id]/live` — full SSE + interactions.
 *
 * **Interactions extension** (over Foundation sub-PR #746):
 *   - useSessionLiveStream wired when !IS_VISUAL_TEST_BUILD + session loaded
 *   - composeSessionLiveState reducer merges DTO + SSE events into liveState
 *   - RightColumnTabs mounted (desktop right column) with tab URL SSOT
 *   - PauseOverlay / EndgameDialog lazy-loaded, mounted from ?dialog= URL param
 *   - ConnectionLostBanner shown for reconnecting/degraded-polling/failed states
 *   - Mobile bottom-sheet (G1 #2374 T9 sess.46r): full-width main = the in-game assistant (owner
 *     only, #4238 A4) + ActionLogTimeline;
 *     floating action button opens MobileBottomSheetDrawer (Score/Turn/Widget/Notes — same content as
 *     desktop RIGHT). URL SSOT: ?msheet=open|closed + ?mtab=score|turn|widget|notes.
 *   - Desktop right column (G1 #2374): score → LiveScoringPanel, turn → TurnIndicator+PlayerRosterLive,
 *     widget → SessionToolsRail, notes → LiveSessionNotes. The LEFT mainColumn holds the in-game assistant (owner only, #4238 A4) and the action log.
 *   - Write actions: handleScoreUpdate (optimistic UI), handleToolExecute,
 *     handleSendMessage, handleAddNote, handleResume, handlePause, handleEndgame
 *   - 403 handling: score rollback + toast "Permesso negato"
 *   - 429 handling: connectionState='failed' shown as ConnectionLostBanner kind='failed'
 *
 * **URL state SSOT** (no useState mirrors):
 *   ?tab=score|turn|widget|notes (default 'score') — desktop right-column tab.
 *     Back-compat aliases (G1 #2374 sess.46r, R-1):
 *       legacy ?tab=tools  → 'widget'
 *       legacy ?tab=chat   → 'score' (chat is no longer a tab; lives in LEFT mainColumn)
 *   ?mtab=score|turn|widget|notes (default 'score') — mobile bottom-sheet active tab.
 *     Back-compat aliases (T9 sess.46r, R-1 mirror of desktop ?tab):
 *       legacy ?mtab=tools  → 'widget'
 *       legacy ?mtab=chat   → 'score' (chat is always-visible in main column)
 *       legacy ?mtab=log    → 'score' (log is always-visible in main column)
 *   ?msheet=open|closed (default 'closed') — mobile bottom-sheet drawer state.
 *   ?dialog=pause|endgame                      — dialog state
 *   ?fixture=spectator|host|paused             — fixture variant (visual baselines)
 *   ?state=loading|not-found                   — override gated by STATE_OVERRIDE_ENABLED
 *
 * **Gate A (ICU plural)**:
 *   `pages.sessionLive.topBar.turnLabel` has `{count, plural, ...}` — resolved here via
 *   `t(key, { count, total })`. Components receive pre-resolved strings, never ICU templates.
 *
 * **Dark theme default**:
 *   Root container carries `data-theme="dark"` for visual baselines.
 *
 * **4-state FSM** (per contract §4.1):
 *   loading | error | not-found | default
 *
 * **Subroutes preserved**:
 *   `/sessions/[id]` (D.3 summary) and `/sessions/[id]/diary/*` are UNTOUCHED.
 *
 * **G1 #2374 (2026-06-15)**:
 *   Refactored from 3-col fixed-width layout (LEFT 280px / CENTER flex / RIGHT 340px)
 *   to a 2-col 60/40 grid (LEFT minmax(0,3fr) / RIGHT minmax(0,2fr)).
 *   - LEFT (60%) = the in-game assistant (owner only, #4238 A4) above ActionLogTimeline. Until
 *     #4156 (D5) the legacy agent chat (ChatAgentPanel) sat in that place.
 *   - RIGHT (40%) = RightColumnTabs polymorphic with keys: Score | Turn | Widget | Notes.
 *     - Score tab → LiveScoringPanel (G5 will swap for polymorphic dispatcher).
 *     - Turn tab → TurnIndicator + PlayerRosterLive (moved out of the deprecated LEFT sidebar).
 *     - Widget tab → SessionToolsRail (relabelled from "Tools" per mockup).
 *     - Notes tab → LiveSessionNotes (unchanged).
 *   Legacy URL `?tab=tools|chat|notes` back-compat preserved via `parseLiveTab` alias map
 *   (tools→widget, chat→score, notes→notes). Token discipline: raw HSL backgrounds replaced
 *   with semantic `bg-background`/`bg-card`. Mobile bottom-sheet drawer (T9) follows in the
 *   same PR per spec-panel DEC-4.
 *
 * Pattern blueprint: Wave D.1 SessionsLibraryView + Wave C.1 AgentDetailView.
 * Wave D.2 Interactions sub-PR — Issue #750
 * G1 layout refactor — Issue #2374
 */

'use client';

import {
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
  lazy,
  Suspense,
  type ReactElement,
} from 'react';

import Link from 'next/link';
import { useParams, usePathname, useRouter, useSearchParams } from 'next/navigation';
import { useIntl } from 'react-intl';
import { toast } from 'sonner';

import {
  ActionLogTimeline,
  DesktopBody,
  LiveMobileMetaStrip,
  LiveTopBar,
  MobileBody,
  PlayerRosterLive,
  TurnIndicatorRenderer,
  type ActionLogTimelineLabels,
  type LiveTopBarLabels,
  type MobileBodyLabels,
  type PlayerRosterLiveLabels,
  type TurnIndicatorRendererLabels,
} from '@/components/features/session-live';
import {
  ConnectionLostBanner,
  FlavorRenderer,
  hasFlavor,
  LiveSessionNotes,
  RightColumnTabs,
  ToolkitRenderer,
  type ConnectionLostBannerLabels,
  type LiveSessionNotesLabels,
  type RightColumnTabsLabels,
  type ToolkitRendererLabels,
} from '@/components/features/session-live';
import { AgentDisputeTabContent } from '@/components/features/session-live/AgentDisputeTabContent';
import { SessionAssistantPanel } from '@/components/features/session-live/assistant/SessionAssistantPanel';
import { PhotosTabContent } from '@/components/features/session-live/PhotosTabContent';
import { useAddDiaryEntry } from '@/hooks/mutations/useAddDiaryEntry';
import { useCompleteLiveSession } from '@/hooks/mutations/useCompleteLiveSession';
import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import { useInvalidateInProgressLiveSession } from '@/hooks/queries/useInProgressLiveSession';
import { useLiveSession, useRefetchLiveSession } from '@/hooks/queries/useLiveSession';
import { useLiveSessionDiary } from '@/hooks/queries/useLiveSessionDiary';
import { useLiveSessionPhases } from '@/hooks/queries/useLiveSessionPhases';
import { useTranslation } from '@/hooks/useTranslation';
import { api } from '@/lib/api';
import { ConflictError } from '@/lib/api/core/errors';
import { useSignalRSession } from '@/lib/domain-hooks/useSignalrSession';
import { getNavigationLinks } from '@/lib/navigation';
import { composeSessionLiveState } from '@/lib/session-live/compose-session-live-state';
import { formatElapsedTime } from '@/lib/session-live/format-elapsed-time';
import { formatSessionStartedAt } from '@/lib/session-live/format-session-started-at';
import { liveSessionConflictKey } from '@/lib/session-live/live-session-conflicts';
import { mapConnectionState } from '@/lib/session-live/map-connection-state';
import { mapTurnDataToTurnState } from '@/lib/session-live/map-turn-data-to-turn-state';
import { mergeHydratedDiary } from '@/lib/session-live/merge-hydrated-diary';
import { nightSittingLeftOpen } from '@/lib/session-live/night-sitting-left-open';
import { hasRequiredRole, type ParticipantRole } from '@/lib/session-live/participant-role';
import { finalScores, withRoundScoreEntries } from '@/lib/session-live/round-scores';
import { isSessionCreator } from '@/lib/session-live/session-creator';
import {
  deriveSessionLiveUiState,
  deriveSessionLiveDialogState,
  parseStateOverride,
  type SessionLiveUiState,
  type SessionLiveDialogState,
} from '@/lib/session-live/session-live-state';
import {
  IS_VISUAL_TEST_BUILD,
  STATE_OVERRIDE_ENABLED,
  VISUAL_TEST_FIXTURE_SESSION,
  VISUAL_TEST_FIXTURE_SESSION_AS_HOST,
  VISUAL_TEST_FIXTURE_SESSION_AS_SPECTATOR,
  VISUAL_TEST_FIXTURE_SESSION_PAUSED,
  type LiveSessionFixture,
} from '@/lib/session-live/session-live-visual-test-fixture';
import type { TurnState, PlayerInfo as TurnPlayerInfo } from '@/lib/session-live/turn-state';
import { useElapsedTime } from '@/lib/session-live/use-elapsed-time';
import { useResolvePlayRecord } from '@/lib/session-live/use-resolve-play-record';
import { useSessionLiveStream } from '@/lib/session-live/use-session-live-stream';
import { useLiveSessionStore } from '@/lib/stores/live-session-store';
import { useToolkitRendererStore } from '@/lib/stores/toolkit-renderer-store';

import { ScoreTabContent } from './ScoreTabContent';

// ─── Lazy dialogs (orchestrator-side lazy import per Task 3 spec) ──────────────

const PauseOverlay = lazy(() =>
  import('@/components/features/session-live/PauseOverlay').then(m => ({ default: m.PauseOverlay }))
);

const EndgameDialog = lazy(() =>
  import('@/components/features/session-live/EndgameDialog').then(m => ({
    default: m.EndgameDialog,
  }))
);

const AddPlayerDialog = lazy(() =>
  import('@/components/features/session-live/AddPlayerDialog').then(m => ({
    default: m.AddPlayerDialog,
  }))
);

// ─── SessionId validation ─────────────────────────────────────────────────────
// Contract §2.1: never pass undefined or literal 'undefined' to sub-hooks.
// rawId from useParams may be undefined during pre-hydration (Next.js 16).

function resolveSessionId(rawId: string | undefined | null): string | null {
  return typeof rawId === 'string' && rawId.length > 0 ? rawId : null;
}

// ─── Fixture variant selection ────────────────────────────────────────────────

function resolveFixtureVariant(variantParam: string | null): LiveSessionFixture {
  if (variantParam === 'host') return VISUAL_TEST_FIXTURE_SESSION_AS_HOST;
  if (variantParam === 'spectator') return VISUAL_TEST_FIXTURE_SESSION_AS_SPECTATOR;
  if (variantParam === 'paused') return VISUAL_TEST_FIXTURE_SESSION_PAUSED;
  return VISUAL_TEST_FIXTURE_SESSION; // default: Player role, InProgress
}

// ─── Desktop live tab types ───────────────────────────────────────────────────
// G1 #2374 sess.46r — renamed to mockup canonical 'score' | 'turn' | 'widget' | 'notes'.
// parseLiveTab implements back-compat alias map per plan §3 D-2 (R-1 mitigation):
//   - legacy ?tab=tools  → 'widget'  (SessionToolsRail = widget semantic)
//   - legacy ?tab=chat   → 'score'   (chat is no longer a tab; live in LEFT mainColumn)
//   - legacy/missing     → 'score'   (new default)

type LiveTab = 'flavor' | 'score' | 'turn' | 'widget' | 'notes' | 'photos' | 'agent';

function parseLiveTab(raw: string | null): LiveTab {
  if (
    raw === 'flavor' ||
    raw === 'turn' ||
    raw === 'widget' ||
    raw === 'notes' ||
    raw === 'score' ||
    raw === 'photos' ||
    raw === 'agent'
  )
    return raw;
  // Back-compat aliases (R-1): legacy URL bookmarks must not 404.
  if (raw === 'tools') return 'widget';
  if (raw === 'chat') return 'score';
  return 'score'; // default
}

// G1 #2374 T9 sess.46r — mobile drawer uses the same LiveTab union as desktop.
// Legacy ?mtab=tools  → 'widget' (same back-compat as desktop ?tab)
// Legacy ?mtab=chat   → 'score'  (chat always-visible in main column)
// Legacy ?mtab=log    → 'score'  (log always-visible in main column)
function parseMobileTab(raw: string | null): LiveTab {
  if (
    raw === 'flavor' ||
    raw === 'turn' ||
    raw === 'widget' ||
    raw === 'notes' ||
    raw === 'score' ||
    raw === 'photos' ||
    raw === 'agent'
  )
    return raw;
  if (raw === 'tools') return 'widget';
  if (raw === 'chat' || raw === 'log') return 'score';
  return 'score';
}

function parseMobileSheetOpen(raw: string | null): boolean {
  return raw === 'open';
}

// ─── Skeleton shell components ────────────────────────────────────────────────
// Foundation: simple inline skeletons — no external component dependency.

function LoadingShell({ ariaLabel }: { ariaLabel: string }): ReactElement {
  return (
    <div
      data-slot="session-live-loading"
      role="status"
      aria-label={ariaLabel}
      aria-live="polite"
      className="flex flex-1 flex-col gap-4 p-4 animate-pulse"
    >
      {/* Desktop: 3-column skeleton */}
      <div className="hidden lg:flex flex-1 gap-4">
        <div className="w-[280px] shrink-0 rounded-lg bg-card h-64" />
        <div className="flex-1 rounded-lg bg-card h-64" />
        <div className="w-[340px] shrink-0 rounded-lg bg-card h-64" />
      </div>
      {/* Mobile: single-column skeleton */}
      <div className="flex flex-col gap-4 lg:hidden">
        <div className="h-32 rounded-lg bg-card" />
        <div className="h-48 rounded-lg bg-card" />
      </div>
    </div>
  );
}

function ErrorShell({
  title,
  description,
  ctaRetry,
  onRetry,
}: {
  title: string;
  description: string;
  ctaRetry: string;
  onRetry: () => void;
}): ReactElement {
  return (
    <div
      data-slot="session-live-error"
      className="flex flex-1 flex-col items-center justify-center gap-4 p-8 text-center"
    >
      <p className="text-lg font-semibold text-foreground">{title}</p>
      <p className="text-sm text-muted-foreground">{description}</p>
      <button
        type="button"
        onClick={onRetry}
        data-slot="session-live-error-retry"
        className="rounded-lg bg-primary px-6 py-2 text-sm font-semibold text-primary-foreground
          hover:opacity-90 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      >
        {ctaRetry}
      </button>
    </div>
  );
}

function NotFoundShell({
  title,
  description,
  ctaBack,
  onBack,
}: {
  title: string;
  description: string;
  ctaBack: string;
  onBack: () => void;
}): ReactElement {
  return (
    <div
      data-slot="session-live-not-found"
      className="flex flex-1 flex-col items-center justify-center gap-4 p-8 text-center"
    >
      <p className="text-lg font-semibold text-foreground">{title}</p>
      <p className="text-sm text-muted-foreground">{description}</p>
      <button
        type="button"
        onClick={onBack}
        data-slot="session-live-not-found-cta"
        className="rounded-lg bg-primary px-6 py-2 text-sm font-semibold text-primary-foreground
          hover:opacity-90 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
      >
        {ctaBack}
      </button>
    </div>
  );
}

// ─── Viewer role + header status (#4750) ──────────────────────────────────────

/**
 * The host controls the session: pause, resume, end and save. BE PlayerRole has 'Moderator',
 * which FE ParticipantRole does not — it maps to 'Player'. The creator is the host whether or
 * not a player is linked to their account (#4750).
 */
function deriveViewerRole(playerRole: string | undefined, isCreator: boolean): ParticipantRole {
  if (isCreator || playerRole === 'Host') return 'Host';
  return playerRole === 'Spectator' ? 'Spectator' : 'Player';
}

/**
 * The header shows the server's `Completed` as such. `composeSessionLiveState` folds anything
 * that is not InProgress/Paused into 'Setup', so reading its status alone made a concluded
 * session look «In corso» with a timer still running (#4750).
 *
 * The same fold put a session that was never started (`Created`, `Setup`) under «In corso» too
 * (#4781): it is `NotStarted` here, because scores, rule disputes and the end of the game all
 * answer 409 until it runs.
 */
/** A session the server has not started yet: still waiting for its start (#4787). */
function isUnstarted(dtoStatus: string | undefined): boolean {
  return dtoStatus === 'Created' || dtoStatus === 'Setup';
}

function toHeaderStatus(
  dtoStatus: string,
  composedStatus: 'InProgress' | 'Paused' | 'Setup'
): 'NotStarted' | 'InProgress' | 'Paused' | 'Completed' {
  if (dtoStatus === 'Completed') return 'Completed';
  if (composedStatus === 'Setup') return 'NotStarted';
  return composedStatus;
}

// ─── Component ────────────────────────────────────────────────────────────────

export function SessionLiveView(): ReactElement {
  const { t } = useTranslation();
  const intl = useIntl();
  const params = useParams<{ id: string }>();
  const searchParams = useSearchParams();
  const router = useRouter();
  const pathname = usePathname();

  // ── SessionId validation (contract §2.1) ─────────────────────────────────
  const sessionId = resolveSessionId(params?.id);

  // ── Current user (for viewerRole derivation — #2505) ─────────────────────
  const { data: currentUser } = useCurrentUser();

  // ── AddPlayerDialog state (#2505) ────────────────────────────────────────
  const [addPlayerOpen, setAddPlayerOpen] = useState(false);

  const handleAddPlayer = useCallback(() => {
    setAddPlayerOpen(true);
  }, []);

  // ── #2503: Endgame confirm dialog state ──────────────────────────────────
  const [endgameConfirmOpen, setEndgameConfirmOpen] = useState(false);
  // Host explicitly clicked "Salva partita": gates the single navigation path
  // (code-review CRITICAL 1 — no auto-nav independent of the button click).
  const [saveIntent, setSaveIntent] = useState(false);

  // ── #2503: Complete session mutation + play-record polling ───────────────
  const completeLiveSession = useCompleteLiveSession(sessionId ?? '');
  // ── #2575: diary write-path mutation ──────────────────────────────────────
  const addDiary = useAddDiaryEntry(sessionId ?? '');
  // Destructure stable members (code-review IMPORTANT 4 — the hook returns a new
  // object literal each render; depending on the whole object re-memoizes every
  // poll tick). `start` is a stable useCallback.
  const {
    status: resolveStatus,
    playRecordId: resolvedPlayRecordId,
    start: startResolvePlayRecord,
  } = useResolvePlayRecord();

  // ── URL state SSOT ────────────────────────────────────────────────────────
  const tab = parseLiveTab(searchParams.get('tab'));
  const mobileTab = parseMobileTab(searchParams.get('mtab'));
  const mobileSheetOpen = parseMobileSheetOpen(searchParams.get('msheet'));
  const fixtureVariantParam = searchParams.get('fixture');

  // State override hatch (dev/visual-test builds only)
  const stateOverride: SessionLiveUiState | null = STATE_OVERRIDE_ENABLED
    ? parseStateOverride(new URLSearchParams(searchParams.toString()))
    : null;

  // Dialog state derived from URL — Interactions mounts actual dialog components
  const dialogState: SessionLiveDialogState = deriveSessionLiveDialogState(
    new URLSearchParams(searchParams.toString())
  );

  // ── Data: fixture or real hook ────────────────────────────────────────────
  const fixture: LiveSessionFixture | null = useMemo(() => {
    if (!IS_VISUAL_TEST_BUILD) return null;
    return resolveFixtureVariant(fixtureVariantParam);
  }, [fixtureVariantParam]);

  // Real data hook — disabled when fixture is active or sessionId is null.
  // ADR-083 Fase 1 (#2501): load the canonical LiveGameSession aggregate
  // (LiveSessionDto) — the one the wizards actually create — instead of the empty
  // GameSession shell, which returned 404 for funnel-created sessions.
  const sessionQuery = useLiveSession(
    sessionId ?? '',
    /* enabled= */ !IS_VISUAL_TEST_BUILD && sessionId != null
  );

  // ── SSE hook (Interactions sub-PR) ───────────────────────────────────────
  // Wired when NOT in fixture mode AND session has loaded successfully.
  // Contract §2.2: useSessionLiveStream mounts ONLY after parent success.
  const liveStream = useSessionLiveStream({
    sessionId,
    enabled:
      !IS_VISUAL_TEST_BUILD &&
      sessionId != null &&
      sessionQuery.isSuccess &&
      sessionQuery.data != null,
  });

  // ── #2575: hydrate historical diary entries on load ───────────────────────
  // Previously the diary was SSE-passive only (reopening a session showed no prior entries
  // until new SSE events arrived). These are merged ahead of the live SSE events below.
  const diaryQuery = useLiveSessionDiary(
    sessionId ?? '',
    /* enabled= */ !IS_VISUAL_TEST_BUILD &&
      sessionId != null &&
      sessionQuery.isSuccess &&
      sessionQuery.data != null
  );

  // ── FSM derivation ────────────────────────────────────────────────────────
  const realUiState = useMemo<SessionLiveUiState>(() => {
    if (fixture != null) return 'default'; // fixture always renders default shell
    return deriveSessionLiveUiState({
      sessionId,
      isLoading: sessionQuery.isLoading,
      isError: sessionQuery.isError,
      hasData: sessionQuery.data != null,
    });
  }, [fixture, sessionId, sessionQuery.isLoading, sessionQuery.isError, sessionQuery.data]);

  const effectiveUiState: SessionLiveUiState = stateOverride ?? realUiState;

  // ── Active session data ───────────────────────────────────────────────────
  // Priority: fixture > composed live state > DTO proxy
  const activeSession: LiveSessionFixture | null = useMemo(() => {
    if (fixture != null) return fixture;
    const dto = sessionQuery.data;
    if (dto == null) return null;

    // ADR-083 Fase 1 (#2501): LiveSessionDto players already carry a stable id +
    // displayName, and the DTO exposes status/currentTurnIndex/currentTurnPlayerId
    // — all consumed directly by composeSessionLiveState (designed for LiveSessionDto).
    // #2575: merge the hydrated historical diary (GET /diary) with the live SSE stream —
    // deduped by entryId (hydrated wins) and re-sorted by timestamp so the composed actionLog
    // stays chronological. See mergeHydratedDiary for the ordering rationale.
    const mergedEvents = mergeHydratedDiary(diaryQuery.data ?? [], liveStream.events, dto.id);
    // Compose live state from DTO + hydrated diary + accumulated SSE events.
    const liveState = composeSessionLiveState(dto, mergedEvents);

    // #2505: derive viewerRole from currentUser.id matched against dto.players.
    // BE PlayerRole has 'Moderator' which FE ParticipantRole does not — map to 'Player'.
    const currentUserId = currentUser?.id ?? '';
    const viewerPlayer = dto.players.find(p => p.userId === currentUserId);
    const derivedRole = viewerPlayer?.role;
    // #4750: the creator of the session is its host — the server checks `CreatedByUserId` — even
    // when the wizard wrote every player by name and none is linked to the account.
    const isCreator = isSessionCreator(dto, currentUserId);
    const viewerRole = deriveViewerRole(derivedRole, isCreator);

    return {
      id: dto.id,
      name: `Sessione ${dto.id.slice(0, 8)}`,
      status: toHeaderStatus(dto.status, liveState.status),
      viewerRole,
      viewerId: viewerPlayer?.id ?? '',
      currentTurn: liveState.currentTurn,
      totalTurns: liveState.totalTurns,
      activePlayerId: liveState.activePlayerId,
      players: liveState.players,
      // #4755: a confirmed score reached no entry of «Eventi»; the cells of the sheet are the session's.
      // `intl`, not `t`: `t` is a new function at every render, and it would rebuild the session at every render too.
      actionLog: withRoundScoreEntries(liveState.actionLog, dto, score =>
        intl.formatMessage(
          { id: 'pages.sessionLive.actionLog.scoreEntry' },
          {
            dimension: score.dimension,
            round: score.round,
            value: score.unit ? `${score.value} ${score.unit}` : score.value,
          }
        )
      ),
    };
  }, [fixture, sessionQuery.data, liveStream.events, diaryQuery.data, currentUser?.id, intl]);

  // #4238 A4: the assistant answers the owner of the session (`CreatedByUserId`), as the server
  // checks. Not `viewerRole`: that comes from the player linked to the user, and an owner who is
  // not at the table as a player would lose the panel the server still lets them use.
  const isSessionOwner = isSessionCreator(sessionQuery.data, currentUser?.id);
  // #4780: the night that still holds this completed game open, said to its creator; null otherwise.
  const nightLeftOpenId = nightSittingLeftOpen(sessionQuery.data, currentUser?.id);

  // #4763: pause, resume, end and adding players are the creator's (the server answers 403 to anyone
  // else), and a concluded game has nothing left to control. The visual-test fixture has no account:
  // there the Host fixture plays the creator.
  const controlsTheGame = fixture != null ? fixture.viewerRole === 'Host' : isSessionOwner;
  const canControl = controlsTheGame && activeSession?.status !== 'Completed';

  // #4763: the end of the game seen from another device. The header reads `Completed` from the DTO
  // (`toHeaderStatus`) and `session:endgame` does not change it, so without a refetch a second device
  // kept «In pausa» with the timer running. The refetched DTO also carries `completedAt`, which stops it.
  const refetchLiveSession = useRefetchLiveSession(sessionId);
  // #5464: the bar of the game in progress, on every other page, reads the server: a start, a pause and a resume that
  // went through must tell it.
  const invalidateInProgress = useInvalidateInProgressLiveSession();
  const endgameEventCount = useMemo(
    () => liveStream.events.filter(e => e.type === 'session:endgame').length,
    [liveStream.events]
  );
  useEffect(() => {
    if (endgameEventCount === 0) return;
    refetchLiveSession();
  }, [endgameEventCount, refetchLiveSession]);
  // #5592: a `session:score` names one cell, not a total. The totals of the roster and the
  // cells of the score sheet are the session's, and on a device that did not write nothing
  // else rereads it before the `staleTime`. The writer's own read comes from its mutation too.
  // #4728: an undo that empties a cell sends `session:score-removed`, which reads the same way.
  const scoreEventCount = useMemo(
    () =>
      liveStream.events.filter(
        e => e.type === 'session:score' || e.type === 'session:score-removed'
      ).length,
    [liveStream.events]
  );
  useEffect(() => {
    if (scoreEventCount === 0) return;
    refetchLiveSession();
  }, [scoreEventCount, refetchLiveSession]);

  // #3025 L1: mirror the opaque live game-state into the store — hydrate from the DTO,
  // then let the latest `session:game-state` SSE event win. L3 flavors read `s.gameState`.
  // #3050: match the event's sessionId so a previous session's game-state (still in the
  // accumulator for the frame before it clears) can never bleed into this session's store.
  useEffect(() => {
    const dtoState = sessionQuery.data?.gameState ?? null;
    const latest = [...liveStream.events]
      .reverse()
      .find(e => e.type === 'session:game-state' && e.sessionId === sessionId);
    useLiveSessionStore
      .getState()
      .setGameState(latest && latest.type === 'session:game-state' ? latest.state : dtoState);
  }, [sessionQuery.data?.gameState, liveStream.events, sessionId]);

  // #2483 Task 2: reactive selector for turnOrderType — must be declared before
  // turnRendererState useMemo (which appears in the i18n labels section below).
  const storeTurnOrderType = useLiveSessionStore(s => s.turnOrderType);

  // ── Navigation handlers ───────────────────────────────────────────────────

  /** Build a new search string preserving params not in overrides. */
  const buildQuery = useCallback(
    (overrides: Partial<Record<string, string | null>>): string => {
      const next = new URLSearchParams(searchParams.toString());
      Object.entries(overrides).forEach(([k, v]) => {
        if (v == null || v === '') next.delete(k);
        else next.set(k, v);
      });
      const qs = next.toString();
      return qs ? `?${qs}` : '';
    },
    [searchParams]
  );

  const handleTabChange = useCallback(
    (next: LiveTab) => {
      // G1 #2374 sess.46r — default 'score' is omitted from URL (clean bookmark surface).
      const val = next === 'score' ? null : next;
      router.replace(`${pathname}${buildQuery({ tab: val })}`, { scroll: false });
    },
    [router, pathname, buildQuery]
  );

  const handleMobileTabChange = useCallback(
    (next: LiveTab) => {
      // Default 'score' is omitted from URL (clean bookmark surface).
      const val = next === 'score' ? null : next;
      router.replace(`${pathname}${buildQuery({ mtab: val })}`, { scroll: false });
    },
    [router, pathname, buildQuery]
  );

  const handleMobileSheetOpenChange = useCallback(
    (open: boolean) => {
      // Default 'closed' is omitted from URL (clean bookmark surface).
      const val = open ? 'open' : null;
      router.replace(`${pathname}${buildQuery({ msheet: val })}`, { scroll: false });
    },
    [router, pathname, buildQuery]
  );

  /** Dialog dismiss/open handler — updates ?dialog= URL param.
   *  'none' removes the param (clears dialog from URL). */
  const handleDialogChange = useCallback(
    (next: SessionLiveDialogState) => {
      const val = next === 'none' ? null : next;
      router.replace(`${pathname}${buildQuery({ dialog: val })}`, { scroll: false });
    },
    [router, pathname, buildQuery]
  );

  /** Exit handler: navigate to /sessions/{sessionId} (D.3 summary route). */
  const handleExit = useCallback(() => {
    router.push(sessionId ? `/sessions/${sessionId}` : '/sessions');
  }, [router, sessionId]);

  const handleRetry = useCallback(() => {
    void sessionQuery.refetch?.();
  }, [sessionQuery]);

  const handleBack = useCallback(() => {
    router.push('/sessions');
  }, [router]);

  // ── #2503: Endgame trigger (Host-only) ────────────────────────────────────
  const handleRequestEndgame = useCallback(() => {
    setEndgameConfirmOpen(true);
  }, []);

  /**
   * Confirm endgame → capture the pre-complete most-recent record id (baseline,
   * code-review CRITICAL 2) BEFORE POST /complete, then complete + start polling
   * with that baseline so resolution skips any pre-existing record for the game.
   */
  const handleConfirmEndgame = useCallback(async () => {
    if (sessionId == null) return;
    setEndgameConfirmOpen(false);

    const gameId = sessionQuery.data?.gameId;

    // Capture baseline BEFORE completing — awaited so the new record cannot leak
    // into the snapshot (race-free identification of the auto-created record).
    let previousRecordId: string | null = null;
    if (gameId) {
      try {
        const baseline = await api.playRecords.getHistory({ gameId, pageSize: 1 });
        previousRecordId = baseline.records[0]?.id ?? null;
      } catch {
        previousRecordId = null;
      }
    }

    completeLiveSession.mutate(undefined, {
      onSuccess: () => {
        handleDialogChange('endgame');
        if (gameId) startResolvePlayRecord(gameId, previousRecordId);
      },
      onError: (err: Error) => {
        // AC-MEDIA-4 + #4844: a 409 means the game cannot be ended from its state — most often because
        // it is already over, but also because it never started. Until #4844 every 409 here said
        // «Partita già conclusa», to a game nobody had started. The code says which; the endgame
        // dialog stays closed and no polling starts.
        const conflictKey = liveSessionConflictKey(err);
        if (conflictKey != null) {
          toast.error(t(conflictKey), { id: 'endgame-already-completed' });
        }
        // Other errors: no additional handling (mutation error state is available to callers).
      },
    });
  }, [
    sessionId,
    completeLiveSession,
    handleDialogChange,
    sessionQuery.data?.gameId,
    startResolvePlayRecord,
    t,
  ]);

  /**
   * "Salva partita" CTA — records the intent only; the effect below owns the
   * single navigation path (code-review CRITICAL 1: avoids a button push racing
   * an independent auto-nav effect). If polling is still in-flight the button
   * shows a spinner (saving) and navigation fires once the record resolves.
   */
  const handleSaveGame = useCallback(() => {
    setSaveIntent(true);
  }, []);

  // Single navigation path — fires ONLY after the Host expressed save intent.
  useEffect(() => {
    if (!saveIntent) return;
    const navLinks = getNavigationLinks();
    if (resolveStatus === 'resolved' && resolvedPlayRecordId != null) {
      router.push(navLinks.playRecordDetail(resolvedPlayRecordId));
    } else if (resolveStatus === 'timeout') {
      // Opzione C fallback: record never surfaced → list view.
      router.push(navLinks.playRecords);
    }
  }, [saveIntent, resolveStatus, resolvedPlayRecordId, router]);

  // ── Write actions (Player+Host) ───────────────────────────────────────────
  // Note: scores are written by ScoreTabContent on the LiveGameSession's RoundScores
  // (POST/PUT /live-sessions/{id}/scores, #4156 fetta 2). The polymorphic flow that wrote to
  // /game-sessions/{id}/scores-polymorphic with a live-session id is retired (ADR-089).

  // NOTE: the social-chat POST handler (/game-sessions/{id}/chat) was retired
  // in #2500 Task 4 (AC-CHAT-0). The social endpoint remains available on the backend for
  // SSE-driven action-log entries but is no longer called from this orchestrator.

  const handleAddNote = useCallback(
    // #2575: repointed off the legacy raw fetch to /game-sessions/{id}/diary onto the SP3
    // text-only endpoint via useAddDiaryEntry.
    // #3393 (finding C6): the visibility param was dropped — the SP3 diary command is
    // text-only, so the private/shared distinction was a FE-only decorative affordance.
    async (content: string): Promise<void> => {
      if (sessionId == null) return;

      try {
        await addDiary.mutateAsync({ text: content });
      } catch {
        // Surface the failure to the user so they know the note was not saved
        // (finding #16, SP5-a Task 3) — do not silently lose writes.
        toast.error(t('pages.sessionLive.notes.addNoteErrorToast'), {
          id: 'note-add-error',
        });
      }
    },
    [sessionId, addDiary, t]
  );

  // #4763: Pause and Resume in the top bar did nothing — the bar was mounted without either handler.
  // Both are the creator's (`canControl`), and the session is refetched once the server has answered,
  // so the header does not depend on the SSE event arriving.
  const handlePause = useCallback(async (): Promise<void> => {
    if (sessionId == null || !canControl) return;

    try {
      await api.liveSessions.pauseSession(sessionId);
      refetchLiveSession();
      invalidateInProgress();
    } catch {
      toast.error(t('pages.sessionLive.topBar.pauseErrorToast'), { id: 'session-pause-error' });
    }
  }, [sessionId, canControl, refetchLiveSession, invalidateInProgress, t]);

  const handleResume = useCallback(async (): Promise<void> => {
    if (sessionId == null || !canControl) return;

    try {
      // #4156: the route id is a LiveGameSession id. This called /game-sessions/{id}/resume
      // (SessionTracking), got 404, and — fetch does not throw on 4xx — closed the panel anyway.
      await api.liveSessions.resumeSession(sessionId);
      refetchLiveSession();
      invalidateInProgress();
      handleDialogChange('none');
    } catch {
      // The panel stays open: the session is still paused.
      toast.error(t('pages.sessionLive.topBar.resumeErrorToast'), { id: 'session-resume-error' });
    }
  }, [sessionId, canControl, refetchLiveSession, invalidateInProgress, handleDialogChange, t]);

  // ── i18n labels ───────────────────────────────────────────────────────────
  // Gate A: ICU plural keys resolved here — never in child components.

  const topBarLabels = useMemo<LiveTopBarLabels>((): LiveTopBarLabels => {
    const currentTurn = activeSession?.currentTurn ?? 0;
    const totalTurns = activeSession?.totalTurns ?? 0;
    const sessionName = activeSession?.name ?? '';
    return {
      sessionTitleAriaLabel: t('pages.sessionLive.topBar.sessionTitleAriaLabel', {
        name: sessionName,
      }),
      // A session without a turn limit carries totalTurns 0: "Turno 1/0" is not a count of turns.
      turnLabelResolved:
        totalTurns > 0
          ? t('pages.sessionLive.topBar.turnLabel', { count: currentTurn, total: totalTurns })
          : t('pages.sessionLive.topBar.turnLabelNoTotal', { count: currentTurn }),
      statusInProgress: t('pages.sessionLive.topBar.statusInProgress'),
      statusPaused: t('pages.sessionLive.topBar.statusPaused'),
      statusCompleted: t('pages.sessionLive.topBar.statusCompleted'),
      statusNotStarted: t('pages.sessionLive.topBar.statusNotStarted'),
      startCta: t('pages.sessionLive.topBar.startCta'),
      pauseCta: t('pages.sessionLive.topBar.pauseCta'),
      resumeCta: t('pages.sessionLive.topBar.resumeCta'),
      endgameCta: t('pages.sessionLive.topBar.endgameCta'),
      exitAriaLabel: t('pages.sessionLive.topBar.exitAriaLabel'),
      // G4 — Issue #2355 wiring
      elapsedTimeAriaLabel: t('pages.sessionLive.topBar.elapsedTimeAriaLabel'),
      // SI-4 (#2635) — derived start-time chip
      startedAtChipAriaLabel: t('pages.sessionLive.topBar.startedAtChipAriaLabel'),
      connectionStateAriaLabels: {
        connected: t('pages.sessionLive.topBar.connectionStateConnected'),
        reconnecting: t('pages.sessionLive.topBar.connectionStateReconnecting'),
        failed: t('pages.sessionLive.topBar.connectionStateFailed'),
      },
    };
  }, [t, activeSession?.currentTurn, activeSession?.totalTurns, activeSession?.name]);

  // G4 — Issue #2355: live elapsed time + connection pip wiring
  // #4750: a concluded session stops at `completedAt` instead of counting on.
  const elapsedMs = useElapsedTime(
    sessionQuery.data?.startedAt,
    undefined,
    sessionQuery.data?.status === 'Completed' ? sessionQuery.data.completedAt : null
  );
  // SI-4 (#2635): read-only derived start-time chip label (Invariante 5 — never user-editable).
  const startedAt = sessionQuery.data?.startedAt;
  const startedAtLabel = startedAt
    ? t('pages.sessionLive.topBar.startedAtChip', {
        // Format the instant in the viewer's RESOLVED locale (not the mapper's it-IT default) so an
        // EN user does not get a mixed-language "Started at 5 lug…" chip.
        time: formatSessionStartedAt(startedAt, { locale: intl.locale }),
      })
    : undefined;
  const connectionPipState = mapConnectionState(liveStream.connectionState);

  // G5b #2378 — TurnIndicatorRenderer labels + fixture state memos.
  // Real TurnState wiring deferred to #2389; synthesise RoundRobin from activeSession fields.
  const turnRendererLabels = useMemo<TurnIndicatorRendererLabels>(
    (): TurnIndicatorRendererLabels => ({
      roundRobinHeading: t('pages.sessionLive.turnIndicator.roundRobinHeading'),
      sequentialHeading: t('pages.sessionLive.turnIndicator.sequentialHeading'),
      simultaneousHeading: t('pages.sessionLive.turnIndicator.simultaneousHeading'),
      realtimeHeading: t('pages.sessionLive.turnIndicator.realtimeHeading'),
      noneHeading: t('pages.sessionLive.turnIndicator.noneHeading'),
      customHeading: t('pages.sessionLive.turnIndicator.customHeading'),
      firstPlayerTokenHeading: t('pages.sessionLive.turnIndicator.firstPlayerTokenHeading'),
      unknownTitle: t('pages.sessionLive.turnIndicator.unknownTitle'),
      unknownBody: t('pages.sessionLive.turnIndicator.unknownBody'),
      yourTurnLabel: t('pages.sessionLive.turnIndicator.yourTurnLabel'),
      waitingLabel: t('pages.sessionLive.turnIndicator.waitingLabel'),
      roundCountTemplate:
        (intl.messages['pages.sessionLive.turnIndicator.roundCountTemplate'] as string) ??
        'Round {current} di {total}',
      playOrderHeading: t('pages.sessionLive.turnIndicator.playOrderHeading'),
      firstPlayerTokenHolderTemplate:
        (intl.messages[
          'pages.sessionLive.turnIndicator.firstPlayerTokenHolderTemplate'
        ] as string) ?? 'Token primo giocatore: {playerName}',
    }),
    [t, intl.messages]
  );

  // #2483 Task 4: replace hardcoded RoundRobin with real turnOrderType from store.
  // mapTurnDataToTurnState is pure and handles null/unknown safely (→ 'None' fallback).
  // storeTurnOrderType in deps so the memo re-fires when the DTO hydration effect runs.
  const turnRendererState = useMemo<TurnState>(
    () =>
      mapTurnDataToTurnState(storeTurnOrderType, {
        currentTurn: activeSession?.currentTurn,
        totalTurns: activeSession?.totalTurns,
        activePlayerId: activeSession?.activePlayerId,
        players: activeSession?.players,
      }),
    [storeTurnOrderType, activeSession]
  );

  const turnRendererPlayers = useMemo<ReadonlyArray<TurnPlayerInfo>>(
    () => activeSession?.players.map(p => ({ id: p.id, name: p.name })) ?? [],
    [activeSession]
  );

  const rosterLabels = useMemo<PlayerRosterLiveLabels>((): PlayerRosterLiveLabels => {
    const playerCount = activeSession?.players.length ?? 0;
    return {
      title: t('pages.sessionLive.roster.title'),
      playerCountResolved: t('pages.sessionLive.roster.playerCountTemplate', {
        count: playerCount,
      }),
      onlineLabel: t('pages.sessionLive.roster.onlineLabel'),
      offlineLabel: t('pages.sessionLive.roster.offlineLabel'),
      kickAriaLabelTemplate:
        (intl.messages['pages.sessionLive.roster.kickAriaLabel'] as string) ??
        'Espelli {playerName}',
      roleSpectator: t('pages.sessionLive.roster.roleSpectator'),
      rolePlayer: t('pages.sessionLive.roster.rolePlayer'),
      roleHost: t('pages.sessionLive.roster.roleHost'),
      awaitingConfirmationLabel: t('pages.sessionLive.roster.awaitingConfirmationBadge'),
      addPlayerLabel: t('pages.sessionLive.roster.addPlayerCta'),
    };
  }, [t, intl.messages, activeSession?.players.length]);

  const actionLogLabels = useMemo<ActionLogTimelineLabels>(
    (): ActionLogTimelineLabels => ({
      title: t('pages.sessionLive.actionLog.title'),
      emptyLabel: t('pages.sessionLive.actionLog.emptyLabel'),
      typeScore: t('pages.sessionLive.actionLog.typeScore'),
      typeTool: t('pages.sessionLive.actionLog.typeTool'),
      typeAgent: t('pages.sessionLive.actionLog.typeAgent'),
      typeChat: t('pages.sessionLive.actionLog.typeChat'),
      typePhoto: t('pages.sessionLive.actionLog.typePhoto'),
      typeEvent: t('pages.sessionLive.actionLog.typeEvent'),
      timestampAriaLabel: t('pages.sessionLive.actionLog.timestampAriaLabel'),
    }),
    [t]
  );

  // G1 #2374 T9 sess.46r — bottom-sheet labels (replaces legacy bottom-nav labels).
  const mobileBodyLabels = useMemo<MobileBodyLabels>(
    (): MobileBodyLabels => ({
      openSheetCta: t('pages.sessionLive.mobile.openSheetCta'),
      closeSheetAriaLabel: t('pages.sessionLive.mobile.closeSheetAriaLabel'),
      drawerTitle: t('pages.sessionLive.mobile.drawerTitle'),
      tabsAriaLabel: t('pages.sessionLive.mobile.tabsAriaLabel'),
      tabFlavor: t('pages.sessionLive.rightColumn.tabFlavor'),
      tabScore: t('pages.sessionLive.rightColumn.tabScore'),
      tabTurn: t('pages.sessionLive.rightColumn.tabTurn'),
      tabWidget: t('pages.sessionLive.rightColumn.tabWidget'),
      tabNotes: t('pages.sessionLive.rightColumn.tabNotes'),
      tabPhotos: t('pages.sessionLive.rightColumn.tabPhotos'),
      tabAgent: t('pages.sessionLive.rightColumn.tabAgent'),
    }),
    [t]
  );

  const connectionLostLabels = useMemo<ConnectionLostBannerLabels>(
    (): ConnectionLostBannerLabels => ({
      // Gate A: ICU plural resolved here
      retryCountResolved: t('pages.sessionLive.connectionLost.retryCount', {
        count: liveStream.retryCount,
      }),
      reconnecting: t('pages.sessionLive.connectionLost.reconnecting'),
      degradedPolling: t('pages.sessionLive.connectionLost.degradedPolling'),
      failed: t('pages.sessionLive.connectionLost.failed'),
      manualRetryLabel: t('pages.sessionLive.connectionLost.manualRetryLabel'),
    }),
    [t, liveStream.retryCount]
  );

  const rightColumnTabsLabels = useMemo<RightColumnTabsLabels>(
    (): RightColumnTabsLabels => ({
      tabsAriaLabel: t('pages.sessionLive.rightColumn.tabsAriaLabel'),
      tabFlavor: t('pages.sessionLive.rightColumn.tabFlavor'),
      tabScore: t('pages.sessionLive.rightColumn.tabScore'),
      tabTurn: t('pages.sessionLive.rightColumn.tabTurn'),
      tabWidget: t('pages.sessionLive.rightColumn.tabWidget'),
      tabNotes: t('pages.sessionLive.rightColumn.tabNotes'),
      tabPhotos: t('pages.sessionLive.rightColumn.tabPhotos'),
      tabAgent: t('pages.sessionLive.rightColumn.tabAgent'),
    }),
    [t]
  );

  // G5c #2376 — ToolkitRenderer labels (all 6 widget sub-namespaces).
  // Gate A: aria templates that use ICU-like {name}/{label} placeholders are
  // pulled from intl.messages directly (they are not ICU plural — just runtime
  // string-replace in each widget component) to avoid double-escaping.
  const toolkitRendererLabels = useMemo<ToolkitRendererLabels>(
    (): ToolkitRendererLabels => ({
      title: t('pages.sessionLive.toolkitRenderer.title'),
      emptyTitle: t('pages.sessionLive.toolkitRenderer.emptyTitle'),
      emptyBody: t('pages.sessionLive.toolkitRenderer.emptyBody'),
      unknownTitle: t('pages.sessionLive.toolkitRenderer.unknownTitle'),
      unknownBody: t('pages.sessionLive.toolkitRenderer.unknownBody'),
      expandAriaTemplate:
        (intl.messages['pages.sessionLive.toolkitRenderer.expandAriaTemplate'] as string) ??
        'Espandi widget {name}',
      collapseAriaTemplate:
        (intl.messages['pages.sessionLive.toolkitRenderer.collapseAriaTemplate'] as string) ??
        'Collassa widget {name}',
      randomGenerator: {
        heading: t('pages.sessionLive.toolkitRenderer.randomGenerator.heading'),
        rollLabel: t('pages.sessionLive.toolkitRenderer.randomGenerator.rollLabel'),
        lastLabel: t('pages.sessionLive.toolkitRenderer.randomGenerator.lastLabel'),
      },
      turnManager: {
        heading: t('pages.sessionLive.toolkitRenderer.turnManager.heading'),
        prevLabel: t('pages.sessionLive.toolkitRenderer.turnManager.prevLabel'),
        nextLabel: t('pages.sessionLive.toolkitRenderer.turnManager.nextLabel'),
        turnOfLabel: t('pages.sessionLive.toolkitRenderer.turnManager.turnOfLabel'),
        phaseLabel: t('pages.sessionLive.toolkitRenderer.turnManager.phaseLabel'),
      },
      scoreTracker: {
        heading: t('pages.sessionLive.toolkitRenderer.scoreTracker.heading'),
        incrementAriaTemplate:
          (intl.messages[
            'pages.sessionLive.toolkitRenderer.scoreTracker.incrementAriaTemplate'
          ] as string) ?? 'Aumenta punteggio {name}',
        decrementAriaTemplate:
          (intl.messages[
            'pages.sessionLive.toolkitRenderer.scoreTracker.decrementAriaTemplate'
          ] as string) ?? 'Diminuisci punteggio {name}',
      },
      resourceManager: {
        heading: t('pages.sessionLive.toolkitRenderer.resourceManager.heading'),
        sharedHeading: t('pages.sessionLive.toolkitRenderer.resourceManager.sharedHeading'),
        incrementAriaTemplate:
          (intl.messages[
            'pages.sessionLive.toolkitRenderer.resourceManager.incrementAriaTemplate'
          ] as string) ?? 'Aumenta {label}',
        decrementAriaTemplate:
          (intl.messages[
            'pages.sessionLive.toolkitRenderer.resourceManager.decrementAriaTemplate'
          ] as string) ?? 'Diminuisci {label}',
      },
      noteManager: {
        heading: t('pages.sessionLive.toolkitRenderer.noteManager.heading'),
        inputAriaLabel: t('pages.sessionLive.toolkitRenderer.noteManager.inputAriaLabel'),
        savingLabel: t('pages.sessionLive.toolkitRenderer.noteManager.savingLabel'),
        savedLabel: t('pages.sessionLive.toolkitRenderer.noteManager.savedLabel'),
      },
      whiteboard: {
        heading: t('pages.sessionLive.toolkitRenderer.whiteboard.heading'),
        toolPenLabel: t('pages.sessionLive.toolkitRenderer.whiteboard.toolPenLabel'),
        toolEraserLabel: t('pages.sessionLive.toolkitRenderer.whiteboard.toolEraserLabel'),
        toolCircleLabel: t('pages.sessionLive.toolkitRenderer.whiteboard.toolCircleLabel'),
        placeholderLabel: t('pages.sessionLive.toolkitRenderer.whiteboard.placeholderLabel'),
      },
    }),
    [t, intl.messages]
  );

  const notesLabels = useMemo<LiveSessionNotesLabels>(
    (): LiveSessionNotesLabels => ({
      title: t('pages.sessionLive.notes.title'),
      inputAriaLabel: t('pages.sessionLive.notes.inputAriaLabel'),
      addAriaLabel: t('pages.sessionLive.notes.addAriaLabel'),
      emptyMessage: t('pages.sessionLive.notes.emptyMessage'),
    }),
    [t]
  );

  // ── Derived data for components ───────────────────────────────────────────
  //
  // ADR-083 Fase 1 (#2501): the polymorphic REST hydration of scoringType/
  // scoreData/turnOrderType (Block B #2389 / #2430 / #2483) was removed when the
  // loader switched to the canonical LiveGameSession aggregate. LiveSessionDto is
  // round-based and exposes none of those polymorphic fields; on the real funnel
  // they were always undefined (empty GameSession shell), so the effects never ran
  // in production. The store is still consumed below and may be populated via
  // SignalR; wiring round-based scoring from LiveSessionDto.roundScores/
  // scoringConfig is deferred to Fase 2.

  // ── G5c #2376: Zustand toolkit renderer store ─────────────────────────────
  // Store starts empty; real hydration via useQuery(['toolkit', sessionId]) is a
  // follow-up PR that wires GET /api/v1/toolkits/{toolkitId}/widgets.
  // No `onWidgetConfigChange` below (#3954): the backend has no route for a widget's config,
  // so a change has nowhere to go until one exists.
  const toolkitWidgets = useToolkitRendererStore(s => s.widgets);
  const toolkitOpenId = useToolkitRendererStore(s => s.openWidgetId);
  const setToolkitOpen = useToolkitRendererStore(s => s.setOpenWidget);

  // Map active session players for ScoreTracker widget
  const toolkitPlayers = useMemo(
    () => activeSession?.players.map(p => ({ id: p.id, name: p.name })) ?? [],
    [activeSession]
  );

  // #4156 (D5): the legacy session agent — launch, RAG chat, ask-agent with photos — left /live.
  // Its place in the main column is the in-game assistant (A4 of #4238).
  const liveSessionDto = sessionQuery.data;

  // #4787: a session left `Created` (the start failed after its retry, a player did not get in, or it
  // predates #4781) had no way to start from here. Only its creator may: `StartLiveSessionCommandHandler`
  // answers 403 to anyone else, and `viewerRole` `Host` also covers whoever merely holds the first seat.
  // The ref, not the state, is the guard: two taps in the same frame both read the old state.
  const [startPending, setStartPending] = useState(false);
  const startInFlightRef = useRef(false);
  const handleStart = useCallback(async (): Promise<void> => {
    if (sessionId == null || !isSessionOwner || startInFlightRef.current) return;
    // Nobody to play: the server refuses, and not always in a way that says why (a 409 for a session
    // opened from a typed game name, a validation error for one from the catalog). Say it here.
    if (!(liveSessionDto?.players ?? []).some(p => p.isActive)) {
      toast.error(t('pages.sessionLive.topBar.startNeedsPlayerToast'), {
        id: 'session-start-error',
      });
      return;
    }
    startInFlightRef.current = true;
    setStartPending(true);
    try {
      let conflict = false;
      try {
        await api.liveSessions.startSession(sessionId);
      } catch (err) {
        if (err instanceof ConflictError || (err as { statusCode?: number })?.statusCode === 409) {
          conflict = true;
        } else {
          toast.error(t('pages.sessionLive.topBar.startErrorToast'), { id: 'session-start-error' });
          return;
        }
      }
      // #5464: a start that went through, or whose answer was lost (a 409 can be that), is the game of the bar.
      invalidateInProgress();
      // `refetch` does not throw: it resolves with the result, `data` being what the server now says.
      const refreshed = await sessionQuery.refetch();
      // A 409 means "cannot be started from here". Often that is a start that went through and whose
      // answer was lost (the client retries POSTs on 502/503): the session is no longer unstarted, and
      // there is nothing to report. If it still is, the start was refused: do not stay silent.
      if (conflict && isUnstarted(refreshed?.data?.status)) {
        toast.error(t('pages.sessionLive.topBar.startErrorToast'), { id: 'session-start-error' });
      }
    } finally {
      startInFlightRef.current = false;
      setStartPending(false);
    }
  }, [sessionId, isSessionOwner, liveSessionDto, sessionQuery, invalidateInProgress, t]);

  // ── G6a #2787: per-game Catan flavor (conditional tab) ────────────────────
  const showFlavorTab = hasFlavor(liveSessionDto?.gameSlug);

  // #2787: current phase name for the flavor turn header. Fetched only when a flavor
  // tab exists; TurnPhasesDto returns hasPhases:false/currentPhaseName:null → graceful.
  const phasesQuery = useLiveSessionPhases(sessionId ?? '', showFlavorTab && sessionId != null);
  const catanPhaseName = phasesQuery.data?.currentPhaseName ?? null;

  // #2787: never strand the user on ?tab=flavor / ?mtab=flavor when the game has
  // no flavor (e.g. a stale bookmark carried to a non-catan session) — the flavor
  // tab button is hidden (showFlavorTab=false), so fall the panel back to 'score'.
  const effectiveTab: LiveTab = tab === 'flavor' && !showFlavorTab ? 'score' : tab;
  const effectiveMobileTab: LiveTab =
    mobileTab === 'flavor' && !showFlavorTab ? 'score' : mobileTab;

  // #2588 A4: SignalR connection for dispute hydration.
  // Mounted once at orchestrator level so DisputeResolved events populate
  // useLiveSessionStore.disputes even when the user is on another tab.
  // Self-tears-down on unmount/sessionId change (hook contract).
  // Disabled in fixture/visual-test builds to avoid real hub connections.
  useSignalRSession(!fixture ? (sessionId ?? '') : '');

  // ── Chat messages from SSE events ────────────────────────────────────────
  // ActionLogTimeline uses activeSession.actionLog directly; this extraction
  // is no longer needed and has been removed to avoid unused-var lint errors.

  // ── Notes from SSE events ────────────────────────────────────────────────
  const noteEntries = useMemo(() => {
    if (activeSession == null) return [];
    return activeSession.actionLog
      .filter(e => e.type === 'event')
      .map(e => ({
        id: e.id,
        // #5640: the account id of the author, not its display name; null when the account is gone (#5515).
        authorId: e.authorId ?? null,
        authorName: e.authorName,
        content: e.content,
        timestamp: e.timestamp,
      }));
  }, [activeSession]);

  // ── Pause/endgame data from liveState ────────────────────────────────────
  // Extract pause/endgame metadata for dialog components.
  // Foundation proxy: SSE events not yet received — typed null until SSE delivers them.
  const pauseEvent = useMemo<{ pausedBy: string; pausedAt: string } | null>(() => {
    if (activeSession == null) return null;
    // Interactions sub-PR: will extract from liveStream.events when SSE delivers 'SessionPaused'
    return null;
  }, [activeSession]);

  const endgameEvent = useMemo<{ endedAt: string; endedBy: string } | null>(() => {
    if (activeSession == null) return null;
    // Interactions sub-PR: will extract from liveStream.events when SSE delivers 'SessionEnded'
    return null;
  }, [activeSession]);

  // ── Mobile main content (G1 #2374 T9 sess.46r) ───────────────────────────
  // Full-width LEFT-equivalent: the action log.
  // Mirrors the desktop LEFT 60% column (see desktopMainColumn below).
  // MUST be declared BEFORE any early return per react-hooks/rules-of-hooks.
  // #4729: the assistant's notice of a game without a rulebook leads to the upload of the game's PDFs.
  const assistantGameId = sessionQuery.data?.gameId ?? null;
  const mobileMainContent = useMemo<React.ReactNode>(() => {
    if (activeSession == null) return null;
    return (
      <div className="flex flex-col gap-3">
        {isSessionOwner && sessionId ? (
          <SessionAssistantPanel sessionId={sessionId} gameId={assistantGameId} compact />
        ) : null}
        <ActionLogTimeline entries={activeSession.actionLog} labels={actionLogLabels} compact />
      </div>
    );
  }, [activeSession, actionLogLabels, isSessionOwner, sessionId, assistantGameId]);

  // ── Mobile bottom-sheet content (G1 #2374 T9 sess.46r) ───────────────────
  // Same switch as desktopRightColumn (DRY): score / turn / widget / notes.
  // Hosted inside MobileBottomSheetDrawer via MobileBody.sheetContent prop.
  const mobileSheetContent = useMemo<React.ReactNode>(() => {
    if (activeSession == null) return null;
    switch (effectiveMobileTab) {
      case 'flavor':
        return liveSessionDto != null ? (
          <FlavorRenderer
            gameSlug={liveSessionDto.gameSlug}
            view="live"
            session={liveSessionDto}
            viewerRole={activeSession.viewerRole}
            sessionId={liveSessionDto.id}
            phaseName={catanPhaseName}
            className="p-3"
          />
        ) : null;
      case 'turn':
        return (
          <div className="flex flex-col gap-4 p-3">
            <TurnIndicatorRenderer
              state={turnRendererState}
              players={turnRendererPlayers}
              viewerId={activeSession.viewerId}
              compact
              labels={turnRendererLabels}
            />
            <PlayerRosterLive
              players={activeSession.players}
              viewerId={activeSession.viewerId}
              viewerRole={activeSession.viewerRole}
              onAddPlayer={canControl ? handleAddPlayer : undefined}
              labels={rosterLabels}
            />
          </div>
        );
      case 'widget':
        return (
          <ToolkitRenderer
            widgets={toolkitWidgets}
            openWidgetId={toolkitOpenId}
            onOpenWidgetChange={setToolkitOpen}
            players={toolkitPlayers}
            labels={toolkitRendererLabels}
          />
        );
      case 'notes':
        return (
          <LiveSessionNotes
            notes={noteEntries}
            viewerRole={activeSession.viewerRole}
            viewerUserId={currentUser?.id ?? ''}
            onAddNote={handleAddNote}
            labels={notesLabels}
          />
        );
      case 'photos':
        return (
          <PhotosTabContent
            sessionId={sessionId ?? ''}
            userId={currentUser?.id ?? ''}
            currentTurn={activeSession.currentTurn}
          />
        );
      case 'agent':
        return (
          <AgentDisputeTabContent
            sessionId={sessionId ?? ''}
            players={activeSession.players.map(p => ({
              id: p.id,
              name:
                ('displayName' in p ? (p.displayName as string | undefined) : undefined) ?? p.name,
            }))}
          />
        );
      case 'score':
      default:
        return (
          <ScoreTabContent
            sessionId={sessionId ?? ''}
            session={liveSessionDto}
            viewerRole={activeSession.viewerRole}
            className="p-2"
          />
        );
    }
  }, [
    effectiveMobileTab,
    activeSession,
    liveSessionDto,
    catanPhaseName,
    sessionId,
    currentUser?.id,
    turnRendererState,
    turnRendererPlayers,
    turnRendererLabels,
    rosterLabels,
    handleAddPlayer,
    canControl,
    toolkitWidgets,
    toolkitOpenId,
    setToolkitOpen,
    toolkitPlayers,
    toolkitRendererLabels,
    noteEntries,
    handleAddNote,
    notesLabels,
  ]);

  // ── ConnectionLostBanner — shown for non-healthy SSE states ──────────────
  const showConnectionBanner =
    !IS_VISUAL_TEST_BUILD &&
    (liveStream.connectionState === 'reconnecting' ||
      liveStream.connectionState === 'degraded-polling' ||
      liveStream.connectionState === 'failed');

  // ── Render ────────────────────────────────────────────────────────────────

  // FSM loading shell
  if (effectiveUiState === 'loading') {
    return (
      <div
        data-slot="session-live-view"
        data-ui-state="loading"
        data-theme="dark"
        className="flex flex-col min-h-screen bg-background"
      >
        <LoadingShell ariaLabel={t('pages.sessionLive.loading.ariaLabel')} />
      </div>
    );
  }

  // FSM error shell
  if (effectiveUiState === 'error') {
    return (
      <div
        data-slot="session-live-view"
        data-ui-state="error"
        data-theme="dark"
        className="flex flex-col min-h-screen bg-background"
      >
        <ErrorShell
          title={t('pages.sessionLive.error.title')}
          description={t('pages.sessionLive.error.description')}
          ctaRetry={t('pages.sessionLive.error.ctaRetry')}
          onRetry={handleRetry}
        />
      </div>
    );
  }

  // FSM not-found shell (Cells 1 and 4)
  if (effectiveUiState === 'not-found') {
    return (
      <div
        data-slot="session-live-view"
        data-ui-state="not-found"
        data-theme="dark"
        className="flex flex-col min-h-screen bg-background"
      >
        <NotFoundShell
          title={t('pages.sessionLive.notFound.title')}
          description={t('pages.sessionLive.notFound.description')}
          ctaBack={t('pages.sessionLive.notFound.ctaBack')}
          onBack={handleBack}
        />
      </div>
    );
  }

  // FSM default shell (Cell 5) — requires activeSession
  if (activeSession == null) {
    // Guard: effectiveUiState='default' but activeSession null is a race guard.
    return (
      <div
        data-slot="session-live-view"
        data-ui-state="loading"
        data-theme="dark"
        className="flex flex-col min-h-screen bg-background"
      >
        <LoadingShell ariaLabel={t('pages.sessionLive.loading.ariaLabel')} />
      </div>
    );
  }

  // ── Default content ───────────────────────────────────────────────────────
  // (mobileContent declared before early returns per react-hooks/rules-of-hooks)
  //
  // G1 #2374 sess.46r — Desktop refactor from 3-zone (LEFT sidebar + CENTER
  // column + RIGHT tabs) to 2-zone 60/40 grid (LEFT mainColumn + RIGHT tabs).
  // TurnIndicator + PlayerRosterLive moved to RIGHT 'turn' tab (D-6).
  // LEFT mainColumn: the in-game assistant (A4 of #4238, owner only) above ActionLogTimeline.
  // The legacy agent chat (ChatAgentPanel) sat there until #4156 (D5).

  const desktopMainColumn = (
    <div className="flex min-h-0 flex-1 flex-col gap-3 overflow-hidden p-3">
      {isSessionOwner && sessionId ? (
        <SessionAssistantPanel
          sessionId={sessionId}
          gameId={assistantGameId}
          className="max-h-[60%]"
        />
      ) : null}
      <ActionLogTimeline entries={activeSession.actionLog} labels={actionLogLabels} />
    </div>
  );

  // Desktop right column: RightColumnTabs with tab content.
  // Tab keys: 'score' | 'turn' | 'widget' | 'notes' (G1 §3 D-2).
  // G5a (#2375): ScoringPanelRenderer replaces hardcoded LiveScoringPanel Points-only view.
  const desktopRightColumn = (
    <RightColumnTabs
      activeTab={effectiveTab}
      onTabChange={handleTabChange}
      labels={rightColumnTabsLabels}
      showFlavorTab={showFlavorTab}
    >
      {effectiveTab === 'flavor' && liveSessionDto != null && (
        <FlavorRenderer
          gameSlug={liveSessionDto.gameSlug}
          view="live"
          session={liveSessionDto}
          viewerRole={activeSession.viewerRole}
          sessionId={liveSessionDto.id}
          phaseName={catanPhaseName}
          className="p-3"
        />
      )}
      {effectiveTab === 'score' && (
        <ScoreTabContent
          sessionId={sessionId ?? ''}
          session={liveSessionDto}
          viewerRole={activeSession.viewerRole}
          className="p-3"
        />
      )}
      {effectiveTab === 'turn' && (
        <div className="flex flex-col gap-4 p-3">
          <TurnIndicatorRenderer
            state={turnRendererState}
            players={turnRendererPlayers}
            viewerId={activeSession.viewerId}
            labels={turnRendererLabels}
          />
          <PlayerRosterLive
            players={activeSession.players}
            viewerId={activeSession.viewerId}
            viewerRole={activeSession.viewerRole}
            onAddPlayer={canControl ? handleAddPlayer : undefined}
            labels={rosterLabels}
          />
        </div>
      )}
      {effectiveTab === 'widget' && (
        <ToolkitRenderer
          widgets={toolkitWidgets}
          openWidgetId={toolkitOpenId}
          onOpenWidgetChange={setToolkitOpen}
          players={toolkitPlayers}
          labels={toolkitRendererLabels}
        />
      )}
      {effectiveTab === 'notes' && (
        <LiveSessionNotes
          notes={noteEntries}
          viewerRole={activeSession.viewerRole}
          viewerUserId={currentUser?.id ?? ''}
          onAddNote={handleAddNote}
          labels={notesLabels}
        />
      )}
      {effectiveTab === 'photos' && (
        <PhotosTabContent
          sessionId={sessionId ?? ''}
          userId={currentUser?.id ?? ''}
          currentTurn={activeSession.currentTurn}
        />
      )}
      {effectiveTab === 'agent' && (
        <AgentDisputeTabContent
          sessionId={sessionId ?? ''}
          players={activeSession.players.map(p => ({
            id: p.id,
            name:
              ('displayName' in p ? (p.displayName as string | undefined) : undefined) ?? p.name,
          }))}
        />
      )}
    </RightColumnTabs>
  );

  return (
    <div
      data-slot="session-live-view"
      data-ui-state="default"
      data-layout="2col-60-40"
      data-theme="dark"
      className="flex flex-col h-screen overflow-hidden bg-background text-foreground"
    >
      {/* Sticky top bar */}
      <LiveTopBar
        sessionName={activeSession.name}
        status={activeSession.status}
        viewerRole={activeSession.viewerRole}
        onExit={handleExit}
        onStart={isSessionOwner ? () => void handleStart() : undefined}
        startPending={startPending}
        onPause={canControl ? () => void handlePause() : undefined}
        onResume={canControl ? () => void handleResume() : undefined}
        onEndgame={canControl ? handleRequestEndgame : undefined}
        labels={topBarLabels}
        elapsedMs={elapsedMs}
        startedAtLabel={startedAtLabel}
        connectionState={connectionPipState}
      />

      {/* #3146 Slice 1 — mobile-only meta strip: surfaces the turn / elapsed /
          derived-start chips that LiveTopBar hides below lg, so session state
          stays visible at a glance on phones. */}
      <LiveMobileMetaStrip
        turnLabel={topBarLabels.turnLabelResolved}
        elapsedLabel={elapsedMs != null ? formatElapsedTime(elapsedMs) : undefined}
        startedAtLabel={startedAtLabel}
        labels={{
          elapsedAriaLabel: topBarLabels.elapsedTimeAriaLabel,
          startedAtAriaLabel: topBarLabels.startedAtChipAriaLabel,
        }}
      />

      {/* ConnectionLostBanner — SSE non-healthy states */}
      {showConnectionBanner && (
        <div className="px-4 pt-2">
          <ConnectionLostBanner
            kind={
              liveStream.connectionState === 'reconnecting'
                ? 'reconnecting'
                : liveStream.connectionState === 'degraded-polling'
                  ? 'degraded-polling'
                  : 'failed'
            }
            retryCount={liveStream.retryCount}
            retryAt={liveStream.retryAt}
            onManualRetry={
              liveStream.connectionState !== 'reconnecting' ? liveStream.reconnect : undefined
            }
            labels={connectionLostLabels}
          />
        </div>
      )}

      {/* #4780: the game is over but its night still counts it in progress — «Completa partita» is there. */}
      {nightLeftOpenId && (
        <div className="px-4 pt-2">
          <div
            role="status"
            data-slot="session-live-night-still-open"
            className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-border bg-card px-3 py-2 text-sm text-foreground"
          >
            <span>{t('pages.sessionLive.nightStillOpen.message')}</span>
            <Link
              href={`/game-nights/${nightLeftOpenId}/live`}
              className="font-semibold text-primary underline-offset-2 hover:underline"
            >
              {t('pages.sessionLive.nightStillOpen.cta')}
            </Link>
          </div>
        </div>
      )}

      {/* Desktop 2-zone 60/40 layout (lg+) — G1 #2374 */}
      <DesktopBody mainColumn={desktopMainColumn} rightColumn={desktopRightColumn} />

      {/* Mobile bottom-sheet pattern (< lg) — G1 #2374 T9 sess.46r */}
      <MobileBody
        mainContent={mobileMainContent}
        sheetOpen={mobileSheetOpen}
        onSheetOpenChange={handleMobileSheetOpenChange}
        sheetActiveTab={effectiveMobileTab}
        onSheetTabChange={handleMobileTabChange}
        sheetContent={mobileSheetContent}
        labels={mobileBodyLabels}
        showFlavorTab={showFlavorTab}
      />

      {/* Lazy dialogs — mounted from ?dialog= URL param */}
      {dialogState === 'pause' && (
        <Suspense fallback={null}>
          <PauseOverlay
            pausedBy={pauseEvent?.pausedBy ?? '—'}
            pausedAt={pauseEvent?.pausedAt ?? '—'}
            viewerRole={activeSession.viewerRole}
            onResume={canControl ? () => void handleResume() : undefined}
            onClose={() => handleDialogChange('none')}
            labels={{
              title: t('pages.sessionLive.pauseOverlay.title'),
              resumeCta: t('pages.sessionLive.pauseOverlay.resumeCta'),
              closeCta: t('pages.sessionLive.pauseOverlay.closeCta'),
              closeAriaLabel: t('pages.sessionLive.pauseOverlay.closeAriaLabel'),
            }}
          />
        </Suspense>
      )}

      {dialogState === 'endgame' && (
        <Suspense fallback={null}>
          <EndgameDialog
            // #4156 fetta 2: the totals the backend recalculates from RoundScores (ADR-089).
            // Without the DTO (the visual-test fixture) the adapted players keep the dialog
            // renderable.
            finalScores={
              liveSessionDto != null
                ? finalScores(liveSessionDto)
                : activeSession.players.map(p => ({
                    playerName: p.name,
                    score: p.score,
                    isWinner: false,
                  }))
            }
            endedAt={endgameEvent?.endedAt ?? '—'}
            endedBy={endgameEvent?.endedBy ?? '—'}
            recordId={resolvedPlayRecordId}
            onAcknowledge={() => handleDialogChange('none')}
            onSave={hasRequiredRole(activeSession.viewerRole, 'Host') ? handleSaveGame : undefined}
            saving={saveIntent && resolveStatus === 'resolving'}
            labels={{
              title: t('pages.sessionLive.endgameDialog.title'),
              winnerLabel: t('pages.sessionLive.endgameDialog.winnerLabel'),
              acknowledgeCta: t('pages.sessionLive.endgameDialog.acknowledgeCta'),
              viewSummaryCta: t('pages.sessionLive.endgameDialog.viewSummaryCta'),
              saveGameCta: t('pages.sessionLive.endgameDialog.saveGameCta'),
              savingLabel: t('pages.sessionLive.endgameDialog.savingLabel'),
            }}
          />
        </Suspense>
      )}

      {/* #2503: Endgame confirm dialog — Host-only, shown before POST /complete */}
      {endgameConfirmOpen && (
        <div
          role="alertdialog"
          aria-modal="true"
          aria-labelledby="endgame-confirm-title"
          data-slot="endgame-confirm-dialog"
          className="fixed inset-0 z-50 flex items-center justify-center bg-foreground/80"
        >
          <div className="w-full max-w-sm rounded-xl border border-border/60 bg-card p-6 shadow-2xl">
            <h2 id="endgame-confirm-title" className="mb-2 text-base font-semibold text-foreground">
              {t('pages.sessionLive.endgameConfirm.title')}
            </h2>
            <p className="mb-6 text-sm text-muted-foreground">
              {t('pages.sessionLive.endgameConfirm.body')}
            </p>
            <div className="flex gap-3">
              <button
                type="button"
                onClick={() => setEndgameConfirmOpen(false)}
                data-slot="endgame-confirm-cancel"
                className="flex-1 rounded-lg border border-border px-4 py-2.5 text-sm
                  font-medium text-foreground hover:bg-muted
                  focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
              >
                {t('pages.sessionLive.endgameConfirm.cancelCta')}
              </button>
              <button
                type="button"
                onClick={() => void handleConfirmEndgame()}
                disabled={completeLiveSession.isPending}
                data-slot="endgame-confirm-cta"
                className="flex-1 rounded-lg bg-destructive px-4 py-2.5 text-sm font-semibold
                  text-destructive-foreground hover:opacity-90 disabled:opacity-60
                  focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
              >
                {t('pages.sessionLive.endgameConfirm.confirmCta')}
              </button>
            </div>
          </div>
        </div>
      )}

      {/* #2505: Host-only AddPlayerDialog — uses dto.players for color slots (LiveSessionFixturePlayer has no color field) */}
      {addPlayerOpen && sessionId != null && (
        <Suspense fallback={null}>
          <AddPlayerDialog
            sessionId={sessionId}
            players={sessionQuery.data?.players ?? []}
            open={addPlayerOpen}
            onClose={() => setAddPlayerOpen(false)}
            labels={{
              dialogTitle: t('pages.sessionLive.roster.addPlayerDialogTitle'),
              guestTab: t('pages.sessionLive.roster.guestTab'),
              registeredTab: t('pages.sessionLive.roster.registeredTab'),
              displayNameLabel: t('pages.sessionLive.roster.displayNameLabel'),
              displayNamePlaceholder: t('pages.sessionLive.roster.displayNamePlaceholder'),
              searchUserPlaceholder: t('pages.sessionLive.roster.searchUserPlaceholder'),
              confirmCta: t('pages.sessionLive.roster.confirmCta'),
              cancelCta: t('pages.sessionLive.roster.cancelCta'),
              awaitingConfirmationHint: t('pages.sessionLive.roster.awaitingConfirmationHint'),
              searchNoResultsHint: t('pages.sessionLive.roster.searchNoResultsHint'),
              addAsGuestCta: t('pages.sessionLive.roster.addAsGuestCta'),
              errorProposalDeclined: t('pages.sessionLive.roster.errorProposalDeclined'),
              errorNoColorAvailable: t('pages.sessionLive.roster.errorNoColorAvailable'),
              errorDuplicateName: t('pages.sessionLive.roster.errorDuplicateName'),
              errorColorTaken: t('pages.sessionLive.roster.errorColorTaken'),
              errorGeneric: t('pages.sessionLive.roster.errorGeneric'),
            }}
          />
        </Suspense>
      )}
    </div>
  );
}
