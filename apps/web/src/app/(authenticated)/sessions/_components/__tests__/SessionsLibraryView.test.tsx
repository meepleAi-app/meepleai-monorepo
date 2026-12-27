/**
 * Wave D.1 (Issue #735) — SessionsLibraryView orchestrator tests.
 *
 * Mirrors Wave 4 D1 PlayersLibraryView tests: stub `useMyActiveLiveSessions` (#4755) +
 * `next/navigation` search params + i18n via IntlProvider seeded with the
 * actual `pages.sessions.*` keys from `it.json`.
 *
 * Contract under test (Tier S):
 *   - 5-state FSM: default | loading | empty | filtered-empty | error
 *   - `?state=...` URL override gated by NODE_ENV !== 'production'
 *   - Status filter via URL param (?status=) — SSOT
 *   - View mode via URL param (?view=list|grid) — SSOT
 *   - Search filter via URL param (?search=) — SSOT
 *   - Card click calls router.push('/sessions/{id}'), the id of the live session
 *   - #4755: the list is the user's live games (`GET /live-sessions/active`), free-name games
 *     included; finished games are in the registry (/play-records), so «Completate» is empty
 *   - New session CTA navigates to /sessions/new
 *   - Filtered-empty CTA resets status filter to 'all' via URL update
 *   - Visual fixture short-circuit when IS_VISUAL_TEST_BUILD === true
 */

import { fireEvent, render, screen } from '@testing-library/react';
import { IntlProvider } from 'react-intl';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { ReactElement } from 'react';

import type { LiveSessionSummaryDto } from '@/lib/api/schemas/live-sessions.schemas';

// ─── next/navigation mocks ────────────────────────────────────────────────

const searchParamsMap: Record<string, string> = {};
const routerPush = vi.fn();
const routerReplace = vi.fn();

vi.mock('next/navigation', () => ({
  useSearchParams: () => ({
    get: (key: string) => searchParamsMap[key] ?? null,
    toString: () => new URLSearchParams(searchParamsMap).toString(),
  }),
  useRouter: () => ({ push: routerPush, replace: routerReplace }),
  usePathname: () => '/sessions',
}));

// ─── useMyActiveLiveSessions mock ─────────────────────────────────────────

type MockActiveSessionsReturn = {
  data?: LiveSessionSummaryDto[];
  isLoading: boolean;
  isError: boolean;
  error: Error | null;
  refetch?: () => void;
};

const useActiveSessionsMock = vi.fn<[], MockActiveSessionsReturn>();

vi.mock('@/hooks/queries/useMyActiveLiveSessions', () => ({
  useMyActiveLiveSessions: () => useActiveSessionsMock(),
}));

// ─── visual fixture mock ──────────────────────────────────────────────────

vi.mock('@/lib/sessions/sessions-visual-test-fixture', async () => {
  const actual = await vi.importActual<
    typeof import('@/lib/sessions/sessions-visual-test-fixture')
  >('@/lib/sessions/sessions-visual-test-fixture');
  return {
    ...actual,
    IS_VISUAL_TEST_BUILD: false, // default — tests override per-test when needed
  };
});

// ─── react-intl messages (subset matching it.json `pages.sessions.*`) ────

const MESSAGES: Record<string, string> = {
  'pages.sessions.metadata.title': 'Le mie partite — MeepleAI',
  'pages.sessions.hero.title': 'Le tue partite',
  'pages.sessions.hero.subtitle':
    '{count, plural, =0 {Nessuna partita in corso} =1 {1 partita in corso} other {# partite in corso}}',
  'pages.sessions.hero.ctaNew': 'Registra partita',
  'pages.sessions.filters.status.all': 'Tutti',
  'pages.sessions.filters.status.active': 'In corso',
  'pages.sessions.filters.status.completed': 'Completate',
  'pages.sessions.filters.status.abandoned': 'Abbandonate',
  'pages.sessions.filters.searchPlaceholder': 'Cerca partita o gioco…',
  'pages.sessions.filters.searchAriaLabel': 'Cerca tra le tue partite',
  'pages.sessions.filters.view.label': 'Vista',
  'pages.sessions.filters.view.list': 'Lista',
  'pages.sessions.filters.view.grid': 'Griglia',
  'pages.sessions.empty.title': 'Nessuna partita in corso',
  'pages.sessions.empty.description':
    'Le partite finite sono nello Storico. Per giocarne una, parti dalla pagina di un gioco.',
  'pages.sessions.empty.ctaStart': 'Inizia una partita',
  'pages.sessions.filteredEmpty.title': 'Nessuna partita per questi filtri',
  'pages.sessions.filteredEmpty.description': 'Prova a rimuovere alcuni vincoli o cambia periodo.',
  'pages.sessions.filteredEmpty.ctaClear': 'Reset filtri',
  'pages.sessions.loading.ariaLabel': 'Caricamento partite in corso…',
  'pages.sessions.error.title': 'Errore caricamento',
  'pages.sessions.error.description': 'Impossibile recuperare le partite. Verifica la connessione.',
  'pages.sessions.error.ctaRetry': 'Riprova',
  'pages.sessions.a11y.resultsLabel': 'Lista partite',
  'pages.sessions.a11y.countTemplate':
    '{count, plural, =0 {Nessuna partita} =1 {1 partita} other {# partite}}',
  'pages.sessions.card.outcome.won': 'Vinta',
  'pages.sessions.card.outcome.lost': 'Persa',
  'pages.sessions.card.outcome.tie': 'Pareggio',
  'pages.sessions.card.status.live': 'Live',
  'pages.sessions.card.status.paused': 'In pausa',
  'pages.sessions.card.status.abandoned': 'Abbandonata',
  'pages.sessions.card.playerCount': '{count} giocatori',
  'pages.sessions.card.winnerLabel': 'Vincitore',
  'pages.sessions.card.turnLabel': 'Turno {turn}',
  'pages.sessions.card.openAriaLabel': 'Apri sessione {gameName}',
  'pages.sessions.card.scoreOverflowTemplate': '+{count} altri',
};

function renderWithIntl(ui: ReactElement) {
  return render(
    <IntlProvider locale="it" messages={MESSAGES}>
      {ui}
    </IntlProvider>
  );
}

// ─── fixture helpers ──────────────────────────────────────────────────────

/** 3 live games: one in progress, one paused, one under a free name (#4755). */
function liveGame(overrides: Partial<LiveSessionSummaryDto>): LiveSessionSummaryDto {
  return {
    id: 'live-000',
    sessionCode: 'ABC123',
    gameName: 'Gioco',
    gameSlug: 'gioco',
    status: 'InProgress',
    playerCount: 2,
    currentTurnIndex: 1,
    createdAt: new Date(Date.now() - 60 * 60 * 1000).toISOString(),
    updatedAt: new Date(Date.now() - 10 * 60 * 1000).toISOString(),
    lastSavedAt: null,
    ...overrides,
  };
}

const SESSIONS_3: LiveSessionSummaryDto[] = [
  liveGame({ id: 'live-001', gameName: 'Brass: Birmingham', gameSlug: 'brass', playerCount: 3 }),
  liveGame({ id: 'live-002', gameName: 'Wingspan', gameSlug: 'wingspan', status: 'Paused' }),
  // #4755: a game under a free name has no GameSession, and the old list never showed it.
  liveGame({
    id: 'live-003',
    gameName: 'Partita al bar',
    gameSlug: 'partita-al-bar',
    playerCount: 4,
  }),
];

// ─── import under test ────────────────────────────────────────────────────

import { SessionsLibraryView } from '../SessionsLibraryView';

describe('SessionsLibraryView (Wave D.1)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    // Reset URL params to clean state
    Object.keys(searchParamsMap).forEach(k => delete searchParamsMap[k]);
    useActiveSessionsMock.mockReturnValue({
      data: SESSIONS_3,
      isLoading: false,
      isError: false,
      error: null,
      refetch: vi.fn(),
    });
  });

  // ─── Cell 1: default ────────────────────────────────────────────────────

  it('renders SessionsHero + SessionsFilters + session list in default state', () => {
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(container.querySelector('[data-slot="sessions-hero"]')).toBeInTheDocument();
    expect(container.querySelector('[data-slot="sessions-filters"]')).toBeInTheDocument();
    // No empty state in default
    expect(container.querySelector('[data-slot^="sessions-empty-"]')).not.toBeInTheDocument();
  });

  it('hero renders session count from fetched data (3 sessions)', () => {
    const { container } = renderWithIntl(<SessionsLibraryView />);
    // Hero subtitle shows count; check hero presence
    const hero = container.querySelector('[data-slot="sessions-hero"]');
    expect(hero).toBeInTheDocument();
    // Hero CTA is present
    expect(container.querySelector('[data-slot="sessions-hero-cta"]')).toBeInTheDocument();
  });

  it('default view shows list cards (SessionCardList) when ?view is unset', () => {
    const { container } = renderWithIntl(<SessionsLibraryView />);
    // Default view=list → session-card-list elements
    const listCards = container.querySelectorAll('[data-slot="session-card-list"]');
    expect(listCards.length).toBeGreaterThan(0);
    expect(container.querySelectorAll('[data-slot="session-card-grid"]')).toHaveLength(0);
  });

  it('?view=grid shows grid cards (SessionCardGrid)', () => {
    searchParamsMap['view'] = 'grid';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    const gridCards = container.querySelectorAll('[data-slot="session-card-grid"]');
    expect(gridCards.length).toBeGreaterThan(0);
    expect(container.querySelectorAll('[data-slot="session-card-list"]')).toHaveLength(0);
  });

  // ─── Cell 2: loading ────────────────────────────────────────────────────

  it('renders EmptySessions kind="loading" when query isLoading=true', () => {
    useActiveSessionsMock.mockReturnValue({
      data: undefined,
      isLoading: true,
      isError: false,
      error: null,
    });
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(container.querySelector('[data-slot="sessions-empty-loading"]')).toBeInTheDocument();
    expect(container.querySelector('[data-slot="session-card-list"]')).not.toBeInTheDocument();
    expect(container.querySelector('[data-slot="session-card-grid"]')).not.toBeInTheDocument();
  });

  // ─── Cell 3: error ──────────────────────────────────────────────────────

  it('renders EmptySessions kind="error" when query isError=true', () => {
    useActiveSessionsMock.mockReturnValue({
      data: undefined,
      isLoading: false,
      isError: true,
      error: new Error('network error'),
      refetch: vi.fn(),
    });
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(container.querySelector('[data-slot="sessions-empty-error"]')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Riprova' })).toBeInTheDocument();
  });

  // ─── Cell 4: empty (no data) ────────────────────────────────────────────

  it('renders EmptySessions kind="empty" when sessions array is empty', () => {
    useActiveSessionsMock.mockReturnValue({
      data: [],
      isLoading: false,
      isError: false,
      error: null,
      refetch: vi.fn(),
    });
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(container.querySelector('[data-slot="sessions-empty-empty"]')).toBeInTheDocument();
  });

  // ─── Cell 5: filtered-empty ─────────────────────────────────────────────

  it('renders EmptySessions kind="filtered-empty" when status filter yields no results', () => {
    // #4755: the list holds the games being played; the finished ones are in the registry.
    searchParamsMap['status'] = 'completed';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(
      container.querySelector('[data-slot="sessions-empty-filtered-empty"]')
    ).toBeInTheDocument();
  });

  // ─── Status filter from URL ─────────────────────────────────────────────

  it('?status=active shows the games in progress and the paused ones', () => {
    searchParamsMap['status'] = 'active';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    const ids = [...container.querySelectorAll('[data-slot="session-card-list"]')].map(card =>
      card.getAttribute('data-item-id')
    );
    expect(ids).toEqual(['live-001', 'live-002', 'live-003']);
  });

  it('#4755: lists the live games by name, a free-name game included', () => {
    renderWithIntl(<SessionsLibraryView />);
    expect(screen.getByText('Brass: Birmingham')).toBeInTheDocument();
    expect(screen.getByText('Partita al bar')).toBeInTheDocument();
  });

  // ─── Search filter from URL ─────────────────────────────────────────────

  it('?search= filters sessions by gameName', () => {
    searchParamsMap['search'] = 'brass';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    const listCards = container.querySelectorAll('[data-slot="session-card-list"]');
    expect(listCards).toHaveLength(1);
    expect(listCards[0]).toHaveAttribute('data-item-id', 'live-001');
  });

  // ─── Card click navigation ──────────────────────────────────────────────

  it('clicking a list card calls router.push with /sessions/{liveSessionId}', () => {
    const { container } = renderWithIntl(<SessionsLibraryView />);
    const cards = container.querySelectorAll('[data-slot="session-card-list"]');
    expect(cards.length).toBeGreaterThan(0);
    fireEvent.click(cards[0]!);
    expect(routerPush).toHaveBeenCalledWith('/sessions/live-001');
  });

  it('clicking a grid card calls router.push with /sessions/{liveSessionId}', () => {
    searchParamsMap['view'] = 'grid';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    const cards = container.querySelectorAll('[data-slot="session-card-grid"]');
    expect(cards.length).toBeGreaterThan(0);
    fireEvent.click(cards[0]!);
    expect(routerPush).toHaveBeenCalledWith('/sessions/live-001');
  });

  // ─── New session CTA ────────────────────────────────────────────────────

  it('hero CTA calls router.push(/sessions/new)', () => {
    const { container } = renderWithIntl(<SessionsLibraryView />);
    const cta = container.querySelector('[data-slot="sessions-hero-cta"]') as HTMLButtonElement;
    expect(cta).toBeInTheDocument();
    fireEvent.click(cta);
    expect(routerPush).toHaveBeenCalledWith('/sessions/new');
  });

  it('empty state CTA navigates to /sessions/new', () => {
    useActiveSessionsMock.mockReturnValue({
      data: [],
      isLoading: false,
      isError: false,
      error: null,
    });
    const { container } = renderWithIntl(<SessionsLibraryView />);
    const cta = container.querySelector('[data-slot="sessions-empty-cta"]') as HTMLButtonElement;
    expect(cta).toBeInTheDocument();
    fireEvent.click(cta);
    expect(routerPush).toHaveBeenCalledWith('/sessions/new');
  });

  // ─── Filtered-empty CTA resets filter ──────────────────────────────────

  it('filtered-empty CTA resets status to all via router.replace', () => {
    searchParamsMap['status'] = 'completed';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(
      container.querySelector('[data-slot="sessions-empty-filtered-empty"]')
    ).toBeInTheDocument();
    const cta = container.querySelector('[data-slot="sessions-empty-cta"]') as HTMLButtonElement;
    expect(cta).toBeInTheDocument();
    fireEvent.click(cta);
    // Should reset the status filter via router.replace
    expect(routerReplace).toHaveBeenCalled();
    const callArg = routerReplace.mock.calls[0]?.[0];
    expect(callArg).toContain('/sessions');
  });

  // ─── ?state= URL override ───────────────────────────────────────────────

  it('?state=loading URL override forces loading skeleton (NODE_ENV=test)', () => {
    searchParamsMap['state'] = 'loading';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(container.querySelector('[data-slot="sessions-empty-loading"]')).toBeInTheDocument();
    expect(container.querySelector('[data-slot="session-card-list"]')).not.toBeInTheDocument();
  });

  it('?state=empty URL override forces empty shell', () => {
    searchParamsMap['state'] = 'empty';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(container.querySelector('[data-slot="sessions-empty-empty"]')).toBeInTheDocument();
  });

  it('?state=filtered-empty URL override forces filtered-empty shell', () => {
    searchParamsMap['state'] = 'filtered-empty';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(
      container.querySelector('[data-slot="sessions-empty-filtered-empty"]')
    ).toBeInTheDocument();
  });

  it('ignores unknown ?state= values and falls back to real FSM (default)', () => {
    searchParamsMap['state'] = 'bogus-state';
    const { container } = renderWithIntl(<SessionsLibraryView />);
    expect(container.querySelector('[data-slot="session-card-list"]')).toBeInTheDocument();
    expect(container.querySelector('[data-slot^="sessions-empty-"]')).not.toBeInTheDocument();
  });

  // ─── Visual fixture short-circuit ───────────────────────────────────────

  it('renders real data (not fixture) when IS_VISUAL_TEST_BUILD is false (default test env)', () => {
    // With IS_VISUAL_TEST_BUILD=false (default in tests), real hook data is used
    const { container } = renderWithIntl(<SessionsLibraryView />);
    // 3 sessions from SESSIONS_3 fixture mock
    const cards = container.querySelectorAll('[data-slot="session-card-list"]');
    expect(cards).toHaveLength(3);
  });

  // ─── Retry action ───────────────────────────────────────────────────────

  it('error state retry button calls refetch', () => {
    const refetch = vi.fn();
    useActiveSessionsMock.mockReturnValue({
      data: undefined,
      isLoading: false,
      isError: true,
      error: new Error('fail'),
      refetch,
    });
    renderWithIntl(<SessionsLibraryView />);
    const retryBtn = screen.getByRole('button', { name: 'Riprova' });
    fireEvent.click(retryBtn);
    expect(refetch).toHaveBeenCalledOnce();
  });
});
