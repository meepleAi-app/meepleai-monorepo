/**
 * Session Store Tests (Issue #3163, rewritten for Issue #5041)
 *
 * Tests for session state management using liveSessionsClient.
 */

import { renderHook, act } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';

import { useSessionStore } from '../session-store';
import { inProgressLiveSessionKey } from '@/hooks/queries/useInProgressLiveSession';
import { libraryHomeKey } from '@/lib/library/library-home-cache';
import type { LiveSessionDto } from '@/lib/api/schemas/live-sessions.schemas';
import { getQueryClient } from '@/lib/queryClient';

// Mock the api module
const mockGetSession = vi.fn();
const mockGetByCode = vi.fn();
const mockPauseSession = vi.fn();
const mockResumeSession = vi.fn();
const mockCompleteSession = vi.fn();

vi.mock('@/lib/api', () => ({
  api: {
    liveSessions: {
      getSession: (...args: unknown[]) => mockGetSession(...args),
      getByCode: (...args: unknown[]) => mockGetByCode(...args),
      pauseSession: (...args: unknown[]) => mockPauseSession(...args),
      resumeSession: (...args: unknown[]) => mockResumeSession(...args),
      completeSession: (...args: unknown[]) => mockCompleteSession(...args),
      getActive: vi.fn().mockResolvedValue([]),
      removePlayer: vi.fn(),
      recordScore: vi.fn(),
      getScores: vi.fn().mockResolvedValue([]),
    },
  },
}));

const makeMockSession = (overrides: Partial<LiveSessionDto> = {}): LiveSessionDto =>
  ({
    id: 'session-1',
    code: 'ABC123',
    gameId: null,
    gameName: null,
    gameImageUrl: null,
    hostUserId: 'user-1',
    hostDisplayName: 'Host',
    status: 'InProgress',
    maxPlayers: 10,
    isPublic: false,
    location: null,
    notes: null,
    players: [],
    roundScores: [],
    createdAt: new Date().toISOString(),
    startedAt: null,
    completedAt: null,
    agentMode: 'None',
    ...overrides,
  }) as LiveSessionDto;

describe('session-store', () => {
  beforeEach(() => {
    // Reset store before each test
    useSessionStore.getState().reset();
    vi.clearAllMocks();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  describe('joinSession', () => {
    it('should join a session by code', async () => {
      const mockSession = makeMockSession({ id: 'session-2', code: 'XYZ789' });

      mockGetByCode.mockResolvedValueOnce(mockSession);

      const { result } = renderHook(() => useSessionStore());

      await act(async () => {
        await result.current.joinSession('XYZ789');
      });

      expect(result.current.activeSession).toEqual(mockSession);
      expect(result.current.isLoading).toBe(false);
    });

    it('should handle invalid session codes (404)', async () => {
      mockGetByCode.mockRejectedValueOnce(new Error('Failed to join session'));

      const { result } = renderHook(() => useSessionStore());

      await expect(async () => {
        await act(async () => {
          await result.current.joinSession('INVALID');
        });
      }).rejects.toThrow();

      expect(result.current.error).toBeTruthy();
    });
  });

  describe('session lifecycle', () => {
    it('should pause a session', async () => {
      const mockSession = makeMockSession({
        id: 'session-5',
        status: 'InProgress',
      });

      mockPauseSession.mockResolvedValueOnce(undefined);

      const { result } = renderHook(() => useSessionStore());
      act(() => {
        useSessionStore.setState({ activeSession: mockSession });
      });

      await act(async () => {
        await result.current.pauseSession();
      });

      expect(result.current.activeSession?.status).toBe('Paused');
    });

    it('should resume a session', async () => {
      const mockSession = makeMockSession({
        id: 'session-6',
        status: 'Paused',
      });

      mockResumeSession.mockResolvedValueOnce(undefined);

      const { result } = renderHook(() => useSessionStore());
      act(() => {
        useSessionStore.setState({ activeSession: mockSession });
      });

      await act(async () => {
        await result.current.resumeSession();
      });

      expect(result.current.activeSession?.status).toBe('InProgress');
    });

    // #5464: the dashboard's session panel pauses, resumes and completes through this store, which has no hook to ask
    // the QueryClient with. The bar of the game in progress, on every page, and the «in corso» of a card on the library
    // home read the server: both follow the answer.
    describe.each([
      ['pause', 'pauseSession', mockPauseSession, 'InProgress'],
      ['resume', 'resumeSession', mockResumeSession, 'Paused'],
      ['complete', 'completeSession', mockCompleteSession, 'InProgress'],
    ] as const)('%s and the bar of the game in progress', (_name, action, mock, from) => {
      it('invalidates the bar and the library home once the server has answered', async () => {
        mock.mockResolvedValueOnce(undefined);
        const invalidate = vi.spyOn(getQueryClient(), 'invalidateQueries');
        act(() => {
          useSessionStore.setState({ activeSession: makeMockSession({ status: from }) });
        });

        await act(async () => {
          await useSessionStore.getState()[action]();
        });

        expect(invalidate).toHaveBeenCalledWith({ queryKey: inProgressLiveSessionKey });
        expect(invalidate).toHaveBeenCalledWith({ queryKey: libraryHomeKey });
      });

      it('leaves it alone when the server refuses', async () => {
        mock.mockRejectedValueOnce(new Error('409'));
        const invalidate = vi.spyOn(getQueryClient(), 'invalidateQueries');
        act(() => {
          useSessionStore.setState({ activeSession: makeMockSession({ status: from }) });
        });

        await act(async () => {
          await useSessionStore
            .getState()
            [action]()
            .catch(() => undefined);
        });

        expect(invalidate).not.toHaveBeenCalledWith({ queryKey: inProgressLiveSessionKey });
        expect(invalidate).not.toHaveBeenCalledWith({ queryKey: libraryHomeKey });
      });
    });
  });

  // ── activeTool (Issue #4974) ──────────────────────────────────────────────

  describe('activeTool', () => {
    it('defaults to scoreboard', () => {
      const { result } = renderHook(() => useSessionStore());
      expect(result.current.activeTool).toBe('scoreboard');
    });

    it('updates activeTool via setActiveTool', () => {
      const { result } = renderHook(() => useSessionStore());
      act(() => {
        result.current.setActiveTool('dice');
      });
      expect(result.current.activeTool).toBe('dice');
    });

    it('switches between all base tools', () => {
      const { result } = renderHook(() => useSessionStore());
      const tools = ['scoreboard', 'turn-order', 'dice', 'whiteboard'] as const;
      for (const tool of tools) {
        act(() => {
          result.current.setActiveTool(tool);
        });
        expect(result.current.activeTool).toBe(tool);
      }
    });

    it('accepts custom tool IDs (string)', () => {
      const { result } = renderHook(() => useSessionStore());
      act(() => {
        result.current.setActiveTool('custom-dice-tool');
      });
      expect(result.current.activeTool).toBe('custom-dice-tool');
    });

    it('resets activeTool to scoreboard on reset()', () => {
      const { result } = renderHook(() => useSessionStore());
      act(() => {
        result.current.setActiveTool('whiteboard');
      });
      expect(result.current.activeTool).toBe('whiteboard');

      act(() => {
        result.current.reset();
      });
      expect(result.current.activeTool).toBe('scoreboard');
    });
  });
});
