/**
 * EmailChangeLinkContent (#5449): the page behind the two links of an email change.
 */

import { render, screen } from '@testing-library/react';
import { StrictMode } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { ApiError } from '@/lib/api/core/errors';
import { EnglishIntl, ItalianIntl, renderInEnglish } from '@/test-utils/intl-wrapper';

import { EmailChangeLinkContent } from '../EmailChangeLinkContent';

const confirmEmailChange = vi.fn();
const cancelEmailChange = vi.fn();

vi.mock('@/lib/api', () => ({
  api: {
    emailVerification: {
      confirmEmailChange: (token: string) => confirmEmailChange(token),
      cancelEmailChange: (token: string) => cancelEmailChange(token),
    },
  },
}));

function refusal(code: string, statusCode: number): ApiError {
  return new ApiError({
    message: 'refused',
    statusCode,
    code,
    endpoint: '/api/v1/auth/email/change',
  });
}

beforeEach(() => {
  vi.clearAllMocks();
  confirmEmailChange.mockResolvedValue({ ok: true, message: 'Email changed' });
  cancelEmailChange.mockResolvedValue({ ok: true, message: 'Email change cancelled' });
});

describe('EmailChangeLinkContent — confirm', () => {
  it('follows the link once, also under StrictMode, and keeps its answer', async () => {
    render(
      <StrictMode>
        <EmailChangeLinkContent kind="confirm" token="tok-confirm" />
      </StrictMode>,
      { wrapper: EnglishIntl }
    );

    // StrictMode runs the effects twice: the link is still followed once, and its answer still shown.
    expect(await screen.findByText(/Your email has been changed/)).toBeInTheDocument();
    expect(confirmEmailChange).toHaveBeenCalledTimes(1);
    expect(confirmEmailChange).toHaveBeenCalledWith('tok-confirm');
    expect(cancelEmailChange).not.toHaveBeenCalled();
  });

  it('shows the success in words', async () => {
    renderInEnglish(<EmailChangeLinkContent kind="confirm" token="tok-confirm" />);

    expect(
      await screen.findByText(
        'Your email has been changed. From now on, sign in with this address.'
      )
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Continue' })).toHaveAttribute(
      'href',
      '/settings/profile'
    );
  });

  it.each([
    ['email_change_link_invalid', 400, 'This link is not valid or has expired.'],
    ['email_taken', 409, 'This address is already used by another account.'],
    ['something_else', 500, 'Something went wrong. Please try again.'],
  ])('reads the refusal %s by its code', async (code, status, words) => {
    confirmEmailChange.mockRejectedValue(refusal(code, status));
    renderInEnglish(<EmailChangeLinkContent kind="confirm" token="tok-confirm" />);

    expect(await screen.findByRole('alert')).toHaveTextContent(words);
  });

  it('sends nothing without a token', () => {
    renderInEnglish(<EmailChangeLinkContent kind="confirm" token={null} />);

    expect(screen.getByRole('alert')).toHaveTextContent('This link is not valid or has expired.');
    expect(confirmEmailChange).not.toHaveBeenCalled();
  });
});

describe('EmailChangeLinkContent — cancel', () => {
  it('follows the cancel link, not the confirmation', async () => {
    renderInEnglish(<EmailChangeLinkContent kind="cancel" token="tok-cancel" />);

    expect(
      await screen.findByText(
        'The change has been cancelled: your account stays on this address. If you did not ask for it, change your password.'
      )
    ).toBeInTheDocument();
    expect(cancelEmailChange).toHaveBeenCalledWith('tok-cancel');
    expect(confirmEmailChange).not.toHaveBeenCalled();
  });

  it('says the account is back, when the change had already been confirmed', async () => {
    cancelEmailChange.mockResolvedValue({
      ok: true,
      message: 'Email change reverted',
      reverted: true,
    });
    renderInEnglish(<EmailChangeLinkContent kind="cancel" token="tok-cancel" />);

    expect(
      await screen.findByText(
        'Your account is back on this address, with its verification. We signed out every device and voided every password reset link: sign in again and, if your account has a password, change it.'
      )
    ).toBeInTheDocument();
    expect(screen.queryByText(/The change has been cancelled/)).not.toBeInTheDocument();
  });

  it.each([
    [
      'email_change_account_moved',
      'Since this change the account has moved to another address again',
    ],
    ['email_change_revert_expired', 'The change was confirmed more than 7 days ago'],
    ['email_change_old_address_taken', 'This address has meanwhile been taken by another account'],
    ['concurrent_edit', 'The change was being updated by another request at the same moment'],
  ])('says why it cannot bring the account back: %s', async (code, words) => {
    cancelEmailChange.mockRejectedValue(refusal(code, 409));
    renderInEnglish(<EmailChangeLinkContent kind="cancel" token="tok-cancel" />);

    expect(await screen.findByRole('alert')).toHaveTextContent(words);
  });

  it('speaks Italian to an Italian user', async () => {
    render(<EmailChangeLinkContent kind="cancel" token="tok-cancel" />, { wrapper: ItalianIntl });

    expect(await screen.findByText(/Il cambio è annullato/)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Annulla il cambio email' })).toBeInTheDocument();
  });

  it('says in Italian that the account is back', async () => {
    cancelEmailChange.mockResolvedValue({
      ok: true,
      message: 'Email change reverted',
      reverted: true,
    });
    render(<EmailChangeLinkContent kind="cancel" token="tok-cancel" />, { wrapper: ItalianIntl });

    expect(await screen.findByText(/L'account è tornato su questo indirizzo/)).toBeInTheDocument();
  });
});
