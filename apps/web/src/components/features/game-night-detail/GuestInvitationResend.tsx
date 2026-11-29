'use client';

/**
 * GuestInvitationResend — the organizer sends a pending invitation by email again (#4706).
 *
 * A small button on the guest's row, next to «Ritira». No confirmation: sending the same invitation again is harmless,
 * and the server is the one that stops it from being sent over and over — at most once an hour per invitation, an
 * answer of 429 that is told here as «went out less than an hour ago», not as an error. A 409 means the guest answered
 * (or the night closed) in the meantime; the hook refreshes the list, which then has no button for that row.
 *
 * The outcome is a line under the button: a polite `status` when it went out, an `alert` when it did not.
 */

import { useState, type JSX } from 'react';

import { Button } from '@/components/ui/primitives/button';
import { useResendGuestInvitation } from '@/hooks/queries/useGameNights';
import { useTranslation } from '@/hooks/useTranslation';
import { ApiError, RateLimitError } from '@/lib/api/core/errors';

type ResendOutcome = 'sent' | 'tooSoon' | 'conflict' | 'error';

export interface GuestInvitationResendProps {
  readonly gameNightId: string;
  readonly invitationId: string;
  readonly email: string;
}

const OUTCOME_KEY: Record<ResendOutcome, string> = {
  sent: 'gameNightDetail.participants.resend.sent',
  tooSoon: 'gameNightDetail.participants.resend.tooSoon',
  conflict: 'gameNightDetail.participants.resend.conflict',
  error: 'gameNightDetail.participants.resend.error',
};

function outcomeOf(error: unknown): ResendOutcome {
  if (error instanceof RateLimitError) return 'tooSoon';
  if (error instanceof ApiError && error.statusCode === 409) return 'conflict';
  return 'error';
}

export function GuestInvitationResend({
  gameNightId,
  invitationId,
  email,
}: GuestInvitationResendProps): JSX.Element {
  const { t } = useTranslation();
  const resend = useResendGuestInvitation(gameNightId);
  const [outcome, setOutcome] = useState<ResendOutcome | null>(null);

  async function send(): Promise<void> {
    setOutcome(null);
    try {
      await resend.mutateAsync(invitationId);
      setOutcome('sent');
    } catch (error) {
      setOutcome(outcomeOf(error));
    }
  }

  return (
    <span className="inline-flex flex-col items-end gap-1">
      <Button
        type="button"
        variant="ghost"
        size="sm"
        data-testid="guest-invitation-resend"
        aria-label={t('gameNightDetail.participants.resend.triggerAria', { email })}
        disabled={resend.isPending}
        onClick={() => void send()}
      >
        {resend.isPending
          ? t('gameNightDetail.participants.resend.sending')
          : t('gameNightDetail.participants.resend.trigger')}
      </Button>

      {outcome ? (
        <span
          role={outcome === 'sent' ? 'status' : 'alert'}
          data-testid="guest-invitation-resend-outcome"
          className={
            outcome === 'sent'
              ? 'max-w-[16rem] text-right text-xs text-muted-foreground'
              : 'max-w-[16rem] text-right text-xs text-destructive-text'
          }
        >
          {t(OUTCOME_KEY[outcome], { email })}
        </span>
      ) : null}
    </span>
  );
}
