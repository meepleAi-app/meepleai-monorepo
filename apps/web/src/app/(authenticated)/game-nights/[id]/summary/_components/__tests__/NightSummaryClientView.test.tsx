import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import { NightSummaryClientView } from '../NightSummaryClientView';

import type { GameNightPhotoDto } from '@/lib/api/schemas/game-nights.schemas';

const summaryMock = vi.fn();
const generateMock = vi.fn();
const archiveMock = vi.fn();
const photosMock = vi.fn((): { data: GameNightPhotoDto[] } => ({ data: [] }));
const currentUserMock = vi.fn((): { data: { id: string } | undefined } => ({
  data: { id: 'org-1' },
}));

vi.mock('@/hooks/queries/useGameNights', () => ({
  useGameNightSummary: () => summaryMock(),
  useGenerateGameNightShareToken: () => ({ mutate: generateMock }),
  useSetGameNightArchived: () => ({ mutate: archiveMock }),
  useGameNightPhotos: () => photosMock(),
  useDeleteGameNightPhoto: () => ({ mutate: vi.fn() }),
}));

vi.mock('@/hooks/queries/useCurrentUser', () => ({
  useCurrentUser: () => currentUserMock(),
}));

// Stub the photo subsystem — its own tests cover it; keep this test on summary wiring. The stub
// shows, for each photo, what the page's `canDeletePhoto` answers.
vi.mock('@/components/features/game-nights/photos/GameNightPhotoGallery', () => ({
  GameNightPhotoGallery: (props: {
    photos: GameNightPhotoDto[];
    canDeletePhoto?: (photo: GameNightPhotoDto) => boolean;
  }) => (
    <ul data-testid="photo-gallery">
      {props.photos.map(p => (
        <li
          key={p.id}
          data-testid={`photo-${p.id}`}
          data-deletable={String(props.canDeletePhoto?.(p))}
        />
      ))}
    </ul>
  ),
}));
vi.mock('@/components/features/game-nights/photos/GameNightPhotoUploadDialog', () => ({
  GameNightPhotoUploadDialog: () => null,
}));

vi.mock('@/hooks/useTranslation', () => ({
  useTranslation: () => ({ t: (key: string) => key, locale: 'it-IT' }),
}));

vi.mock('next/navigation', () => ({ useRouter: () => ({ push: vi.fn() }) }));

// Stub the heavy presentational view; capture the adapted props.
vi.mock('@/components/features/game-nights/summary', () => ({
  NightSummaryView: (props: {
    night: { title: string };
    mvp?: { name: string } | null;
    games: unknown[];
    archived?: boolean;
    onShare?: () => void;
    onArchive?: () => void;
    onJumpToSession?: (sessionId: string) => void;
  }) => (
    <div
      data-testid="night-summary-view"
      data-title={props.night.title}
      data-mvp={props.mvp?.name ?? ''}
      data-games={props.games.length}
      data-archived={String(props.archived)}
      data-jump-to-session={String(props.onJumpToSession !== undefined)}
    >
      <button type="button" data-testid="share-btn" onClick={props.onShare}>
        share
      </button>
      <button type="button" data-testid="archive-btn" onClick={props.onArchive}>
        archive
      </button>
    </div>
  ),
}));

const dto = {
  id: '11111111-1111-1111-1111-111111111111',
  title: 'Serata Test',
  status: 'Completed',
  scheduledAt: '2026-08-01T20:00:00.000Z',
  location: 'Casa',
  isViewerOrganizer: true,
  isArchived: false,
  isShared: false,
  shareToken: null as string | null,
  mvp: { playerName: 'Davide', wins: 2 },
  kpis: { totalGames: 2, completedGames: 2, totalDurationMinutes: 150, winnersCount: 2 },
  games: [
    {
      sessionId: 's1',
      gameId: 'g1',
      gameTitle: 'Brass',
      playOrder: 1,
      status: 'Completed',
      winnerId: null,
      winnerName: 'Davide',
      durationMinutes: 90,
      eventsCount: 8,
      topPlayers: [
        { playerName: 'Davide', rank: 1 },
        { playerName: 'Marco', rank: 2 },
      ],
    },
  ],
};

beforeEach(() => {
  vi.clearAllMocks();
  summaryMock.mockReturnValue({ data: dto, isLoading: false, isError: false });
  photosMock.mockReturnValue({ data: [] });
  currentUserMock.mockReturnValue({ data: { id: 'org-1' } });
});

const photo = (id: string, uploadedByUserId: string | null): GameNightPhotoDto => ({
  id,
  photoUrl: `https://storage.test/${id}.jpg`,
  thumbnailUrl: null,
  caption: null,
  uploadedByUserId,
  uploadedAt: '2026-08-01T22:00:00.000Z',
});

describe('NightSummaryClientView — who can delete a photo (#5515)', () => {
  const VIEWER = '2b6f8c1d-3e4a-4b5c-8d9e-0f1a2b3c4d5e';
  const OTHER = '3c7a9d2e-4f5b-4c6d-9e0f-1a2b3c4d5e6f';

  beforeEach(() => {
    photosMock.mockReturnValue({
      data: [photo('mine', VIEWER), photo('theirs', OTHER), photo('orphan', null)],
    });
    currentUserMock.mockReturnValue({ data: { id: VIEWER } });
  });

  it('a participant deletes only their own photo, not one whose uploader deleted the account', () => {
    summaryMock.mockReturnValue({
      data: { ...dto, isViewerOrganizer: false },
      isLoading: false,
      isError: false,
    });
    render(<NightSummaryClientView nightId="gn-1" />);

    expect(screen.getByTestId('photo-mine')).toHaveAttribute('data-deletable', 'true');
    expect(screen.getByTestId('photo-theirs')).toHaveAttribute('data-deletable', 'false');
    expect(screen.getByTestId('photo-orphan')).toHaveAttribute('data-deletable', 'false');
  });

  it('a viewer not yet known matches no photo, not even one without an uploader', () => {
    summaryMock.mockReturnValue({
      data: { ...dto, isViewerOrganizer: false },
      isLoading: false,
      isError: false,
    });
    currentUserMock.mockReturnValue({ data: undefined });
    render(<NightSummaryClientView nightId="gn-1" />);

    expect(screen.getByTestId('photo-orphan')).toHaveAttribute('data-deletable', 'false');
    expect(screen.getByTestId('photo-mine')).toHaveAttribute('data-deletable', 'false');
  });

  it('the organizer can still remove a photo whose uploader deleted the account', () => {
    render(<NightSummaryClientView nightId="gn-1" />);

    expect(screen.getByTestId('photo-orphan')).toHaveAttribute('data-deletable', 'true');
    expect(screen.getByTestId('photo-theirs')).toHaveAttribute('data-deletable', 'true');
  });
});

describe('NightSummaryClientView', () => {
  it('renders the loading state', () => {
    summaryMock.mockReturnValue({ data: undefined, isLoading: true, isError: false });
    render(<NightSummaryClientView nightId="gn-1" />);
    expect(screen.getByTestId('summary-loading')).toBeInTheDocument();
  });

  it('renders the error state', () => {
    summaryMock.mockReturnValue({ data: undefined, isLoading: false, isError: true });
    render(<NightSummaryClientView nightId="gn-1" />);
    expect(screen.getByTestId('summary-error')).toBeInTheDocument();
  });

  it('adapts the summary DTO into the view props', () => {
    render(<NightSummaryClientView nightId="gn-1" />);
    const view = screen.getByTestId('night-summary-view');
    expect(view).toHaveAttribute('data-title', 'Serata Test');
    expect(view).toHaveAttribute('data-mvp', 'Davide');
    expect(view).toHaveAttribute('data-games', '1');
    expect(view).toHaveAttribute('data-archived', 'false');
  });

  it('#4156 (D7): offers no jump to a session page — the summary is the game recap', () => {
    // The games of a night are SessionTracking sessions: under /sessions/{id} they open a 404.
    render(<NightSummaryClientView nightId="gn-1" />);
    expect(screen.getByTestId('night-summary-view')).toHaveAttribute(
      'data-jump-to-session',
      'false'
    );
  });

  it('generates a share token when sharing', async () => {
    const user = userEvent.setup();
    render(<NightSummaryClientView nightId="gn-1" />);
    await user.click(screen.getByTestId('share-btn'));
    expect(generateMock).toHaveBeenCalledWith('gn-1', expect.any(Object));
  });

  it('archives the night when archiving', async () => {
    const user = userEvent.setup();
    render(<NightSummaryClientView nightId="gn-1" />);
    await user.click(screen.getByTestId('archive-btn'));
    expect(archiveMock).toHaveBeenCalledWith({ id: 'gn-1', archived: true });
  });
});
