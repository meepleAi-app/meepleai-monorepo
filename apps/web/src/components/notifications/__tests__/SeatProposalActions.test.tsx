/**
 * #5368: a seat proposed at a live game is answered from the notification. «Accetta» links the seat and opens the
 * game; «Rifiuta» leaves it a guest; a proposal that is gone (already answered, seat removed) or a finished game is
 * said, not reported as a failure.
 */

import type { ReactElement, ReactNode } from 'react';

import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import type { NotificationDto } from '@/lib/api';
import { ApiError, ConflictError, NotFoundError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';

import { SeatProposalActions, seatProposalSessionId } from '../SeatProposalActions';

const mockPush = vi.fn();
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: mockPush }),
}));

vi.mock('@/lib/api', () => ({
  api: {
    liveSessions: { acceptSeatProposal: vi.fn(), declineSeatProposal: vi.fn() },
  },
}));

const SESSION_ID = '00000000-0000-4000-8000-000000005368';

function proposal(overrides: Partial<NotificationDto> = {}): NotificationDto {
  return {
    id: '00000000-0000-4000-8000-000000000001',
    userId: '00000000-0000-4000-8000-000000000002',
    type: 'live_session_seat_proposed',
    severity: 'info',
    title: 'Ti hanno proposto un posto',
    message: 'Anna ti ha proposto un posto nella partita «Catan».',
    link: null,
    metadata: JSON.stringify({
      liveSessionId: SESSION_ID,
      playerId: '00000000-0000-4000-8000-000000000003',
    }),
    isRead: false,
    createdAt: new Date().toISOString(),
    readAt: null,
    ...overrides,
  };
}

async function client(): Promise<{ accept: Mock; decline: Mock }> {
  const { api } = await import('@/lib/api');
  return {
    accept: api.liveSessions.acceptSeatProposal as Mock,
    decline: api.liveSessions.declineSeatProposal as Mock,
  };
}

function renderActions(notification: NotificationDto = proposal(), onAnswered = vi.fn()) {
  const queryClient = makeQueryClient();
  const invalidate = vi.spyOn(queryClient, 'invalidateQueries');
  const wrapper = ({ children }: { children: ReactNode }): ReactElement => (
    <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>
  );
  const view = render(<SeatProposalActions notification={notification} onAnswered={onAnswered} />, {
    wrapper,
  });
  return { ...view, invalidate, onAnswered };
}

describe('seatProposalSessionId (#5368)', () => {
  it('reads the game of a seat proposal', () => {
    expect(seatProposalSessionId(proposal())).toBe(SESSION_ID);
  });

  it.each([
    ['another type', { type: 'game_night_invitation' }],
    ['no metadata', { metadata: null }],
    ['metadata that is not JSON', { metadata: '{nope' }],
    ['an id that is not a uuid', { metadata: JSON.stringify({ liveSessionId: 'x' }) }],
  ])('is null for %s', (_name, overrides) => {
    expect(seatProposalSessionId(proposal(overrides as Partial<NotificationDto>))).toBeNull();
  });
});

describe('SeatProposalActions (#5368)', () => {
  beforeEach(async () => {
    vi.clearAllMocks();
    const { accept, decline } = await client();
    accept.mockResolvedValue(undefined);
    decline.mockResolvedValue(undefined);
  });

  it('renders nothing for a notification that is not a seat proposal', () => {
    const { container } = renderActions(proposal({ type: 'document_ready' }));
    expect(container).toBeEmptyDOMElement();
  });

  it('accepting answers the server, reads the games again and opens the game', async () => {
    const { invalidate, onAnswered } = renderActions();

    await userEvent.click(screen.getByRole('button', { name: 'Accetta' }));

    const { accept, decline } = await client();
    await waitFor(() => expect(mockPush).toHaveBeenCalledWith(`/sessions/${SESSION_ID}/live`));
    expect(accept).toHaveBeenCalledExactlyOnceWith(SESSION_ID);
    expect(decline).not.toHaveBeenCalled();
    expect(onAnswered).toHaveBeenCalledOnce();
    expect(invalidate).toHaveBeenCalled();
  });

  it('declining answers the server, says so, and stays where it is', async () => {
    const { onAnswered } = renderActions();

    await userEvent.click(screen.getByRole('button', { name: 'Rifiuta' }));

    const { accept, decline } = await client();
    expect(await screen.findByRole('status')).toHaveTextContent('il posto resta un ospite');
    expect(decline).toHaveBeenCalledExactlyOnceWith(SESSION_ID);
    expect(accept).not.toHaveBeenCalled();
    expect(onAnswered).toHaveBeenCalledOnce();
    expect(mockPush).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: 'Accetta' })).toBeNull();
  });

  it.each([
    ['accept', 'Accetta'],
    ['decline', 'Rifiuta'],
  ] as const)(
    'a proposal that is gone, on %s, is said and not reported as a failure',
    async (kind, label) => {
      const { accept, decline } = await client();
      (kind === 'accept' ? accept : decline).mockRejectedValue(
        new NotFoundError({ message: 'Not found' })
      );
      const { onAnswered } = renderActions();

      await userEvent.click(screen.getByRole('button', { name: label }));

      expect(await screen.findByRole('status')).toHaveTextContent('Questa proposta non c’è più.');
      expect(screen.queryByRole('button', { name: 'Accetta' })).toBeNull();
      expect(onAnswered).not.toHaveBeenCalled();
      expect(mockPush).not.toHaveBeenCalled();
    }
  );

  it('accepting a finished game says the game is over', async () => {
    (await client()).accept.mockRejectedValue(new ConflictError({ message: 'Completed' }));
    renderActions();

    await userEvent.click(screen.getByRole('button', { name: 'Accetta' }));

    expect(await screen.findByRole('status')).toHaveTextContent('La partita è già finita.');
    expect(mockPush).not.toHaveBeenCalled();
  });

  it('any other failure keeps the buttons, so the user can try again', async () => {
    (await client()).accept.mockRejectedValueOnce(
      new ApiError({ message: 'boom', statusCode: 500 })
    );
    renderActions();

    await userEvent.click(screen.getByRole('button', { name: 'Accetta' }));

    expect(await screen.findByRole('status')).toHaveTextContent('Non è andata. Riprova.');
    const again = screen.getByRole('button', { name: 'Accetta' });
    expect(again).toBeEnabled();
    await userEvent.click(again);
    await waitFor(() => expect(mockPush).toHaveBeenCalledWith(`/sessions/${SESSION_ID}/live`));
  });
});
