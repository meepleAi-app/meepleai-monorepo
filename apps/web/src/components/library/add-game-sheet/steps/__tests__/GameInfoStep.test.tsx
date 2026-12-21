/**
 * Tests for GameInfoStep
 * Issue #4821: Step 3 Info & Save
 */

import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { describe, expect, it, vi, beforeEach } from 'vitest';

import { libraryHomeKey } from '@/lib/library/library-home-cache';
import { getQueryClient } from '@/lib/queryClient';
import { useAddGameWizardStore } from '@/lib/stores/add-game-wizard-store';

// Mock the API module
vi.mock('@/lib/api', () => ({
  api: {
    library: {
      addGame: vi.fn(),
      updatePrivateGame: vi.fn(),
    },
    documents: { getDocumentsByGame: vi.fn().mockResolvedValue([]) },
    pdf: { uploadPdf: vi.fn() },
  },
}));

const reportBggAttempt = vi.hoisted(() => vi.fn());
vi.mock('@/lib/images/bgg-attempt-beacon', () => ({ reportBggAttempt }));

import { api } from '@/lib/api';
import { GameInfoStep } from '../GameInfoStep';

const BGG = 'https://cf.geekdo-images.com/abc/pic1.jpg';
const ALLOWED = 'https://covers.meepleai.app/abc/cover.webp';

const mockApi = api as {
  library: {
    addGame: ReturnType<typeof vi.fn>;
    updatePrivateGame: ReturnType<typeof vi.fn>;
  };
};

const mockCatalogGame = {
  gameId: 'game-abc',
  title: 'Catan',
  source: 'catalog' as const,
  minPlayers: 3,
  maxPlayers: 4,
  playingTimeMinutes: 90,
  complexityRating: 2.3,
  yearPublished: 1995,
  description: 'A trading game',
  imageUrl: 'https://example.com/catan.jpg',
  thumbnailUrl: 'https://example.com/catan-thumb.jpg',
  categories: ['Strategy', 'Negotiation'],
  mechanics: ['Trading', 'Dice Rolling'],
};

const mockBggGame = {
  gameId: 'bgg-456',
  title: 'Wingspan',
  source: 'bgg' as const,
  minPlayers: 1,
  maxPlayers: 5,
  playingTimeMinutes: 70,
  complexityRating: 2.4,
  yearPublished: 2019,
};

const mockCustomGame = {
  gameId: 'private-123',
  title: 'My Custom Game',
  source: 'custom' as const,
  minPlayers: 2,
  maxPlayers: 6,
};

const defaultProps = {
  onSuccess: vi.fn(),
  onAddAnother: vi.fn(),
  onClose: vi.fn(),
};

function initializeWithGame(game: typeof mockCatalogGame | typeof mockCustomGame) {
  useAddGameWizardStore
    .getState()
    .initialize({ type: 'fromGameCard', sharedGameId: game.gameId }, game);
}

describe('GameInfoStep', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useAddGameWizardStore.getState().reset();
  });

  // --- Rendering ---

  it('renders step header and form', () => {
    initializeWithGame(mockCatalogGame);
    render(<GameInfoStep {...defaultProps} />);

    expect(screen.getByTestId('game-info-step')).toBeInTheDocument();
    expect(screen.getByText('Rivedi informazioni')).toBeInTheDocument();
  });

  it('pre-fills form from selected catalog game', () => {
    initializeWithGame(mockCatalogGame);
    render(<GameInfoStep {...defaultProps} />);

    expect(screen.getByTestId('info-title')).toHaveValue('Catan');
    expect(screen.getByTestId('info-min-players')).toHaveValue(3);
    expect(screen.getByTestId('info-max-players')).toHaveValue(4);
    expect(screen.getByTestId('info-time')).toHaveValue(90);
    expect(screen.getByTestId('info-complexity')).toHaveValue(2.3);
    expect(screen.getByTestId('info-year')).toHaveValue(1995);
  });

  it('shows categories and mechanics tags', () => {
    initializeWithGame(mockCatalogGame);
    render(<GameInfoStep {...defaultProps} />);

    expect(screen.getByTestId('categories-tags')).toBeInTheDocument();
    expect(screen.getByText('Strategy')).toBeInTheDocument();
    expect(screen.getByText('Negotiation')).toBeInTheDocument();

    expect(screen.getByTestId('mechanics-tags')).toBeInTheDocument();
    expect(screen.getByText('Trading')).toBeInTheDocument();
    expect(screen.getByText('Dice Rolling')).toBeInTheDocument();
  });

  it('disables fields for catalog source (read-only)', () => {
    initializeWithGame(mockCatalogGame);
    render(<GameInfoStep {...defaultProps} />);

    expect(screen.getByTestId('info-title')).toBeDisabled();
    expect(screen.getByTestId('info-min-players')).toBeDisabled();
    expect(screen.getByTestId('info-max-players')).toBeDisabled();
  });

  it('disables fields for BGG source (read-only)', () => {
    initializeWithGame(mockBggGame);
    render(<GameInfoStep {...defaultProps} />);

    expect(screen.getByTestId('info-title')).toBeDisabled();
    expect(screen.getByTestId('info-min-players')).toBeDisabled();
    expect(screen.getByTestId('info-max-players')).toBeDisabled();
  });

  it('saves BGG game directly without updatePrivateGame', async () => {
    initializeWithGame(mockBggGame);
    mockApi.library.addGame.mockResolvedValueOnce({ id: 'entry-bgg' });

    render(<GameInfoStep {...defaultProps} />);
    fireEvent.click(screen.getByTestId('save-button'));

    await waitFor(() => {
      expect(mockApi.library.addGame).toHaveBeenCalledWith('bgg-456');
    });

    // #4286: lo stato di successo arriva dopo la RISPOSTA, non dopo la chiamata: lo si aspetta.
    expect(await screen.findByTestId('success-state')).toBeInTheDocument();
    expect(mockApi.library.updatePrivateGame).not.toHaveBeenCalled();
  });

  it('enables fields for custom source', () => {
    initializeWithGame(mockCustomGame);
    render(<GameInfoStep {...defaultProps} />);

    expect(screen.getByTestId('info-title')).not.toBeDisabled();
    expect(screen.getByTestId('info-min-players')).not.toBeDisabled();
  });

  it('never renders a BGG cover in the preview, and the beacon fires (#5072)', () => {
    initializeWithGame({ ...mockCatalogGame, imageUrl: BGG, thumbnailUrl: BGG });
    const { container, unmount } = render(<GameInfoStep {...defaultProps} />);

    expect(container.querySelector('img[src*="geekdo-images"]')).toBeNull();
    expect(screen.queryByRole('img', { name: 'Catan' })).toBeNull();
    expect(reportBggAttempt).toHaveBeenCalledWith(BGG);
    unmount();

    initializeWithGame({ ...mockCatalogGame, imageUrl: ALLOWED, thumbnailUrl: ALLOWED });
    render(<GameInfoStep {...defaultProps} />);

    expect(screen.getByRole('img', { name: 'Catan' })).toHaveAttribute('src', ALLOWED);
  });

  it('shows save button', () => {
    initializeWithGame(mockCatalogGame);
    render(<GameInfoStep {...defaultProps} />);

    expect(screen.getByTestId('save-button')).toBeInTheDocument();
    expect(screen.getByText('Salva in Collezione')).toBeInTheDocument();
  });

  // --- Validation ---

  it('shows validation error for empty title', async () => {
    initializeWithGame(mockCustomGame);
    render(<GameInfoStep {...defaultProps} />);

    // Clear the title
    fireEvent.change(screen.getByTestId('info-title'), { target: { value: '' } });
    fireEvent.click(screen.getByTestId('save-button'));

    await waitFor(() => {
      expect(screen.getByText('Il nome è obbligatorio')).toBeInTheDocument();
    });

    expect(mockApi.library.addGame).not.toHaveBeenCalled();
  });

  it('shows validation error for invalid player count', async () => {
    initializeWithGame(mockCustomGame);
    render(<GameInfoStep {...defaultProps} />);

    // Set min > max
    fireEvent.change(screen.getByTestId('info-min-players'), { target: { value: '5' } });
    fireEvent.change(screen.getByTestId('info-max-players'), { target: { value: '2' } });
    fireEvent.click(screen.getByTestId('save-button'));

    await waitFor(() => {
      expect(screen.getByText('Deve essere ≥ min giocatori')).toBeInTheDocument();
    });
  });

  it('shows validation error for invalid complexity', async () => {
    initializeWithGame(mockCustomGame);
    render(<GameInfoStep {...defaultProps} />);

    fireEvent.change(screen.getByTestId('info-complexity'), { target: { value: '6' } });
    fireEvent.click(screen.getByTestId('save-button'));

    await waitFor(() => {
      expect(screen.getByText('Da 1.0 a 5.0')).toBeInTheDocument();
    });
  });

  // --- Save: Catalog game ---

  it('saves catalog game to library', async () => {
    initializeWithGame(mockCatalogGame);
    mockApi.library.addGame.mockResolvedValueOnce({ id: 'entry-new' });

    render(<GameInfoStep {...defaultProps} />);
    fireEvent.click(screen.getByTestId('save-button'));

    await waitFor(() => {
      expect(mockApi.library.addGame).toHaveBeenCalledWith('game-abc');
    });

    // Should show success state (#4286: atteso, compare alla risposta e non alla chiamata)
    expect(await screen.findByTestId('success-state')).toBeInTheDocument();
    expect(defaultProps.onSuccess).toHaveBeenCalledWith('entry-new');
  });

  // --- Save: Custom game ---

  it('updates private game then adds to library for custom source', async () => {
    initializeWithGame(mockCustomGame);
    mockApi.library.updatePrivateGame.mockResolvedValueOnce({});
    mockApi.library.addGame.mockResolvedValueOnce({ id: 'entry-custom' });

    render(<GameInfoStep {...defaultProps} />);
    fireEvent.click(screen.getByTestId('save-button'));

    await waitFor(() => {
      expect(mockApi.library.updatePrivateGame).toHaveBeenCalledWith(
        'private-123',
        expect.objectContaining({
          title: 'My Custom Game',
          minPlayers: 2,
          maxPlayers: 6,
        })
      );
      expect(mockApi.library.addGame).toHaveBeenCalledWith('private-123');
    });

    // #4286: atteso, compare alla risposta e non alla chiamata
    expect(await screen.findByTestId('success-state')).toBeInTheDocument();
  });

  // --- Error handling ---

  it('shows error when save fails', async () => {
    initializeWithGame(mockCatalogGame);
    mockApi.library.addGame.mockRejectedValueOnce(new Error('Quota exceeded'));

    render(<GameInfoStep {...defaultProps} />);
    fireEvent.click(screen.getByTestId('save-button'));

    await waitFor(() => {
      expect(screen.getByTestId('save-error')).toBeInTheDocument();
      expect(screen.getByText('Quota exceeded')).toBeInTheDocument();
    });

    // Should NOT show success state
    expect(screen.queryByTestId('success-state')).not.toBeInTheDocument();
  });

  // --- La home «I miei giochi» (#5464) ---
  // `/library` tiene l'elenco in cache e al ritorno sulla pagina lo rilegge solo se è segnato da rileggere
  // (`refetchOnMount: true`): un gioco aggiunto o cambiato qui deve segnarla, una scrittura rifiutata no.

  describe('home della libreria (#5464)', () => {
    const homeIsInvalidated = () =>
      getQueryClient().getQueryState(libraryHomeKey)?.isInvalidated === true;

    beforeEach(() => {
      getQueryClient().setQueryData(libraryHomeKey, { games: [] });
    });

    it('un gioco del catalogo aggiunto la rinnova', async () => {
      initializeWithGame(mockCatalogGame);
      mockApi.library.addGame.mockResolvedValueOnce({ id: 'entry-new' });
      expect(homeIsInvalidated()).toBe(false);

      render(<GameInfoStep {...defaultProps} />);
      fireEvent.click(screen.getByTestId('save-button'));

      expect(await screen.findByTestId('success-state')).toBeInTheDocument();
      expect(homeIsInvalidated()).toBe(true);
    });

    it('un gioco privato modificato e aggiunto la rinnova', async () => {
      initializeWithGame(mockCustomGame);
      mockApi.library.updatePrivateGame.mockResolvedValueOnce({});
      mockApi.library.addGame.mockResolvedValueOnce({ id: 'entry-custom' });

      render(<GameInfoStep {...defaultProps} />);
      fireEvent.click(screen.getByTestId('save-button'));

      expect(await screen.findByTestId('success-state')).toBeInTheDocument();
      expect(homeIsInvalidated()).toBe(true);
    });

    it("un'aggiunta rifiutata non la tocca", async () => {
      initializeWithGame(mockCatalogGame);
      mockApi.library.addGame.mockRejectedValueOnce(new Error('Quota exceeded'));

      render(<GameInfoStep {...defaultProps} />);
      fireEvent.click(screen.getByTestId('save-button'));

      expect(await screen.findByTestId('save-error')).toBeInTheDocument();
      expect(homeIsInvalidated()).toBe(false);
    });
  });

  // --- No game selected ---

  it('renders without crashing when no game selected', () => {
    render(<GameInfoStep {...defaultProps} />);
    expect(screen.getByTestId('game-info-step')).toBeInTheDocument();
  });
});
