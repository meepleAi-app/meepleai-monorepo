/**
 * Session Store — Rewritten for Sessions Redesign (Issue #5041)
 *
 * Zustand store for LiveGameSession lifecycle and real-time state.
 * Uses liveSessionsClient + sessionTrackingClient instead of raw fetch.
 *
 * Features:
 * - Session lifecycle: join, pause, resume, complete. A game is created and started by the «Chi gioca?» sheet, in one
 *   request (#5315): the store's own create → seat → start path, used only by the toolkit launcher, went with it.
 * - Real-time score updates via SSE
 * - Optimistic UI for score submissions
 * - Player management
 * - Active tool tracking
 */

import { create } from 'zustand';
import { devtools } from 'zustand/middleware';

import { invalidateLiveSessionDependents } from '@/hooks/queries/useInProgressLiveSession';
import { api } from '@/lib/api';
import { RateLimitError } from '@/lib/api/core/errors';
import type {
  LiveSessionDto,
  LiveSessionSummaryDto,
  LiveSessionRoundScoreDto,
  LiveSessionStatus,
  RecordScoreRequest,
} from '@/lib/api/schemas/live-sessions.schemas';
import { getQueryClient } from '@/lib/queryClient';

/**
 * #5464: the bar of the game in progress, on every page, reads `GET /live-sessions/in-progress`, and the library home
 * shows «in corso» on a card. A store is not a component and has no hook to ask the QueryClient with, so it asks the
 * browser's one (the one `QueryProvider` gives the app): a pause, a resume and a completion that went through must
 * tell both, and `invalidateLiveSessionDependents` is the one place that does.
 */
function invalidateInProgressBar(): void {
  invalidateLiveSessionDependents(getQueryClient());
}

/**
 * Active tool identifier. Base tools have fixed IDs; custom toolkit tools use their name.
 * Issue #4973: Session Tool Rail.
 */
export type ToolId = 'scoreboard' | 'turn-order' | 'dice' | 'whiteboard' | string;

/**
 * Session Store State
 */
export interface SessionStore {
  // State
  activeSession: LiveSessionDto | null;
  activeSessions: LiveSessionSummaryDto[];
  scores: LiveSessionRoundScoreDto[];
  isLoading: boolean;
  error: string | null;

  /** Currently active tool in the session Tool Rail (Issue #4974) */
  activeTool: ToolId;

  // Actions — Session Lifecycle
  joinSession: (code: string) => Promise<LiveSessionDto>;
  loadSession: (sessionId: string) => Promise<void>;
  loadActiveSessions: () => Promise<void>;
  pauseSession: () => Promise<void>;
  resumeSession: () => Promise<void>;
  completeSession: () => Promise<void>;

  // Actions — Players
  removePlayer: (playerId: string) => Promise<void>;

  // Actions — Scoring
  recordScore: (request: RecordScoreRequest) => Promise<void>;
  loadScores: () => Promise<void>;

  /** Set the active tool in the Tool Rail */
  setActiveTool: (tool: ToolId) => void;

  // SSE Integration
  handleScoreUpdate: (score: LiveSessionRoundScoreDto) => void;
  handleSessionUpdate: (session: LiveSessionDto) => void;

  // Reset
  reset: () => void;
}

const initialState = {
  activeSession: null as LiveSessionDto | null,
  activeSessions: [] as LiveSessionSummaryDto[],
  scores: [] as LiveSessionRoundScoreDto[],
  isLoading: false,
  error: null as string | null,
  activeTool: 'scoreboard' as ToolId,
};

export const useSessionStore = create<SessionStore>()(
  devtools(
    (set, get) => ({
      ...initialState,

      // ========== Join Session ==========
      joinSession: async (code: string) => {
        set({ isLoading: true, error: null }, false, 'joinSession/start');
        try {
          const session = await api.liveSessions.getByCode(code);
          set({ activeSession: session, isLoading: false }, false, 'joinSession/success');
          return session;
        } catch (err) {
          // #4912: past 30 lookups a minute the server answers 429; that is not a wrong code.
          const msg =
            err instanceof RateLimitError
              ? 'Troppi tentativi: aspetta un minuto prima di riprovare.'
              : err instanceof Error
                ? err.message
                : 'Failed to join session';
          set({ error: msg, isLoading: false }, false, 'joinSession/error');
          throw err;
        }
      },

      // ========== Load Session ==========
      loadSession: async (sessionId: string) => {
        set({ isLoading: true, error: null }, false, 'loadSession/start');
        try {
          const session = await api.liveSessions.getSession(sessionId);
          set(
            {
              activeSession: session,
              scores: session.roundScores,
              isLoading: false,
            },
            false,
            'loadSession/success'
          );
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to load session';
          set({ error: msg, isLoading: false }, false, 'loadSession/error');
          throw err;
        }
      },

      // ========== Load Active Sessions ==========
      loadActiveSessions: async () => {
        set({ isLoading: true, error: null }, false, 'loadActiveSessions/start');
        try {
          const sessions = await api.liveSessions.getActive();
          set({ activeSessions: sessions, isLoading: false }, false, 'loadActiveSessions/success');
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to load sessions';
          set({ error: msg, isLoading: false }, false, 'loadActiveSessions/error');
          throw err;
        }
      },

      // ========== Pause Session ==========
      pauseSession: async () => {
        const { activeSession } = get();
        if (!activeSession) throw new Error('No active session');

        set({ isLoading: true, error: null }, false, 'pauseSession/start');
        try {
          await api.liveSessions.pauseSession(activeSession.id);
          invalidateInProgressBar();
          set(
            state => ({
              activeSession: state.activeSession
                ? { ...state.activeSession, status: 'Paused' as LiveSessionStatus }
                : null,
              isLoading: false,
            }),
            false,
            'pauseSession/success'
          );
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to pause session';
          set({ error: msg, isLoading: false }, false, 'pauseSession/error');
          throw err;
        }
      },

      // ========== Resume Session ==========
      resumeSession: async () => {
        const { activeSession } = get();
        if (!activeSession) throw new Error('No active session');

        set({ isLoading: true, error: null }, false, 'resumeSession/start');
        try {
          await api.liveSessions.resumeSession(activeSession.id);
          invalidateInProgressBar();
          set(
            state => ({
              activeSession: state.activeSession
                ? { ...state.activeSession, status: 'InProgress' as LiveSessionStatus }
                : null,
              isLoading: false,
            }),
            false,
            'resumeSession/success'
          );
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to resume session';
          set({ error: msg, isLoading: false }, false, 'resumeSession/error');
          throw err;
        }
      },

      // ========== Complete Session ==========
      completeSession: async () => {
        const { activeSession } = get();
        if (!activeSession) throw new Error('No active session');

        set({ isLoading: true, error: null }, false, 'completeSession/start');
        try {
          await api.liveSessions.completeSession(activeSession.id);
          invalidateInProgressBar();
          set(
            state => ({
              activeSession: state.activeSession
                ? { ...state.activeSession, status: 'Completed' as LiveSessionStatus }
                : null,
              isLoading: false,
            }),
            false,
            'completeSession/success'
          );
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to complete session';
          set({ error: msg, isLoading: false }, false, 'completeSession/error');
          throw err;
        }
      },

      // ========== Remove Player ==========
      removePlayer: async (playerId: string) => {
        const { activeSession } = get();
        if (!activeSession) throw new Error('No active session');

        try {
          await api.liveSessions.removePlayer(activeSession.id, playerId);
          set(
            state => ({
              activeSession: state.activeSession
                ? {
                    ...state.activeSession,
                    players: state.activeSession.players.filter(p => p.id !== playerId),
                  }
                : null,
            }),
            false,
            'removePlayer/success'
          );
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to remove player';
          set({ error: msg }, false, 'removePlayer/error');
          throw err;
        }
      },

      // ========== Record Score (Optimistic UI) ==========
      recordScore: async (request: RecordScoreRequest) => {
        const { activeSession } = get();
        if (!activeSession) throw new Error('No active session');

        // Optimistic update
        const optimisticScore: LiveSessionRoundScoreDto = {
          playerId: request.playerId,
          round: request.round,
          dimension: request.dimension,
          value: request.value,
          unit: request.unit ?? null,
          recordedAt: new Date().toISOString(),
        };

        set(
          state => ({
            scores: [...state.scores, optimisticScore],
          }),
          false,
          'recordScore/optimistic'
        );

        try {
          await api.liveSessions.recordScore(activeSession.id, request);
        } catch (err) {
          // Revert optimistic update
          set(
            state => ({
              scores: state.scores.filter(
                s =>
                  !(
                    s.playerId === request.playerId &&
                    s.round === request.round &&
                    s.dimension === request.dimension &&
                    s.recordedAt === optimisticScore.recordedAt
                  )
              ),
              error: err instanceof Error ? err.message : 'Failed to record score',
            }),
            false,
            'recordScore/error'
          );
          throw err;
        }
      },

      // ========== Load Scores ==========
      loadScores: async () => {
        const { activeSession } = get();
        if (!activeSession) return;

        try {
          const scores = await api.liveSessions.getScores(activeSession.id);
          set({ scores }, false, 'loadScores/success');
        } catch (err) {
          const msg = err instanceof Error ? err.message : 'Failed to load scores';
          set({ error: msg }, false, 'loadScores/error');
        }
      },

      // ========== Active Tool ==========
      setActiveTool: (tool: ToolId) => {
        set({ activeTool: tool }, false, 'setActiveTool');
      },

      // ========== SSE Integration ==========
      handleScoreUpdate: (score: LiveSessionRoundScoreDto) => {
        set(
          state => ({
            scores: [
              ...state.scores.filter(
                s =>
                  !(
                    s.playerId === score.playerId &&
                    s.round === score.round &&
                    s.dimension === score.dimension
                  )
              ),
              score,
            ],
          }),
          false,
          'handleScoreUpdate'
        );
      },

      handleSessionUpdate: (session: LiveSessionDto) => {
        set({ activeSession: session }, false, 'handleSessionUpdate');
      },

      // ========== Reset ==========
      reset: () => {
        set(initialState, false, 'reset');
      },
    }),
    { name: 'SessionStore' }
  )
);
