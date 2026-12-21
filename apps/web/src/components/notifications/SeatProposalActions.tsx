/**
 * SeatProposalActions (#5368)
 *
 * The answer to a seat proposed at a live game: «Accetta» links the seat to the user's account, under their profile
 * name, and opens the game; «Rifiuta» leaves the seat a guest. Until one of the two, the user has nothing of that game.
 *
 * The notification says nothing on its own about whether it was answered: a second answer, from here or from another
 * device, finds no proposal and gets a 404, which is read as «already answered», not as a failure.
 */

'use client';

import { type JSX, useEffect, useRef, useState } from 'react';

import { useQueryClient } from '@tanstack/react-query';
import { useRouter } from 'next/navigation';
import { z } from 'zod';

import { sessionsKeys } from '@/hooks/queries/useActiveSessions';
import { invalidateLiveSessionDependents } from '@/hooks/queries/useInProgressLiveSession';
import { recentCompanionsKeys } from '@/hooks/queries/useRecentCompanions';
import { api } from '@/lib/api';
import type { NotificationDto } from '@/lib/api';
import { ApiError } from '@/lib/api/core/errors';

const SEAT_PROPOSAL_NOTIFICATION_TYPE = 'live_session_seat_proposed';

/** What the server writes in `metadata` (`LiveSessionSeatProposedNotificationHandler`). */
const SeatProposalMetadataSchema = z.object({ liveSessionId: z.string().uuid() });

/** The game a seat-proposal notification is about, or null for any other notification or one without a usable id. */
export function seatProposalSessionId(notification: NotificationDto): string | null {
  if (notification.type !== SEAT_PROPOSAL_NOTIFICATION_TYPE || !notification.metadata) return null;
  try {
    const parsed = SeatProposalMetadataSchema.safeParse(JSON.parse(notification.metadata));
    return parsed.success ? parsed.data.liveSessionId : null;
  } catch {
    return null;
  }
}

type Answer = 'accept' | 'decline';
type Outcome = 'declined' | 'gone' | 'over' | 'failed';

const OUTCOME_TEXT: Record<Outcome, string> = {
  declined: 'Hai rifiutato: il posto resta un ospite.',
  gone: 'Questa proposta non c’è più.',
  over: 'La partita è già finita.',
  failed: 'Non è andata. Riprova.',
};

function outcomeOf(error: unknown): Outcome {
  if (error instanceof ApiError && error.statusCode === 404) return 'gone';
  if (error instanceof ApiError && error.statusCode === 409) return 'over';
  return 'failed';
}

interface SeatProposalActionsProps {
  readonly notification: NotificationDto;
  /** Called once the server took the answer, before anything else happens (e.g. mark the notification read). */
  readonly onAnswered?: () => void;
}

export function SeatProposalActions({
  notification,
  onAnswered,
}: SeatProposalActionsProps): JSX.Element | null {
  const sessionId = seatProposalSessionId(notification);
  const router = useRouter();
  const queryClient = useQueryClient();
  const [pending, setPending] = useState<Answer | null>(null);
  const [outcome, setOutcome] = useState<Outcome | null>(null);
  // The answer comes back after an await: the panel may be closed by then, and nothing is set on a gone component.
  const mounted = useRef(false);
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  if (sessionId == null) return null;

  const answer = async (kind: Answer): Promise<void> => {
    if (pending != null) return;
    setPending(kind);
    setOutcome(null);
    try {
      if (kind === 'accept') await api.liveSessions.acceptSeatProposal(sessionId);
      else await api.liveSessions.declineSeatProposal(sessionId);
    } catch (error) {
      if (!mounted.current) return;
      setPending(null);
      setOutcome(outcomeOf(error));
      return;
    }
    onAnswered?.();
    if (kind === 'accept') {
      // The game is now the user's: the lists that show their games, and the companions, are read again.
      void queryClient.invalidateQueries({ queryKey: sessionsKeys.active() });
      invalidateLiveSessionDependents(queryClient);
      void queryClient.invalidateQueries({ queryKey: recentCompanionsKeys.all });
      router.push(`/sessions/${sessionId}/live`);
      return;
    }
    if (!mounted.current) return;
    setPending(null);
    setOutcome('declined');
  };

  // An answer the server has, or can no longer take, leaves only the sentence; a failure leaves the buttons too.
  const settled = outcome != null && outcome !== 'failed';

  return (
    <div data-slot="seat-proposal-actions" className="flex flex-col gap-1.5">
      {!settled && (
        <div className="flex gap-2">
          <button
            type="button"
            onClick={() => void answer('accept')}
            disabled={pending != null}
            className="rounded-md bg-primary px-3 py-1 text-xs font-medium text-primary-foreground hover:bg-primary/90 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:opacity-50"
          >
            Accetta
          </button>
          <button
            type="button"
            onClick={() => void answer('decline')}
            disabled={pending != null}
            className="rounded-md border border-border px-3 py-1 text-xs font-medium text-foreground hover:bg-muted focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:opacity-50"
          >
            Rifiuta
          </button>
        </div>
      )}
      {outcome != null && (
        <p role="status" className="text-xs text-muted-foreground">
          {OUTCOME_TEXT[outcome]}
        </p>
      )}
    </div>
  );
}
