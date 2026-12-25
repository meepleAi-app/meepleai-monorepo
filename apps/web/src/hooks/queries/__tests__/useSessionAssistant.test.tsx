/**
 * useSessionAssistant — #4238 A4 (#4373).
 *
 * The panel disables the other confirm buttons while one confirmation is in flight, but two taps
 * can land in the same tick, before the re-render that disables them. The hook is the guard that
 * holds then: these tests call it directly, with no button in between.
 */

import type { ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { ApiError, ConflictError } from '@/lib/api/core/errors';
import type {
  AssistantProposalDto,
  SessionAssistantPanelDto,
  UndoScoreRequest,
} from '@/lib/api/schemas/live-sessions.schemas';

import { liveSessionKeys } from '../useLiveSession';
import { useSessionAssistant } from '../useSessionAssistant';

const getAssistant =
  vi.fn<(sessionId: string, language?: string) => Promise<SessionAssistantPanelDto>>();
const confirmAssistantProposal =
  vi.fn<
    (sessionId: string, proposalId: string, points?: number) => Promise<AssistantProposalDto>
  >();
const undoScore = vi.fn<(sessionId: string, request: UndoScoreRequest) => Promise<void>>();

vi.mock('@/lib/api', () => ({
  api: {
    liveSessions: {
      getAssistant: (sessionId: string, language?: string) => getAssistant(sessionId, language),
      confirmAssistantProposal: (sessionId: string, proposalId: string, points?: number) =>
        confirmAssistantProposal(sessionId, proposalId, points),
      rejectAssistantProposal: vi.fn(),
      undoScore: (sessionId: string, request: UndoScoreRequest) => undoScore(sessionId, request),
    },
  },
}));

vi.mock('@/lib/session-live/assistant-stream', () => ({ askSessionAssistant: vi.fn() }));

function proposal(id: string, kind = 'Score'): AssistantProposalDto {
  return {
    id,
    kind,
    status: 'Pending',
    messageId: 'm2',
    summary: id,
  };
}

function wrapper({ children }: { children: ReactNode }) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}

beforeEach(() => {
  getAssistant.mockReset();
  confirmAssistantProposal.mockReset();
  undoScore.mockReset();
  getAssistant.mockResolvedValue({
    availability: { enabled: true, code: null },
    messages: [],
    proposals: [proposal('p1'), proposal('p2', 'AdvanceTurn')],
  });
});

describe('useSessionAssistant (#4373)', () => {
  it('two confirmations in the same tick start only the first', async () => {
    let finish!: (value: AssistantProposalDto) => void;
    confirmAssistantProposal.mockReturnValue(new Promise(resolve => (finish = resolve)));

    const { result } = renderHook(() => useSessionAssistant('live-1', 'it'), { wrapper });
    await waitFor(() => expect(result.current.proposals).toHaveLength(2));

    act(() => {
      void result.current.confirm('p1');
      void result.current.confirm('p2');
    });

    expect(confirmAssistantProposal).toHaveBeenCalledTimes(1);
    expect(confirmAssistantProposal).toHaveBeenCalledWith('live-1', 'p1', undefined);
    expect(result.current.confirmingId).toBe('p1');

    await act(async () => finish({ ...proposal('p1'), status: 'Accepted' }));
    await waitFor(() => expect(result.current.confirmingId).toBeNull());

    // Once the first one is settled, the next confirmation starts.
    confirmAssistantProposal.mockResolvedValue({
      ...proposal('p2', 'AdvanceTurn'),
      status: 'Accepted',
    });
    await act(async () => result.current.confirm('p2'));
    expect(confirmAssistantProposal).toHaveBeenCalledTimes(2);
  });
});

describe('useSessionAssistant — the plan quota (#5420)', () => {
  it('with the quota over, reads the panel again when the count restarts, and the assistant answers again', async () => {
    const resetsAt = new Date(Date.now() + 100).toISOString();
    getAssistant.mockResolvedValueOnce({
      availability: {
        enabled: false,
        code: 'tier_limit_exceeded',
        quota: { used: 30, max: 30, resetsAt },
      },
      messages: [],
      proposals: [],
    });
    getAssistant.mockResolvedValue({
      availability: { enabled: true, code: null },
      messages: [],
      proposals: [],
    });

    const { result } = renderHook(() => useSessionAssistant('live-1', 'it'), { wrapper });
    await waitFor(() => expect(result.current.availability?.code).toBe('tier_limit_exceeded'));
    expect(result.current.availability?.quota).toEqual({ used: 30, max: 30, resetsAt });

    // Nessuno tocca il pannello: è l'ora detta dall'avviso a rileggerlo.
    await waitFor(() => expect(result.current.availability?.enabled).toBe(true), {
      timeout: 3000,
    });
    expect(getAssistant).toHaveBeenCalledTimes(2);
  });

  it('with the quota over and the restart far away, does not read the panel again before it', async () => {
    getAssistant.mockResolvedValue({
      availability: {
        enabled: false,
        code: 'tier_limit_exceeded',
        quota: { used: 30, max: 30, resetsAt: new Date(Date.now() + 3_600_000).toISOString() },
      },
      messages: [],
      proposals: [],
    });

    const { result } = renderHook(() => useSessionAssistant('live-1', 'it'), { wrapper });
    await waitFor(() => expect(result.current.availability?.code).toBe('tier_limit_exceeded'));
    await new Promise(resolve => setTimeout(resolve, 700));

    expect(getAssistant).toHaveBeenCalledTimes(1);
  });
});

/**
 * #4728, fetta 3c-2: the last score card written can be undone, as the last write of the score sheet. The
 * hook knows which card that is (its own confirmation, not the order of the list: the host can confirm an
 * older card after a newer one), and builds the undo from what the card wrote.
 */
describe('useSessionAssistant — undoing the last card written (#4728)', () => {
  const MARCO = '6a1f6d5e-0f3b-4c1e-9d55-2f1e9b7f1a02';

  function score(id: string, overrides: Partial<AssistantProposalDto> = {}): AssistantProposalDto {
    return {
      id,
      kind: 'Score',
      status: 'Pending',
      messageId: 'm2',
      playerId: MARCO,
      playerName: 'Marco',
      dimension: 'punti',
      round: 2,
      points: 3,
      cellValueBefore: 5,
      cellWasEmpty: false,
      resultingValue: 8,
      summary: id,
      ...overrides,
    };
  }

  const accepted = (p: AssistantProposalDto): AssistantProposalDto => ({
    ...p,
    status: 'Accepted',
  });

  async function mounted(proposals: AssistantProposalDto[], client?: QueryClient) {
    getAssistant.mockResolvedValue({
      availability: { enabled: true, code: null },
      messages: [],
      proposals,
    });
    const queryClient =
      client ?? new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { result } = renderHook(() => useSessionAssistant('live-1', 'it'), {
      wrapper: ({ children }: { children: ReactNode }) => (
        <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
      ),
    });
    await waitFor(() => expect(result.current.proposals).toHaveLength(proposals.length));
    return result;
  }

  it('nothing can be undone before a card is written', async () => {
    const result = await mounted([score('p1', { status: 'Accepted' })]);

    expect(result.current.undoableId).toBeNull();
  });

  it('the card just written can be undone; the next one written takes its place', async () => {
    const result = await mounted([score('p1'), score('p3', { round: 3 })]);

    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    expect(result.current.undoableId).toBe('p1');

    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p3', { round: 3 })));
    await act(async () => result.current.confirm('p3'));
    expect(result.current.undoableId).toBe('p3');
  });

  it('a card written with a correction can be undone too', async () => {
    const result = await mounted([score('p1')]);

    confirmAssistantProposal.mockResolvedValueOnce(
      score('p1', { status: 'Edited', confirmedPoints: 4, resultingValue: 9 })
    );
    await act(async () => result.current.confirm('p1', 4));

    expect(result.current.undoableId).toBe('p1');
  });

  it('passing the turn writes no cell: the last card written stays the one to undo', async () => {
    const result = await mounted([score('p1'), proposal('p2', 'AdvanceTurn')]);

    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    confirmAssistantProposal.mockResolvedValueOnce({
      ...proposal('p2', 'AdvanceTurn'),
      status: 'Accepted',
    });
    await act(async () => result.current.confirm('p2'));

    expect(result.current.undoableId).toBe('p1');
  });

  it('a confirmation refused wrote nothing: the last card written stays the one to undo', async () => {
    const result = await mounted([score('p1'), score('p3', { round: 3 })]);

    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    // The refusal reads the panel again, and the server has p1 written and p3 stale.
    getAssistant.mockResolvedValue({
      availability: { enabled: true, code: null },
      messages: [],
      proposals: [accepted(score('p1')), score('p3', { round: 3, status: 'Stale' })],
    });
    confirmAssistantProposal.mockRejectedValueOnce(
      new ConflictError({ message: 'stale', code: 'proposal_stale' })
    );
    await act(async () => result.current.confirm('p3'));

    expect(result.current.proposals.find(p => p.id === 'p3')?.status).toBe('Stale');
    expect(result.current.undoableId).toBe('p1');
  });

  it('undo puts back the value before: the request carries the value written and the one before', async () => {
    const result = await mounted([score('p1')]);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    undoScore.mockResolvedValueOnce(undefined);

    await act(async () => result.current.undo('p1'));

    expect(undoScore).toHaveBeenCalledWith('live-1', {
      playerId: MARCO,
      round: 2,
      dimension: 'punti',
      writtenValue: 8,
      previousValue: 5,
    });
    expect(result.current.undoOutcome).toEqual({ proposalId: 'p1', kind: 'restored' });
    expect(result.current.undoableId).toBeNull();
  });

  it('undo on a cell that was empty removes the score: there is no value before', async () => {
    const empty = score('p1', { cellValueBefore: 0, cellWasEmpty: true, resultingValue: 3 });
    const result = await mounted([empty]);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(empty));
    await act(async () => result.current.confirm('p1'));
    undoScore.mockResolvedValueOnce(undefined);

    await act(async () => result.current.undo('p1'));

    expect(undoScore).toHaveBeenCalledWith(
      'live-1',
      expect.objectContaining({ writtenValue: 3, previousValue: null })
    );
    expect(result.current.undoOutcome).toEqual({ proposalId: 'p1', kind: 'cleared' });
  });

  it('a cell changed meanwhile is not undone: it says so, and the card no longer offers it', async () => {
    const result = await mounted([score('p1')]);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    undoScore.mockRejectedValueOnce(
      new ConflictError({ message: 'changed', code: 'score_changed' })
    );

    await act(async () => result.current.undo('p1'));

    expect(result.current.undoOutcome).toEqual({ proposalId: 'p1', kind: 'changed' });
    expect(result.current.undoableId).toBeNull();
  });

  it('any other refusal says to try again, and the card still offers it', async () => {
    const result = await mounted([score('p1')]);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    undoScore.mockRejectedValueOnce(new ApiError({ message: 'down', statusCode: 503 }));

    await act(async () => result.current.undo('p1'));

    expect(result.current.undoOutcome).toEqual({ proposalId: 'p1', kind: 'failed' });
    expect(result.current.undoableId).toBe('p1');
  });

  it('a 409 with another code is not «changed meanwhile»: it says to try again', async () => {
    const result = await mounted([score('p1')]);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    undoScore.mockRejectedValueOnce(
      new ConflictError({ message: 'not live', code: 'session_state_invalid' })
    );

    await act(async () => result.current.undo('p1'));

    expect(result.current.undoOutcome).toEqual({ proposalId: 'p1', kind: 'failed' });
  });

  it('a proposal saved before cellWasEmpty existed cannot be undone: «before» is not known', async () => {
    const old = score('p1', { cellWasEmpty: undefined });
    const result = await mounted([old]);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(old));
    await act(async () => result.current.confirm('p1'));

    expect(result.current.undoableId).toBeNull();
    await act(async () => result.current.undo('p1'));
    expect(undoScore).not.toHaveBeenCalled();
  });

  it('a card that is not the last written is not undone', async () => {
    const result = await mounted([score('p1'), score('p3', { round: 3 })]);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p3', { round: 3 })));
    await act(async () => result.current.confirm('p3'));

    await act(async () => result.current.undo('p1'));

    expect(undoScore).not.toHaveBeenCalled();
  });

  it('a card written while the undo is on its way is the last one: it keeps its «Annulla»', async () => {
    const result = await mounted([score('p1'), score('p3', { round: 3 })]);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    let finish!: () => void;
    undoScore.mockReturnValueOnce(new Promise<void>(resolve => (finish = resolve)));

    act(() => void result.current.undo('p1'));
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p3', { round: 3 })));
    await act(async () => result.current.confirm('p3'));
    expect(result.current.undoableId).toBe('p3');

    await act(async () => finish());
    await waitFor(() => expect(result.current.undoOutcome?.kind).toBe('restored'));
    expect(result.current.undoableId).toBe('p3');
  });

  it('two undo taps in the same tick send one undo', async () => {
    const result = await mounted([score('p1')]);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    let finish!: () => void;
    undoScore.mockReturnValueOnce(new Promise<void>(resolve => (finish = resolve)));

    act(() => {
      void result.current.undo('p1');
      void result.current.undo('p1');
    });
    expect(result.current.undoingId).toBe('p1');
    // The mutation calls the client a few microtasks later.
    await waitFor(() => expect(undoScore).toHaveBeenCalledTimes(1));

    await act(async () => finish());
    await waitFor(() => expect(result.current.undoingId).toBeNull());
    expect(undoScore).toHaveBeenCalledTimes(1);
  });

  it('the undo makes the live session read again: the scores on screen are stale', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const invalidate = vi.spyOn(client, 'invalidateQueries');
    const result = await mounted([score('p1')], client);
    confirmAssistantProposal.mockResolvedValueOnce(accepted(score('p1')));
    await act(async () => result.current.confirm('p1'));
    invalidate.mockClear();
    undoScore.mockResolvedValueOnce(undefined);

    await act(async () => result.current.undo('p1'));

    expect(invalidate).toHaveBeenCalledWith(
      expect.objectContaining({ queryKey: liveSessionKeys.detail('live-1') })
    );
  });
});
