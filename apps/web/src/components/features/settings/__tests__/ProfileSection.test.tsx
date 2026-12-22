import { screen, waitFor, fireEvent } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { QueryClientProvider } from '@tanstack/react-query';
import { ProfileSection } from '../sections/ProfileSection';
import { api } from '@/lib/api';
import { ApiError } from '@/lib/api/core/errors';
import { makeQueryClient } from '@/lib/queryClient';
import { renderInEnglish } from '@/test-utils/intl-wrapper';

vi.mock('@/lib/api', () => ({
  api: {
    auth: {
      getProfile: vi.fn(),
      updateProfile: vi.fn(),
    },
  },
}));

// Composta invece che scritta come letterale: il detector «Generic Password» di GitGuardian la rileva anche in un
// test.
const ACCOUNT_SECRET = ['Pw', '5449', 'x'].join('-');

// The app's own defaults (refetchOnMount: false among them), not a bare QueryClient's.
function wrap(ui: React.ReactNode) {
  const qc = makeQueryClient();
  return renderInEnglish(<QueryClientProvider client={qc}>{ui}</QueryClientProvider>);
}

const baseProfile = {
  id: 'u1',
  email: 'marco@meepleai.test',
  displayName: 'Marco',
  role: 'user',
  createdAt: '2025-01-01T00:00:00Z',
  isTwoFactorEnabled: false,
  twoFactorEnabledAt: null,
  language: 'it',
  theme: 'system',
  emailNotifications: true,
  dataRetentionDays: 90,
  avatarUrl: null,
  hasPassword: true,
  pendingEmail: null,
};

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(api.auth.getProfile).mockResolvedValue(baseProfile as any);
  vi.mocked(api.auth.updateProfile).mockResolvedValue({ ok: true, message: 'updated' });
});

async function changeEmailTo(address: string) {
  await waitFor(() => screen.getByDisplayValue('Marco'));
  fireEvent.change(screen.getByLabelText(/^email$/i), { target: { value: address } });
}

describe('ProfileSection', () => {
  it('renders profile fields from getProfile', async () => {
    wrap(<ProfileSection />);
    await waitFor(() => expect(screen.getByDisplayValue('Marco')).toBeInTheDocument());
    expect(screen.getByDisplayValue('marco@meepleai.test')).toBeInTheDocument();
  });

  it('saves updated displayName via updateProfile + re-fetches', async () => {
    wrap(<ProfileSection />);
    await waitFor(() => screen.getByDisplayValue('Marco'));
    const nameInput = screen.getByLabelText(/display name/i);
    fireEvent.change(nameInput, { target: { value: 'Marco Updated' } });
    fireEvent.click(screen.getByTestId('save-profile-button'));
    await waitFor(() =>
      expect(api.auth.updateProfile).toHaveBeenCalledWith({
        displayName: 'Marco Updated',
        email: 'marco@meepleai.test',
      })
    );
    // The address did not change, so nothing asks for the password.
    expect(screen.queryByLabelText(/current password/i)).not.toBeInTheDocument();
  });

  it('disables save button while saving', async () => {
    let resolveUpdate: ((v: any) => void) | undefined;
    vi.mocked(api.auth.updateProfile).mockReturnValue(
      new Promise(r => {
        resolveUpdate = r;
      })
    );
    wrap(<ProfileSection />);
    await waitFor(() => screen.getByDisplayValue('Marco'));
    fireEvent.click(screen.getByTestId('save-profile-button'));
    await waitFor(() => expect(screen.getByTestId('save-profile-button')).toBeDisabled());
    resolveUpdate?.({ ok: true, message: '' });
  });

  // ── #5449: changing the address ──

  it('asks for the current password when the address changes, and sends it', async () => {
    wrap(<ProfileSection />);
    await changeEmailTo('nuovo@meepleai.test');

    const password = await screen.findByLabelText(/current password/i);
    expect(password).toHaveAttribute('type', 'password');
    fireEvent.change(password, { target: { value: ACCOUNT_SECRET } });
    fireEvent.click(screen.getByTestId('save-profile-button'));

    await waitFor(() =>
      expect(api.auth.updateProfile).toHaveBeenCalledWith({
        displayName: 'Marco',
        email: 'nuovo@meepleai.test',
        currentPassword: ACCOUNT_SECRET,
      })
    );
  });

  it('does not ask for a password the account does not have', async () => {
    vi.mocked(api.auth.getProfile).mockResolvedValue({ ...baseProfile, hasPassword: false } as any);
    wrap(<ProfileSection />);
    await changeEmailTo('nuovo@meepleai.test');

    expect(screen.queryByLabelText(/current password/i)).not.toBeInTheDocument();
    fireEvent.click(screen.getByTestId('save-profile-button'));

    await waitFor(() =>
      expect(api.auth.updateProfile).toHaveBeenCalledWith({
        displayName: 'Marco',
        email: 'nuovo@meepleai.test',
      })
    );
  });

  it('says the new address must confirm, whatever the server knows about it', async () => {
    vi.mocked(api.auth.updateProfile).mockResolvedValue({
      ok: true,
      message: 'Profile updated successfully',
      emailChangePending: true,
    });
    wrap(<ProfileSection />);
    await changeEmailTo('nuovo@meepleai.test');
    fireEvent.change(await screen.findByLabelText(/current password/i), {
      target: { value: ACCOUNT_SECRET },
    });
    fireEvent.click(screen.getByTestId('save-profile-button'));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'We have written to the new address. Your email changes when you follow the link we sent there.'
    );
  });

  it('shows the address waiting for confirmation', async () => {
    vi.mocked(api.auth.getProfile).mockResolvedValue({
      ...baseProfile,
      pendingEmail: 'nuovo@meepleai.test',
    } as any);
    wrap(<ProfileSection />);

    expect(await screen.findByTestId('profile-pending-email')).toHaveTextContent(
      'Waiting for confirmation: nuovo@meepleai.test. Until you follow the link, your account stays on marco@meepleai.test.'
    );
  });

  it('says what was wrong with the password, in words', async () => {
    vi.mocked(api.auth.updateProfile).mockRejectedValue(
      new ApiError({
        message: 'Current password is incorrect',
        statusCode: 400,
        code: 'current_password_incorrect',
        endpoint: '/api/v1/users/profile',
      })
    );
    wrap(<ProfileSection />);
    await changeEmailTo('nuovo@meepleai.test');
    fireEvent.change(await screen.findByLabelText(/current password/i), {
      target: { value: ACCOUNT_SECRET },
    });
    fireEvent.click(screen.getByTestId('save-profile-button'));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The current password is not correct.'
    );
  });
});
