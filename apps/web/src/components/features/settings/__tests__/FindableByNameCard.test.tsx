/**
 * #5447: «possono trovarmi per nome», off by default.
 *
 * The switch reads the setting from `GET /users/preferences` and writes it alone (`PUT /users/preferences` with only
 * `findableByName`: the PUT is a partial update, #4157). A failed save says so, and the switch goes back to the value the
 * server holds.
 */
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { api } from '@/lib/api';

import { FindableByNameCard } from '../sections/FindableByNameCard';

vi.mock('@/lib/api', () => ({
  api: {
    auth: {
      getPreferences: vi.fn(),
      updatePreferences: vi.fn(),
    },
  },
}));

function preferences(findableByName: boolean) {
  return {
    language: 'it',
    theme: 'system',
    emailNotifications: true,
    dataRetentionDays: 90,
    showProfile: true,
    showActivity: true,
    showLibrary: true,
    findableByName,
  };
}

function wrap(ui: React.ReactNode) {
  const qc = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(<QueryClientProvider client={qc}>{ui}</QueryClientProvider>);
}

beforeEach(() => {
  vi.mocked(api.auth.getPreferences).mockReset();
  vi.mocked(api.auth.updatePreferences).mockReset();
});

describe('FindableByNameCard (#5447)', () => {
  it('shows the saved value: off', async () => {
    vi.mocked(api.auth.getPreferences).mockResolvedValue(preferences(false));
    wrap(<FindableByNameCard />);

    const toggle = await screen.findByRole('switch', { name: 'Possono trovarmi per nome' });
    expect(toggle).toHaveAttribute('aria-checked', 'false');
    expect(toggle).toHaveAccessibleDescription(/solo chi ha già giocato con te/);
  });

  it('shows the saved value: on', async () => {
    vi.mocked(api.auth.getPreferences).mockResolvedValue(preferences(true));
    wrap(<FindableByNameCard />);

    await waitFor(() =>
      expect(screen.getByRole('switch', { name: 'Possono trovarmi per nome' })).toHaveAttribute(
        'aria-checked',
        'true'
      )
    );
  });

  it('turning it on writes only the setting', async () => {
    vi.mocked(api.auth.getPreferences).mockResolvedValue(preferences(false));
    vi.mocked(api.auth.updatePreferences).mockResolvedValue({} as never);
    wrap(<FindableByNameCard />);

    fireEvent.click(await screen.findByRole('switch', { name: 'Possono trovarmi per nome' }));

    await waitFor(() =>
      expect(api.auth.updatePreferences).toHaveBeenCalledWith({ findableByName: true })
    );
  });

  it('a failed save says so and shows the saved value again', async () => {
    vi.mocked(api.auth.getPreferences).mockResolvedValue(preferences(false));
    vi.mocked(api.auth.updatePreferences).mockRejectedValue(new Error('boom'));
    wrap(<FindableByNameCard />);

    const toggle = await screen.findByRole('switch', { name: 'Possono trovarmi per nome' });
    fireEvent.click(toggle);

    expect(await screen.findByRole('alert')).toHaveTextContent('Non è stato possibile salvare');
    await waitFor(() => expect(toggle).toHaveAttribute('aria-checked', 'false'));
    expect(toggle).toBeEnabled();
  });

  it('when the preferences cannot be read, the switch cannot be used', async () => {
    vi.mocked(api.auth.getPreferences).mockRejectedValue(new Error('boom'));
    wrap(<FindableByNameCard />);

    expect(await screen.findByRole('alert')).toHaveTextContent('Errore caricamento preferenze');
    expect(screen.getByRole('switch', { name: 'Possono trovarmi per nome' })).toBeDisabled();
  });
});
