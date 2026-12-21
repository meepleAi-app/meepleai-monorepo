/**
 * GuestInvitationResend — #4706: the organizer sends a pending invitation by email again.
 *
 * The real mutation hook runs on a fake API, so "in flight" and "refused" are the hook's own states. What matters:
 * the server's once-an-hour refusal (429) is told as such, not as a failure; a 409 says the invitation is no longer
 * pending; anything else is a failure to retry.
 */

import type { ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { ApiError, RateLimitError } from '@/lib/api/core/errors';

import { GuestInvitationResend } from '../GuestInvitationResend';

const resendGuestInvitation = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({
  api: { gameNights: { resendGuestInvitation } },
}));
vi.mock('@/hooks/useTranslation', () => ({
  useTranslation: () => ({
    t: (key: string, params?: { email?: string }) =>
      params?.email ? `${key}|${params.email}` : key,
  }),
}));

const NIGHT_ID = '11111111-1111-4111-8111-111111111111';
const INVITATION_ID = '55555555-5555-4555-8555-555555555555';
const KEY = 'gameNightDetail.participants.resend';

function renderResend() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return render(
    <GuestInvitationResend
      gameNightId={NIGHT_ID}
      invitationId={INVITATION_ID}
      email="carla@example.com"
    />,
    { wrapper }
  );
}

const button = () => screen.getByTestId('guest-invitation-resend');

beforeEach(() => {
  vi.clearAllMocks();
  resendGuestInvitation.mockResolvedValue(undefined);
});

describe('GuestInvitationResend (#4706)', () => {
  it('shows only a button, named after the guest, until it is pressed', () => {
    renderResend();

    expect(button()).toHaveAttribute('aria-label', `${KEY}.triggerAria|carla@example.com`);
    expect(button()).toHaveTextContent(`${KEY}.trigger`);
    expect(screen.queryByTestId('guest-invitation-resend-outcome')).toBeNull();
  });

  it('sends that invitation of that night, and says it went out', async () => {
    renderResend();

    fireEvent.click(button());

    const outcome = await screen.findByRole('status');
    expect(outcome).toHaveTextContent(`${KEY}.sent|carla@example.com`);
    expect(resendGuestInvitation).toHaveBeenCalledTimes(1);
    expect(resendGuestInvitation).toHaveBeenCalledWith(NIGHT_ID, INVITATION_ID);
  });

  it('cannot be pressed twice while the request is in flight', async () => {
    let finish: () => void = () => undefined;
    resendGuestInvitation.mockReturnValue(
      new Promise<void>(resolve => {
        finish = resolve;
      })
    );
    renderResend();

    fireEvent.click(button());

    await vi.waitFor(() => expect(button()).toBeDisabled());
    expect(button()).toHaveTextContent(`${KEY}.sending`);
    fireEvent.click(button());
    expect(resendGuestInvitation).toHaveBeenCalledTimes(1);

    finish();
    await screen.findByRole('status');
    expect(button()).toBeEnabled();
  });

  it('tells a resend refused within the hour as such, not as a failure', async () => {
    resendGuestInvitation.mockRejectedValue(new RateLimitError({ message: 'too many' }));
    renderResend();

    fireEvent.click(button());

    expect(await screen.findByRole('alert')).toHaveTextContent(`${KEY}.tooSoon|carla@example.com`);
  });

  it('says the invitation is no longer pending when the server answers 409', async () => {
    resendGuestInvitation.mockRejectedValue(new ApiError({ message: 'conflict', statusCode: 409 }));
    renderResend();

    fireEvent.click(button());

    expect(await screen.findByRole('alert')).toHaveTextContent(`${KEY}.conflict|carla@example.com`);
  });

  it('says it failed on any other error, and lets it be tried again', async () => {
    resendGuestInvitation.mockRejectedValueOnce(new ApiError({ message: 'boom', statusCode: 500 }));
    renderResend();

    fireEvent.click(button());
    expect(await screen.findByRole('alert')).toHaveTextContent(`${KEY}.error|carla@example.com`);

    fireEvent.click(button());
    expect(await screen.findByRole('status')).toHaveTextContent(`${KEY}.sent|carla@example.com`);
    expect(screen.queryByRole('alert')).toBeNull();
  });
});
