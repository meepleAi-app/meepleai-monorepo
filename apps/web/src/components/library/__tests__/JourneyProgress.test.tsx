/**
 * JourneyProgress Tests
 * Issue #4949: Collapsible journey progress banner for new players
 *
 * Test Coverage:
 * - Banner renders when journey incomplete
 * - Banner hidden when all steps completed
 * - Banner hidden after dismiss click (localStorage set)
 * - Banner respects prior localStorage dismissal
 * - Collapse/expand toggle
 * - Step states: completed (teal), active (orange), pending (muted)
 * - Active KB step shows progress detail text
 * - Step 1 complete when gameId provided
 * - Step 1 complete when privateGamesData has totalCount > 0
 * - Steps 2-5 driven by query data
 * - Step "Chat": done with at least one question asked on the game (`useGameQuestions`, #5367), and it leads to the
 *   chat of the private game
 */

import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';

import { JourneyProgress } from '../JourneyProgress';

// ============================================================================
// Mocks
// ============================================================================

vi.mock('@/hooks/queries/usePdfProcessingStatus', () => ({
  usePdfProcessingStatus: vi.fn(),
}));

vi.mock('@/hooks/queries/useGameQuestions', () => ({
  useGameQuestions: vi.fn(),
}));

vi.mock('@tanstack/react-query', async importOriginal => {
  const actual = await importOriginal<typeof import('@tanstack/react-query')>();
  return {
    ...actual,
    useQuery: vi.fn(),
  };
});

vi.mock('@/lib/api', () => ({
  api: {
    library: {
      getPrivateGames: vi.fn(),
    },
  },
}));

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const { usePdfProcessingStatus } = (await import('@/hooks/queries/usePdfProcessingStatus')) as any;
// eslint-disable-next-line @typescript-eslint/no-explicit-any
const { useGameQuestions } = (await import('@/hooks/queries/useGameQuestions')) as any;
// eslint-disable-next-line @typescript-eslint/no-explicit-any
const { useQuery } = (await import('@tanstack/react-query')) as any;

// ============================================================================
// Helpers
// ============================================================================

function mockAllHooks({
  privateGamesCount = 0,
  pdfStatus = undefined as { status: string; progress?: number | null } | undefined,
  pdfError = false,
  pdfLoading = false,
  /** How many questions the user asked on the game (the hook returns at most the last three). */
  questionCount = 0,
} = {}) {
  useQuery.mockReturnValue({
    data: privateGamesCount > 0 ? { totalCount: privateGamesCount } : undefined,
    isLoading: false,
  });

  usePdfProcessingStatus.mockReturnValue({
    data: pdfStatus,
    isLoading: pdfLoading,
    isError: pdfError,
  });

  // Issue #4138: il mock di useGameAgents e' uscito con il passo "crea agente".

  // The same shape the hook gives (`GameQuestion[]` through `select`); `undefined` while the thread list loads.
  useGameQuestions.mockReturnValue({
    data: Array.from({ length: questionCount }, (_, i) => ({
      threadId: `thread-${i}`,
      question: `Domanda ${i}`,
      askedAt: '2026-01-01T00:00:00Z',
    })),
  });
}

// ============================================================================
// Tests
// ============================================================================

describe('JourneyProgress', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    // Clear all localStorage entries (component uses per-game keys like
    // 'journey-progress-dismissed-game-1' so we must clear all, not just base key)
    localStorage.clear();
  });

  afterEach(() => {
    localStorage.clear();
  });

  describe('Visibility', () => {
    it('renders when journey is incomplete', () => {
      mockAllHooks();

      render(<JourneyProgress />);

      expect(screen.getByTestId('journey-progress')).toBeInTheDocument();
    });

    // Issue #4138: quattro passi, non cinque. Il passo "crea agente" e' uscito —
    // l'agente e' unico e di sistema — e il percorso va da KB pronta alla chat.
    // La sua assenza e' asserita, cosi' un ritorno fa rosso.
    it('shows the four steps, without a create-agent step', () => {
      mockAllHooks();

      render(<JourneyProgress />);

      expect(screen.getByTestId('journey-step-create-game')).toBeInTheDocument();
      expect(screen.getByTestId('journey-step-upload-pdf')).toBeInTheDocument();
      expect(screen.getByTestId('journey-step-kb-ready')).toBeInTheDocument();
      expect(screen.getByTestId('journey-step-chat')).toBeInTheDocument();
      expect(screen.queryByTestId('journey-step-create-agent')).not.toBeInTheDocument();
    });

    it('hides when already dismissed (localStorage=true)', () => {
      localStorage.setItem('journey-progress-dismissed', 'true');
      mockAllHooks();

      render(<JourneyProgress />);

      expect(screen.queryByTestId('journey-progress')).not.toBeInTheDocument();
    });

    it('hides after user clicks dismiss button', async () => {
      const user = userEvent.setup();
      mockAllHooks();

      render(<JourneyProgress />);
      expect(screen.getByTestId('journey-progress')).toBeInTheDocument();

      await user.click(screen.getByTestId('journey-dismiss-btn'));

      expect(screen.queryByTestId('journey-progress')).not.toBeInTheDocument();
    });

    it('sets localStorage to true after dismiss', async () => {
      const user = userEvent.setup();
      mockAllHooks();

      render(<JourneyProgress />);
      await user.click(screen.getByTestId('journey-dismiss-btn'));

      expect(localStorage.getItem('journey-progress-dismissed')).toBe('true');
    });
  });

  describe('Collapse / Expand', () => {
    it('shows steps by default (not collapsed)', () => {
      mockAllHooks();

      render(<JourneyProgress />);

      expect(screen.getByTestId('journey-steps')).toBeInTheDocument();
    });

    it('hides steps when collapsed', async () => {
      const user = userEvent.setup();
      mockAllHooks();

      render(<JourneyProgress />);

      await user.click(screen.getByTestId('journey-collapse-btn'));

      expect(screen.queryByTestId('journey-steps')).not.toBeInTheDocument();
    });

    it('shows steps again after re-expanding', async () => {
      const user = userEvent.setup();
      mockAllHooks();

      render(<JourneyProgress />);

      await user.click(screen.getByTestId('journey-collapse-btn'));
      await user.click(screen.getByTestId('journey-collapse-btn'));

      expect(screen.getByTestId('journey-steps')).toBeInTheDocument();
    });
  });

  describe('Step 1: Crea gioco', () => {
    it('step 1 is "active" when no private games and no gameId', () => {
      mockAllHooks({ privateGamesCount: 0 });

      render(<JourneyProgress />);

      expect(screen.getByTestId('journey-step-create-game')).toHaveAttribute(
        'data-status',
        'active'
      );
    });

    it('step 1 is "completed" when private games exist', () => {
      mockAllHooks({ privateGamesCount: 1 });

      render(<JourneyProgress />);

      expect(screen.getByTestId('journey-step-create-game')).toHaveAttribute(
        'data-status',
        'completed'
      );
    });

    it('step 1 is "completed" when gameId prop is provided', () => {
      mockAllHooks();

      render(<JourneyProgress gameId="game-1" />);

      expect(screen.getByTestId('journey-step-create-game')).toHaveAttribute(
        'data-status',
        'completed'
      );
    });
  });

  describe('Step 2: Carica PDF', () => {
    it('step 2 is "pending" when no pdf and step 1 incomplete', () => {
      mockAllHooks({ privateGamesCount: 0 });

      render(<JourneyProgress />);

      expect(screen.getByTestId('journey-step-upload-pdf')).toHaveAttribute(
        'data-status',
        'pending'
      );
    });

    it('step 2 is "active" when game exists but no PDF', () => {
      mockAllHooks({ privateGamesCount: 1 });

      render(<JourneyProgress gameId="game-1" />);

      // No pdf status (undefined) with no error → step 2 active
      expect(screen.getByTestId('journey-step-upload-pdf')).toHaveAttribute(
        'data-status',
        'active'
      );
    });

    it('step 2 is "completed" when PDF status exists', () => {
      mockAllHooks({
        pdfStatus: { status: 'pending' },
      });

      render(<JourneyProgress gameId="game-1" />);

      expect(screen.getByTestId('journey-step-upload-pdf')).toHaveAttribute(
        'data-status',
        'completed'
      );
    });

    it('step 2 is "active" when PDF query returns 404 error (no PDF uploaded)', () => {
      // When API returns 404, the hook sets isError=true and data=undefined
      // hasPdf = !!gameId && !pdfLoading && !pdfError && pdfStatus !== undefined
      // With pdfError=true, hasPdf is false → step 2 is active (game exists)
      mockAllHooks({ pdfError: true });

      render(<JourneyProgress gameId="game-1" />);

      expect(screen.getByTestId('journey-step-upload-pdf')).toHaveAttribute(
        'data-status',
        'active'
      );
    });
  });

  describe('Step 3: KB pronta', () => {
    it('step 3 is "active" with progress detail when processing', () => {
      mockAllHooks({
        pdfStatus: { status: 'processing', progress: 68 },
      });

      render(<JourneyProgress gameId="game-1" />);

      expect(screen.getByTestId('journey-step-kb-ready')).toHaveAttribute('data-status', 'active');

      expect(screen.getByTestId('journey-step-detail-kb-ready')).toHaveTextContent('68%');
    });

    it('step 3 is "active" when processing with null progress', () => {
      mockAllHooks({
        pdfStatus: { status: 'processing', progress: null },
      });

      render(<JourneyProgress gameId="game-1" />);

      const detail = screen.getByTestId('journey-step-detail-kb-ready');
      expect(detail).toHaveTextContent('Indicizzazione in corso');
    });

    it('step 3 is "completed" when indexed', () => {
      mockAllHooks({
        pdfStatus: { status: 'indexed' },
      });

      render(<JourneyProgress gameId="game-1" />);

      expect(screen.getByTestId('journey-step-kb-ready')).toHaveAttribute(
        'data-status',
        'completed'
      );
    });

    it('step 3 shows no detail when indexed', () => {
      mockAllHooks({
        pdfStatus: { status: 'indexed' },
      });

      render(<JourneyProgress gameId="game-1" />);

      expect(screen.queryByTestId('journey-step-detail-kb-ready')).not.toBeInTheDocument();
    });
  });

  describe('Step 4: Chat', () => {
    // #5367: the journey is about a private game, and its chat is the one of the game, at `/library/private/[id]/agent`.
    // The step led to the page of the game (#5315), one tap away from the chat.
    it('passo «Chat» da fare porta alla chat del gioco privato', () => {
      mockAllHooks({
        pdfStatus: { status: 'indexed' },
        questionCount: 0,
      });

      render(<JourneyProgress gameId="game-1" />);

      expect(screen.getByRole('link', { name: 'Chat' })).toHaveAttribute(
        'href',
        '/library/private/game-1/agent'
      );
    });

    // D-4: the step used to read `chat_sessions`, which a private game can never have (FK to `shared_games`), so it
    // could not complete for it. The questions of the game come from its chat threads, private or not.
    it('passo «Chat» completo con almeno una domanda sul gioco privato', async () => {
      mockAllHooks({
        pdfStatus: { status: 'indexed' },
        questionCount: 1,
      });

      render(<JourneyProgress gameId="game-1" />);

      // Steps 1-3 are done, so the chat was the last one: the journey is complete and closes itself.
      await waitFor(() => {
        expect(localStorage.getItem('journey-progress-dismissed-game-1')).toBe('true');
      });
      expect(screen.queryByTestId('journey-progress')).not.toBeInTheDocument();
      expect(useGameQuestions).toHaveBeenCalledWith('game-1');
    });

    it('step 4 is "active" when agent exists but no chats', () => {
      mockAllHooks({
        pdfStatus: { status: 'indexed' },
        questionCount: 0,
      });

      render(<JourneyProgress gameId="game-1" />);

      expect(screen.getByTestId('journey-step-chat')).toHaveAttribute('data-status', 'active');
    });

    it('auto-dismisses when step 4 (chat) is also completed (all steps done)', async () => {
      // When all 4 steps are complete, component auto-dismisses
      mockAllHooks({
        pdfStatus: { status: 'indexed' },
        questionCount: 1,
      });

      render(<JourneyProgress gameId="game-1" />);

      await waitFor(() => {
        expect(screen.queryByTestId('journey-progress')).not.toBeInTheDocument();
      });
    });

    it('step 4 asks for the questions of the game of the journey, and without a game it is not completed', () => {
      // The hook returns questions that belong to the game it is given: nothing here can come from another game.
      mockAllHooks({ questionCount: 2 });

      render(<JourneyProgress />);

      expect(useGameQuestions).toHaveBeenCalledWith(undefined);
      expect(screen.getByTestId('journey-step-chat')).toHaveAttribute('data-status', 'pending');
    });
  });

  describe('Complete journey auto-dismiss', () => {
    it('hides banner when all 5 steps are completed', async () => {
      mockAllHooks({
        privateGamesCount: 1,
        pdfStatus: { status: 'indexed' },
        questionCount: 1,
      });

      render(<JourneyProgress gameId="game-1" />);

      await waitFor(() => {
        expect(screen.queryByTestId('journey-progress')).not.toBeInTheDocument();
      });
    });

    it('sets localStorage when all steps complete', async () => {
      mockAllHooks({
        privateGamesCount: 1,
        pdfStatus: { status: 'indexed' },
        questionCount: 1,
      });

      render(<JourneyProgress gameId="game-1" />);

      await waitFor(() => {
        // Component uses per-game key when gameId is provided
        expect(localStorage.getItem('journey-progress-dismissed-game-1')).toBe('true');
      });
    });
  });

  describe('Accessibility', () => {
    it('has region role with label', () => {
      mockAllHooks();

      render(<JourneyProgress />);

      expect(
        screen.getByRole('region', { name: /Percorso di configurazione/i })
      ).toBeInTheDocument();
    });

    it('has list role for steps container', () => {
      mockAllHooks();

      render(<JourneyProgress />);

      expect(screen.getByRole('list')).toBeInTheDocument();
    });

    it('dismiss button has accessible label', () => {
      mockAllHooks();

      render(<JourneyProgress />);

      expect(screen.getByRole('button', { name: /Chiudi percorso/i })).toBeInTheDocument();
    });
  });

  // #5085: the labels failed AA on the light banner (teal-600 3.6:1, orange-600 3.53:1, a pending step under
  // opacity-40 1.87:1). jsdom computes no colours, so the contrast is measured in a browser (PR #5085, 5.12:1 or
  // more in both themes); this pins what was measured: the shades, and no opacity on the steps.
  describe('Step label contrast (#5085)', () => {
    it('carries each state in the measured shades, with no opacity on the steps', () => {
      mockAllHooks({ privateGamesCount: 1 });

      render(<JourneyProgress gameId="game-1" />);

      const label = (id: string) =>
        screen.getByTestId(`journey-step-${id}`).querySelector('span.text-xs');
      expect(label('create-game')).toHaveClass('text-teal-700', 'dark:text-teal-300');
      expect(label('upload-pdf')).toHaveClass('text-orange-700', 'dark:text-orange-300');
      expect(label('chat')).toHaveClass('text-muted-foreground');

      // The whole banner, root included: an opacity anywhere above a label lowers its contrast too.
      const banner = screen.getByTestId('journey-progress');
      const dimmed = [banner, ...banner.querySelectorAll('*')].filter(
        el =>
          !el.closest('[aria-hidden="true"]') &&
          /(^|\s)opacity-/.test(el.getAttribute('class') ?? '')
      );
      expect(dimmed).toEqual([]);
    });

    it('shows the 10 px detail of the active step in the measured shade', () => {
      // orange-500 there was about 3:1; the detail now takes the active label's orange-700 (5.12:1 measured).
      mockAllHooks({ privateGamesCount: 1, pdfStatus: { status: 'processing', progress: 68 } });

      render(<JourneyProgress gameId="game-1" />);

      expect(screen.getByTestId('journey-step-detail-kb-ready')).toHaveClass(
        'text-orange-700',
        'dark:text-orange-300'
      );
    });
  });
});
