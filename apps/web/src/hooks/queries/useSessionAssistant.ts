/**
 * useSessionAssistant — the state of the in-game assistant panel (#4238 A4, spec 2026-10-11 §5–§6).
 *
 * The truth is the panel read (`GET /live-sessions/{id}/assistant`, #4372): availability,
 * conversation and proposals. A turn streams on top of it, and when it ends the read is fetched
 * again, so what stays on screen is always what the server saved.
 *
 * Two rules come from the reviews of A3 (#4297, #4301):
 *   - the first `status` event of a turn expires the proposals still `Pending` from earlier turns,
 *     however the turn ends: from there they are shown as expired;
 *   - proposals are confirmed one at a time. A score card and a turn card confirmed in the same
 *     instant collide on the concurrency of the session and one becomes `Failed`, so while a
 *     confirmation is in flight no other one starts.
 *
 * #4728: the last score card this host wrote can be undone, as the last write of the score sheet (decision of
 * 2026-12-24: only the last one). The hook remembers it from its own confirmations, not from the order of the
 * list, because the host can confirm an older card after a newer one. The undo is built from what the card
 * wrote: the value written, and the value before, or none if the cell was empty (#5605).
 */

import { useCallback, useEffect, useRef, useState } from 'react';

import { useQuery, useQueryClient } from '@tanstack/react-query';

import { api } from '@/lib/api';
import { ApiError, ConflictError } from '@/lib/api/core/errors';
import {
  ASSISTANT_PROPOSAL_KIND,
  ASSISTANT_PROPOSAL_STATUS,
  type AssistantProposalDto,
  type AssistantTurnEvent,
  type SessionAssistantPanelDto,
  type UndoScoreRequest,
} from '@/lib/api/schemas/live-sessions.schemas';
import type { Citation } from '@/lib/api/schemas/streaming.schemas';
import { askSessionAssistant } from '@/lib/session-live/assistant-stream';

import { liveSessionKeys } from './useLiveSession';
import { useUndoRoundScore } from './useUndoRoundScore';

export const sessionAssistantKeys = {
  panel: (sessionId: string, language: string) =>
    [...liveSessionKeys.all, 'assistant', sessionId, language] as const,
};

export interface AssistantConversationMessage {
  readonly id: string;
  readonly role: string;
  readonly content: string;
  /** #4411: the sources of an answer that read the rulebook, already gated by copyright tier. */
  readonly citations?: readonly Citation[];
}

export interface AssistantTurnState {
  /** A turn is streaming: sending is disabled. */
  readonly running: boolean;
  /** The tool running now, from the last `status` event; null at the start of the turn. */
  readonly tool: string | null;
  /** The code of the last turn that failed: from an `error` event, or the HTTP refusal. */
  readonly errorCode: string | null;
}

export interface AssistantActionError {
  readonly proposalId: string;
  readonly code: string | null;
}

/** #5420: the plan quota that is over, as the panel read says it. */
export interface AssistantQuota {
  readonly used: number;
  readonly max: number;
  /** When the count restarts, ISO 8601 with the zone. */
  readonly resetsAt: string;
}

export interface AssistantAvailability {
  readonly enabled: boolean;
  readonly code: string | null;
  /** Only with code `tier_limit_exceeded`. */
  readonly quota: AssistantQuota | null;
}

export interface UseSessionAssistantResult {
  /** Null until the first read arrives. */
  readonly availability: AssistantAvailability | null;
  /** #4729: `false` = the game has no rulebook ready; `null` = unknown or not applicable. */
  readonly rulesLoaded: boolean | null;
  readonly isLoading: boolean;
  readonly loadError: Error | null;
  readonly messages: readonly AssistantConversationMessage[];
  readonly proposals: readonly AssistantProposalDto[];
  readonly turn: AssistantTurnState;
  /** The proposal being confirmed; while it is set, no other confirmation starts. */
  readonly confirmingId: string | null;
  readonly rejectingId: string | null;
  readonly actionError: AssistantActionError | null;
  /** #4728: the last score card this host wrote, while it can still be undone. */
  readonly undoableId: string | null;
  readonly undoingId: string | null;
  /** #4728: what the last undo answered, for the card it was asked from. */
  readonly undoOutcome: AssistantUndoOutcome | null;
  ask(question: string): Promise<void>;
  confirm(proposalId: string, points?: number): Promise<void>;
  reject(proposalId: string): Promise<void>;
  /** #4728: undoes what the card wrote: the value before comes back, or the cell is removed if it was empty. */
  undo(proposalId: string): Promise<void>;
}

/**
 * #4728: `restored` and `cleared` are undone; `changed` is a 409 `score_changed` (the cell no longer holds what
 * the card wrote, so it cannot be undone any more); `failed` is any other refusal, and the card offers it again.
 */
export interface AssistantUndoOutcome {
  readonly proposalId: string;
  readonly kind: 'restored' | 'cleared' | 'changed' | 'failed';
}

const IDLE_TURN: AssistantTurnState = { running: false, tool: null, errorCode: null };

/** The 409 of an undo whose cell no longer holds the value written (`LiveGameSession.ScoreChangedErrorCode`). */
const SCORE_CHANGED_CODE = 'score_changed';

/** The states in which a card wrote its cell. */
const WRITTEN_STATUSES = new Set<string>([
  ASSISTANT_PROPOSAL_STATUS.accepted,
  ASSISTANT_PROPOSAL_STATUS.edited,
]);

/**
 * #4728: the undo of what a score card wrote, or null when the card does not say enough to build it. A card saved
 * before #5605 has no `cellWasEmpty`: its `cellValueBefore` of 0 may be an empty cell or a 0, and undoing it would
 * guess.
 */
export function undoRequestOf(proposal: AssistantProposalDto): UndoScoreRequest | null {
  if (proposal.kind !== ASSISTANT_PROPOSAL_KIND.score || !WRITTEN_STATUSES.has(proposal.status)) {
    return null;
  }
  const { playerId, round, dimension, resultingValue, cellValueBefore, cellWasEmpty } = proposal;
  if (!playerId || round == null || !dimension || resultingValue == null || cellWasEmpty == null) {
    return null;
  }
  const cell = { playerId, round, dimension, writtenValue: resultingValue };
  if (cellWasEmpty) return { ...cell, previousValue: null };
  if (cellValueBefore == null) return null;
  return { ...cell, previousValue: cellValueBefore };
}

/** The fallback when a turn fails without a code (a network error, a broken stream). */
export const ASSISTANT_UNAVAILABLE_CODE = 'assistant_unavailable';

/**
 * #5420: the turn route refused the question with 429 because another turn of the same host is still
 * open (another tab, or the other panel of the page). The limiter writes no code of its own.
 */
export const ASSISTANT_TURN_IN_PROGRESS_CODE = 'turn_in_progress';

/** #5420: how long after the announced restart the panel is read again, for a clock a little behind. */
const AFTER_QUOTA_RESET_MS = 500;
/** When the announced restart is already past for this clock: read again, but not in a loop. */
const QUOTA_RESET_PAST_RETRY_MS = 60_000;
/** Past this, `setTimeout` fires at once: a restart further away is read again at this distance. */
const MAX_TIMER_MS = 2_147_483_647;

function upsert(
  proposals: readonly AssistantProposalDto[],
  proposal: AssistantProposalDto
): AssistantProposalDto[] {
  const index = proposals.findIndex(p => p.id === proposal.id);
  if (index < 0) return [...proposals, proposal];
  const next = [...proposals];
  next[index] = proposal;
  return next;
}

function messagesOf(panel: SessionAssistantPanelDto): AssistantConversationMessage[] {
  return panel.messages.map(m => ({
    id: m.id,
    role: m.role,
    content: m.content,
    citations: m.citations ?? undefined,
  }));
}

function codeOf(error: unknown): string | null {
  return error instanceof ApiError ? (error.code ?? null) : null;
}

/** The code of a turn refused before it started. */
function turnCodeOf(error: unknown): string | null {
  if (error instanceof ApiError && error.statusCode === 429) return ASSISTANT_TURN_IN_PROGRESS_CODE;
  return codeOf(error);
}

export function useSessionAssistant(
  sessionId: string,
  language: string,
  enabled = true
): UseSessionAssistantResult {
  const queryClient = useQueryClient();
  const panel = useQuery({
    queryKey: sessionAssistantKeys.panel(sessionId, language),
    queryFn: () => api.liveSessions.getAssistant(sessionId, language),
    enabled: enabled && sessionId.length > 0,
    // #4729: the notice of a game without a rulebook leads out of the live page, to the upload of its PDF. Coming back,
    // the panel reads again while that notice is up, and only then: the app does not refetch on mount, and the cached
    // `rulesLoaded: false` would outlive a PDF read in the meantime.
    refetchOnMount: query => (query.state.data?.rulesLoaded === false ? 'always' : false),
  });

  const [messages, setMessages] = useState<readonly AssistantConversationMessage[]>([]);
  const [proposals, setProposals] = useState<readonly AssistantProposalDto[]>([]);
  const [turn, setTurn] = useState<AssistantTurnState>(IDLE_TURN);
  const [confirmingId, setConfirmingId] = useState<string | null>(null);
  const [rejectingId, setRejectingId] = useState<string | null>(null);
  const [actionError, setActionError] = useState<AssistantActionError | null>(null);
  const [lastWrittenId, setLastWrittenId] = useState<string | null>(null);
  const [undoingId, setUndoingId] = useState<string | null>(null);
  const [undoOutcome, setUndoOutcome] = useState<AssistantUndoOutcome | null>(null);
  const { mutateAsync: undoScore } = useUndoRoundScore(sessionId);

  // Refs, not state: a second tap in the same tick must see the first one.
  const turnRunning = useRef(false);
  const confirming = useRef<string | null>(null);
  const undoing = useRef(false);

  // The read is the truth: when it arrives, it replaces what a turn added on top.
  useEffect(() => {
    if (!panel.data || turnRunning.current) return;
    setMessages(messagesOf(panel.data));
    setProposals(panel.data.proposals);
  }, [panel.data]);

  // #5420: with the plan quota over, the input is off and nothing else reads the panel again. The
  // notice says when the count restarts: at that moment the read comes back by itself. Re-armed by
  // every read, so a clock ahead of the server's retries every minute, not in a loop.
  const quotaResetsAt =
    panel.data?.availability.code === 'tier_limit_exceeded'
      ? (panel.data.availability.quota?.resetsAt ?? null)
      : null;
  const { refetch, dataUpdatedAt } = panel;
  useEffect(() => {
    if (quotaResetsAt === null) return;
    const until = Date.parse(quotaResetsAt) - Date.now();
    if (Number.isNaN(until)) return;
    const wait = until > 0 ? until + AFTER_QUOTA_RESET_MS : QUOTA_RESET_PAST_RETRY_MS;
    const timer = setTimeout(() => void refetch(), Math.min(wait, MAX_TIMER_MS));
    return () => clearTimeout(timer);
  }, [quotaResetsAt, dataUpdatedAt, refetch]);

  /**
   * Reads the panel again and shows exactly that. Not an invalidation: when the server did not
   * change (a turn refused before it started), the query would return the same data, the effect
   * above would not run, and an unsaved question would stay on screen.
   */
  const resync = useCallback(async () => {
    try {
      const fresh = await queryClient.fetchQuery({
        queryKey: sessionAssistantKeys.panel(sessionId, language),
        queryFn: () => api.liveSessions.getAssistant(sessionId, language),
        staleTime: 0,
      });
      setMessages(messagesOf(fresh));
      setProposals(fresh.proposals);
    } catch {
      // The panel keeps what it shows; the next read fixes it.
    }
  }, [queryClient, sessionId, language]);

  const apply = useCallback(
    (event: AssistantTurnEvent, turnMessageId: { current: string | null }) => {
      switch (event.type) {
        case 'status':
          setTurn(previous => ({ ...previous, tool: event.tool ?? null }));
          // Spec §5.2: the turn has expired every proposal still Pending from earlier turns.
          setProposals(previous =>
            previous.map(p =>
              p.status === ASSISTANT_PROPOSAL_STATUS.pending &&
              p.messageId !== turnMessageId.current
                ? { ...p, status: ASSISTANT_PROPOSAL_STATUS.expired }
                : p
            )
          );
          break;
        case 'proposal':
          if (event.proposal) {
            const proposal = event.proposal;
            turnMessageId.current = proposal.messageId;
            setProposals(previous => upsert(previous, proposal));
          }
          break;
        case 'answer':
          if (event.text) {
            const text = event.text;
            setMessages(previous => [
              ...previous,
              {
                id: turnMessageId.current ?? `answer-${previous.length}`,
                role: 'assistant',
                content: text,
                citations: event.citations ?? undefined,
              },
            ]);
          }
          break;
        case 'error':
          setTurn(previous => ({
            ...previous,
            errorCode: event.code ?? ASSISTANT_UNAVAILABLE_CODE,
          }));
          break;
        default:
          break;
      }
    },
    []
  );

  const ask = useCallback(
    async (question: string) => {
      const text = question.trim();
      if (!text || turnRunning.current) return;
      turnRunning.current = true;
      setTurn({ running: true, tool: null, errorCode: null });
      setMessages(previous => [
        ...previous,
        { id: `question-${previous.length}`, role: 'user', content: text },
      ]);

      const turnMessageId: { current: string | null } = { current: null };
      try {
        for await (const event of askSessionAssistant(sessionId, text, language)) {
          apply(event, turnMessageId);
        }
      } catch (error) {
        setTurn(previous => ({
          ...previous,
          errorCode: turnCodeOf(error) ?? ASSISTANT_UNAVAILABLE_CODE,
        }));
      } finally {
        turnRunning.current = false;
        setTurn(previous => ({ ...previous, running: false, tool: null }));
        await resync();
      }
    },
    [sessionId, language, apply, resync]
  );

  const confirm = useCallback(
    async (proposalId: string, points?: number) => {
      if (confirming.current !== null) return;
      confirming.current = proposalId;
      setConfirmingId(proposalId);
      setActionError(null);
      try {
        const result = await api.liveSessions.confirmAssistantProposal(
          sessionId,
          proposalId,
          points
        );
        setProposals(previous => upsert(previous, result));
        // #4728: a score card written takes the place of the last one; passing the turn writes no cell.
        if (result.kind === ASSISTANT_PROPOSAL_KIND.score && WRITTEN_STATUSES.has(result.status)) {
          setLastWrittenId(result.id);
        }
        // The confirmation wrote the game: the scores and the turn on screen are stale.
        await queryClient.invalidateQueries({ queryKey: liveSessionKeys.detail(sessionId) });
      } catch (error) {
        setActionError({ proposalId, code: codeOf(error) });
        // A refusal may have closed the proposal (Stale, Failed): the read says how.
        await resync();
      } finally {
        confirming.current = null;
        setConfirmingId(null);
      }
    },
    [sessionId, queryClient, resync]
  );

  const reject = useCallback(
    async (proposalId: string) => {
      if (confirming.current === proposalId) return;
      setRejectingId(proposalId);
      setActionError(null);
      try {
        const result = await api.liveSessions.rejectAssistantProposal(sessionId, proposalId);
        setProposals(previous => upsert(previous, result));
      } catch (error) {
        setActionError({ proposalId, code: codeOf(error) });
        await resync();
      } finally {
        setRejectingId(null);
      }
    },
    [sessionId, resync]
  );

  const undo = useCallback(
    async (proposalId: string) => {
      if (undoing.current || proposalId !== lastWrittenId) return;
      const card = proposals.find(p => p.id === proposalId);
      const request = card ? undoRequestOf(card) : null;
      if (request === null) return;
      undoing.current = true;
      setUndoingId(proposalId);
      setUndoOutcome(null);
      // Another card written meanwhile is the last one now: it keeps its «Annulla».
      const notLastAnyMore = (current: string | null) => (current === proposalId ? null : current);
      try {
        // `useUndoRoundScore` reads the live session again, whatever the answer.
        await undoScore(request);
        setUndoOutcome({
          proposalId,
          kind: request.previousValue === null ? 'cleared' : 'restored',
        });
        setLastWrittenId(notLastAnyMore);
      } catch (error) {
        if (error instanceof ConflictError && error.code === SCORE_CHANGED_CODE) {
          // The cell no longer holds what the card wrote: an undo now would undo someone else's write.
          setUndoOutcome({ proposalId, kind: 'changed' });
          setLastWrittenId(notLastAnyMore);
        } else {
          setUndoOutcome({ proposalId, kind: 'failed' });
        }
      } finally {
        undoing.current = false;
        setUndoingId(null);
      }
    },
    [lastWrittenId, proposals, undoScore]
  );

  const lastWritten =
    lastWrittenId === null ? undefined : proposals.find(p => p.id === lastWrittenId);
  const undoableId = lastWritten && undoRequestOf(lastWritten) ? lastWritten.id : null;

  return {
    availability: panel.data
      ? {
          enabled: panel.data.availability.enabled,
          code: panel.data.availability.code ?? null,
          quota: panel.data.availability.quota ?? null,
        }
      : null,
    rulesLoaded: panel.data?.rulesLoaded ?? null,
    isLoading: panel.isLoading,
    loadError: panel.error,
    messages,
    proposals,
    turn,
    confirmingId,
    rejectingId,
    actionError,
    undoableId,
    undoingId,
    undoOutcome,
    ask,
    confirm,
    reject,
    undo,
  };
}
