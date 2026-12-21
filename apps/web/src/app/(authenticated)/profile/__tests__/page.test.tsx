/**
 * Profile Landing Page Tests (Issue #4893)
 */

import { screen, waitFor, fireEvent } from '@testing-library/react';
import { describe, it, expect, vi, beforeEach } from 'vitest';

import { renderWithQuery } from '@/__tests__/utils/query-test-utils';
import { PROFILE } from '../../../../__tests__/fixtures/test-strings';

import ProfilePage from '../page';

// ─── Mock next/navigation for URL-driven routing (A4) ────────────────────────

const mockReplace = vi.fn();
const mockSearchParams = { current: new URLSearchParams() };
vi.mock('next/navigation', () => ({
  useSearchParams: () => mockSearchParams.current,
  useRouter: () => ({ replace: mockReplace, push: vi.fn(), back: vi.fn() }),
  usePathname: () => '/profile',
}));

// Helper: set the searchParams for a test
function setSearchParams(qs: string): void {
  mockSearchParams.current = new URLSearchParams(qs);
  mockReplace.mockClear();
}

// ─── Hoisted mocks ────────────────────────────────────────────────────────────

const mockGetStats = vi.hoisted(() => vi.fn());
const mockGetProfile = vi.hoisted(() => vi.fn());
const mockUseAuth = vi.hoisted(() => vi.fn());
const mockUseRecentSessions = vi.hoisted(() => vi.fn());
const mockUseDashboardActivityFeed = vi.hoisted(() => vi.fn());
vi.mock('@/components/auth/AuthProvider', () => ({
  useAuth: mockUseAuth,
}));

vi.mock('@/hooks/useRecentSessions', () => ({
  useRecentSessions: mockUseRecentSessions,
}));

vi.mock('@/hooks/useDashboardActivityFeed', () => ({
  useDashboardActivityFeed: mockUseDashboardActivityFeed,
}));

vi.mock('@/lib/api', () => ({
  api: {
    auth: {
      getProfile: mockGetProfile,
      getTwoFactorStatus: vi.fn().mockResolvedValue({ isEnabled: false }),
    },
    library: {
      getStats: mockGetStats,
    },
  },
}));

// AchievementsGrid ha un fetch interno — lo stubbiamo
vi.mock('@/components/profile/AchievementsGrid', () => ({
  AchievementsGrid: () => <div data-testid="achievements-grid">Achievements</div>,
}));

// EditProfileSheet ha un Sheet Radix — lo stubbiamo
vi.mock('@/components/profile/EditProfileSheet', () => ({
  EditProfileSheet: ({ currentDisplayName }: { currentDisplayName: string }) => (
    <button data-testid="edit-profile-sheet">Modifica {currentDisplayName}</button>
  ),
}));

// ActivityFeed usa useDashboardActivityFeed internamente — lo stubbiamo per isolare il test
vi.mock('@/components/profile/ActivityFeed', () => ({
  ActivityFeed: () => <div data-testid="activity-feed">Activity</div>,
}));

// SettingsTab stub to avoid pulling in heavy settings dependencies
vi.mock('@/components/features/settings/SettingsTab', () => ({
  SettingsTab: ({ activeSection }: { activeSection: string }) => (
    <div data-testid="settings-tab">Settings section: {activeSection}</div>
  ),
}));

// ─── Fixtures ─────────────────────────────────────────────────────────────────

const mockUser = {
  id: 'user-1',
  email: 'alice@example.com',
  displayName: 'Alice Smith',
  role: 'User',
};

const mockProfile = {
  id: 'user-1',
  email: 'alice@example.com',
  displayName: 'Alice Smith',
  role: 'User',
  createdAt: '2025-01-01T00:00:00Z',
  isTwoFactorEnabled: false,
  twoFactorEnabledAt: null,
  language: 'it',
  theme: 'light',
  emailNotifications: true,
  dataRetentionDays: 30,
  avatarUrl: null,
};

const mockStats = {
  totalGames: 24,
  favoriteGames: 8,
  ownedCount: 10,
  wishlistCount: 5,
  privatePdfs: 2,
  inPrestitoCount: 1,
  oldestAddedAt: null,
  newestAddedAt: null,
};

// ─── Tests ────────────────────────────────────────────────────────────────────

describe('ProfilePage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    setSearchParams('');
    mockUseAuth.mockReturnValue({ user: mockUser });
    mockGetStats.mockResolvedValue(mockStats);
    mockGetProfile.mockResolvedValue(mockProfile);
    mockUseRecentSessions.mockReturnValue({ sessions: [], isLoading: false, error: null });
    mockUseDashboardActivityFeed.mockReturnValue({ items: [], isLoading: false, error: null });
  });

  it('shows user display name in header', async () => {
    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      expect(screen.getByText('Alice Smith')).toBeInTheDocument();
    });
  });

  it('shows user email in header', async () => {
    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      expect(screen.getByText('alice@example.com')).toBeInTheDocument();
    });
  });

  it('shows a static avatar with the initials, and no upload control (#3954)', async () => {
    const { container } = renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      expect(screen.getByTestId('profile-avatar')).toHaveTextContent('AS');
    });
    // The upload went with its missing backend route; the real one is #5514.
    expect(container.querySelector('input[type="file"]')).toBeNull();
  });

  it('requests the profile image when the profile has an avatarUrl', async () => {
    // Radix AvatarImage preloads with `new Image()` and renders the <img> only on `load`,
    // which jsdom never fires: the request is the `src` assignment, so that is what we watch.
    const srcSetter = vi.spyOn(HTMLImageElement.prototype, 'src', 'set');
    mockGetProfile.mockResolvedValue({
      ...mockProfile,
      avatarUrl: 'https://example.com/avatar.jpg',
    });
    try {
      renderWithQuery(<ProfilePage />);

      await waitFor(() => {
        expect(srcSetter).toHaveBeenCalledWith('https://example.com/avatar.jpg');
      });
    } finally {
      srcSetter.mockRestore();
    }
  });

  it('shows edit profile button in header', async () => {
    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      expect(screen.getByTestId('edit-profile-sheet')).toBeInTheDocument();
    });
  });

  it('renders tab bar with three tabs — Settings moved to /settings (#3938)', async () => {
    setSearchParams('');
    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      // Issue #2201: tab labels translated to IT (Achievement kept as anglicism)
      expect(screen.getByRole('tab', { name: /Panoramica/i })).toBeInTheDocument();
    });

    ['Panoramica', 'Achievement', 'Attività'].forEach(name =>
      expect(screen.getByRole('tab', { name })).toBeInTheDocument()
    );
    // The settings hub now lives at its own route (#3938).
    expect(screen.queryByRole('tab', { name: 'Impostazioni' })).not.toBeInTheDocument();
  });

  it('shows library stats on Overview tab', async () => {
    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      expect(screen.getByText('Giochi')).toBeInTheDocument();
    });

    expect(screen.getByText('24')).toBeInTheDocument();
    expect(screen.getByText('8')).toBeInTheDocument();
  });

  it('shows quick action links on Overview tab', async () => {
    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      expect(screen.getByText('Quick Actions')).toBeInTheDocument();
    });

    expect(screen.getByText('My Library')).toBeInTheDocument();
    expect(screen.getByText(PROFILE.gameHistory)).toBeInTheDocument();
  });

  it('switches to Achievements tab and shows achievements grid', async () => {
    setSearchParams('tab=achievements');
    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      expect(screen.getByRole('tab', { name: /Achievement/i })).toBeInTheDocument();
    });

    expect(screen.getByTestId('achievements-grid')).toBeInTheDocument();
  });

  it('switches to Activity tab and shows activity feed', async () => {
    setSearchParams('tab=activity');
    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      expect(screen.getByRole('tab', { name: /Attività/i })).toBeInTheDocument();
    });

    expect(screen.getByTestId('activity-feed')).toBeInTheDocument();
  });

  it('shows loading skeleton while fetching stats', async () => {
    mockGetStats.mockReturnValue(new Promise(() => {}));

    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      const skeletons = document.querySelectorAll('.animate-pulse');
      expect(skeletons.length).toBeGreaterThan(0);
    });
  });

  it('works without a logged-in user', async () => {
    mockUseAuth.mockReturnValue({ user: null });
    mockGetProfile.mockResolvedValue(null);

    renderWithQuery(<ProfilePage />);

    await waitFor(() => {
      expect(screen.getByText('Player')).toBeInTheDocument();
    });
  });

  describe('ProfilePage — Settings tab (#1608)', () => {
    it('forwards ?tab=settings to /settings, carrying the section (#3938)', async () => {
      setSearchParams('tab=settings&section=security');
      renderWithQuery(<ProfilePage />);

      await waitFor(() => {
        expect(mockReplace).toHaveBeenCalledWith('/settings/security');
      });
    });

    it('forwards a bare ?tab=settings to /settings (#3938)', async () => {
      setSearchParams('tab=settings');
      renderWithQuery(<ProfilePage />);

      await waitFor(() => {
        expect(mockReplace).toHaveBeenCalledWith('/settings');
      });
    });
  });
});
