import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';

import { GameNightDetailView } from '../GameNightDetailView';

/**
 * #5515 G: a night whose organizer deleted the account arrives with `organizerId` and `organizerName` null. The page
 * says «Account eliminato» where the name goes — in the hero and in the banner of a cancelled night — and passes the
 * missing id on as it is.
 */

const detailMock = vi.fn();

vi.mock('@/hooks/queries/useGameNightDetail', () => ({
  useGameNightDetail: () => detailMock(),
}));
vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => ({ data: { id: 'viewer-1' } }),
}));
vi.mock('@/hooks/queries/useGameNights', () => ({
  usePublishGameNight: () => ({ mutate: vi.fn(), isPending: false }),
  useCancelGameNight: () => ({ mutate: vi.fn(), isPending: false }),
}));
vi.mock('@/hooks/queries/useSharedGames', () => ({
  useSharedGames: () => ({ data: { items: [] } }),
  useSharedGamesByIds: () => ({ gamesById: {}, isLoading: false }),
}));
vi.mock('@/lib/game-nights/hooks/useGameNightSessions', () => ({
  useGameNightSessions: () => ({ data: [] }),
}));
vi.mock('@/stores/game-night', () => ({
  useGameNightStore: () => ({ addPlayer: vi.fn(), addGame: vi.fn(), reset: vi.fn() }),
}));
vi.mock('@/hooks/useToast', () => ({ useToast: () => ({ toast: vi.fn() }) }));
// t shows the key and the values it interpolates, so the name the page passes is observable in the DOM.
vi.mock('@/hooks/useTranslation', () => ({
  useTranslation: () => ({
    t: (key: string, values?: Record<string, unknown>) =>
      values ? `${key} ${Object.values(values).join(' ')}` : key,
    locale: 'it-IT',
  }),
}));
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() }),
  useSearchParams: () => ({ get: () => null }),
}));

vi.mock('@/components/features/game-night-detail', () => ({
  GameNightDetailHero: ({
    organizerId,
    organizerName,
    labels,
  }: {
    organizerId: string | null;
    organizerName: string;
    labels: { organizedByLine: string };
  }) => (
    <div>
      <div data-testid="hero-organizer-id">{organizerId ?? 'none'}</div>
      <div data-testid="hero-organizer-name">{organizerName}</div>
      <div data-testid="hero-organized-by">{labels.organizedByLine}</div>
    </div>
  ),
  GameNightCancelledBanner: ({ labels }: { labels: { meta: string } }) => (
    <div data-testid="cancelled-meta">{labels.meta}</div>
  ),
  GameNightRsvpActionBar: () => null,
  GameNightRsvpRow: () => <div data-testid="rsvp-row" />,
}));
vi.mock('@/components/game-night/GameNightActions', () => ({
  GameNightActions: () => null,
}));
vi.mock('@/components/game-night/GameNightSessionsList', () => ({
  GameNightSessionsList: () => null,
}));
vi.mock('@/components/game-night/GameNightDiaryPanel', () => ({
  GameNightDiaryPanel: () => null,
}));
vi.mock('@/components/game-night/planning/GameNightPlanningLayout', () => ({
  GameNightPlanningLayout: () => null,
}));
vi.mock('../GameNightEditDrawer', () => ({ GameNightEditDrawer: () => null }));
vi.mock('@/components/features/game-night-detail/voting/VotingPanel', () => ({
  VotingPanel: () => null,
}));

const ORGANIZER_ID = '0f9c1b8e-3a52-4d7e-9a61-2c4b5d6e7f80';

function mockNight(status: string, organizer: { id: string | null; name: string | null }) {
  detailMock.mockReturnValue({
    event: {
      id: 'gn-1',
      organizerId: organizer.id,
      organizerName: organizer.name,
      title: 'Serata',
      description: null,
      scheduledAt: '2026-08-01T20:00:00.000Z',
      location: null,
      maxPlayers: null,
      gameIds: [] as string[],
      acceptedCount: 1,
      status,
    },
    rsvps: [{ id: 'r1', userId: 'viewer-1', userName: 'Luca', status: 'Accepted' }],
    actor: {
      actor: 'guest',
      rsvp: { id: 'r1', userId: 'viewer-1', userName: 'Luca', status: 'Accepted' },
    },
    isLoading: false,
    isError: false,
    currentResponse: undefined,
    pendingResponse: null,
    submitRsvp: vi.fn(),
    isSubmitting: false,
  });
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('GameNightDetailView — a night whose organizer deleted the account (#5515)', () => {
  it('says «Account eliminato» where the organizer goes, and passes no id', () => {
    mockNight('Completed', { id: null, name: null });
    render(<GameNightDetailView id="gn-1" />);

    expect(screen.getByTestId('hero-organizer-name')).toHaveTextContent('Account eliminato');
    expect(screen.getByTestId('hero-organized-by')).toHaveTextContent(
      'gameNightDetail.hero.organizedBy Account eliminato'
    );
    expect(screen.getByTestId('hero-organizer-id')).toHaveTextContent('none');
  });

  it('says it in the banner of a cancelled night too', () => {
    mockNight('Cancelled', { id: null, name: null });
    render(<GameNightDetailView id="gn-1" />);

    expect(screen.getByTestId('cancelled-meta')).toHaveTextContent(
      'gameNightDetail.cancelled.meta Account eliminato'
    );
  });

  it('names an organizer who still has an account', () => {
    mockNight('Cancelled', { id: ORGANIZER_ID, name: 'Marco' });
    render(<GameNightDetailView id="gn-1" />);

    expect(screen.getByTestId('hero-organizer-name')).toHaveTextContent('Marco');
    expect(screen.getByTestId('cancelled-meta')).toHaveTextContent(
      'gameNightDetail.cancelled.meta Marco'
    );
    expect(screen.queryByText(/Account eliminato/)).not.toBeInTheDocument();
  });
});
