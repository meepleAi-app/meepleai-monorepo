/**
 * GameDetailView integration tests — Wave C.1 (Issue #581).
 *
 * Covers all 9 FSM cells from Phase 0.5 contract sez. 3 plus URL override hatch,
 * visual fixture short-circuit, and the CRITICAL assertion:
 *   agents query MUST NEVER receive 'undefined' or '' as gameId.
 *
 * Pattern mirrors Wave B.2 AgentsLibraryView tests:
 *   - vi.mock for hook stubs (not MSW — orchestrator tests stub at hook boundary)
 *   - react-intl IntlProvider with minimal MESSAGES subset
 *   - searchParamsState mutable object for URL override simulation
 *
 * Issue #4138: le celle FSM 6-9 verificavano il lazy-gating della sub-query
 * useGameAgents, uscita con la lista agenti. La tab e' ora 'chat'.
 */

import { render, screen, fireEvent, act, within } from '@testing-library/react';
import { IntlProvider } from 'react-intl';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';
import type { ReactElement } from 'react';
import { toast } from '@/components/layout/Toast';
import { ApiError } from '@/lib/api/core/errors';
import type { RuleSpec } from '@/lib/api/schemas';

vi.mock('@/components/layout/Toast', () => ({
  toast: { success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn(), loading: vi.fn() },
}));

// ─── next/navigation mocks ────────────────────────────────────────────────

const searchParamsState = { value: '', vista: '' };
const routerPush = vi.fn();
const routerReplace = vi.fn();

vi.mock('next/navigation', () => ({
  useSearchParams: () => ({
    get: (key: string) => {
      if (key === 'state') return searchParamsState.value || null;
      if (key === 'vista') return searchParamsState.vista || null;
      return null;
    },
  }),
  useRouter: () => ({ push: routerPush, replace: routerReplace }),
  usePathname: () => '/games/test-game-id',
}));

// ─── useLibraryGameDetail mock ────────────────────────────────────────────

type MockDetailReturn = {
  data?: import('@/hooks/queries/useLibrary').LibraryGameDetail | null;
  isLoading: boolean;
  isError: boolean;
  isSuccess: boolean;
  isFetchedAfterMount?: boolean;
  refetch: Mock;
};

const detailMockState: MockDetailReturn = {
  data: undefined,
  isLoading: false,
  isError: false,
  isSuccess: false,
  refetch: vi.fn(),
};

const useLibraryGameDetailSpy = vi.fn<[string], MockDetailReturn>();
const addToLibraryMutate = vi.fn();

vi.mock('@/hooks/queries/useLibrary', () => ({
  useLibraryGameDetail: (gameId: string) => {
    // CRITICAL ASSERTION: if called at all, gameId must not be 'undefined' or ''
    // (the '' case is intentional — hook gates internally via enabled && !!gameId)
    return useLibraryGameDetailSpy(gameId);
  },
  useAddGameToLibrary: () => ({
    mutate: addToLibraryMutate,
    mutateAsync: vi.fn(),
    isPending: false,
    isError: false,
    isSuccess: false,
    error: null,
    data: undefined,
    reset: vi.fn(),
  }),
}));

// #2309 — Documents tab uses lazy useSharedGameDetail. Default: empty kbs list,
// not loading. Tests focused on Documents-tab behaviour can override per-test
// via `sharedGameDetailState.kbs = [...]` below.
const sharedGameDetailState: {
  kbs: ReadonlyArray<{
    id: string;
    language: string;
    totalChunks: number;
    indexedAt: string;
  }>;
} = { kbs: [] };

const useSharedGameDetailSpy = vi.fn();
vi.mock('@/hooks/useSharedGameDetail', () => ({
  useSharedGameDetail: (args: { id: string; enabled?: boolean }) => {
    useSharedGameDetailSpy(args);
    if (args.enabled === false) {
      return { data: undefined, isLoading: false, isFetching: false, isError: false };
    }
    return {
      data: { kbs: sharedGameDetailState.kbs },
      isLoading: false,
      isFetching: false,
      isError: false,
    };
  },
}));

// #4084 — Rules tab uses lazy useGameRules. Default: no rule specs (the table is empty
// on real data today — see #4084). Tests focused on Rules-tab behaviour override via
// `gameRulesState.ruleSpecs = [...]` below. `mapRuleSpecsToSections` is re-exported from
// the REAL module (vi.importActual): mocking only the hook, not the pure mapper, keeps
// the mapping logic under its own dedicated unit tests instead of duplicated here.
const gameRulesState: { ruleSpecs: RuleSpec[] } = { ruleSpecs: [] };

const useGameRulesSpy = vi.fn();
vi.mock('@/lib/domain-hooks/useGameRules', async () => {
  const actual = await vi.importActual<typeof import('@/lib/domain-hooks/useGameRules')>(
    '@/lib/domain-hooks/useGameRules'
  );
  return {
    ...actual,
    useGameRules: (gameId: string, opts?: { enabled?: boolean }) => {
      useGameRulesSpy(gameId, opts);
      if (opts?.enabled === false) {
        return { data: undefined, isLoading: false, isFetching: false, isError: false };
      }
      return {
        data: gameRulesState.ruleSpecs,
        isLoading: false,
        isFetching: false,
        isError: false,
      };
    },
  };
});

const trackEventSpy = vi.fn();
vi.mock('@/lib/analytics/track-event', () => ({
  trackEvent: (...args: unknown[]) => trackEventSpy(...args),
}));

// Issue #1466 — Leaderboard hook mock (Stats tab). Default empty/success; tests
// focused on FSM/Phase 0.5 do not care about leaderboard data.
vi.mock('@/lib/domain-hooks/useGameLeaderboard', () => ({
  useGameLeaderboard: () => ({
    data: null,
    isLoading: false,
    isError: false,
    isSuccess: true,
  }),
  GAME_LEADERBOARD_QUERY_KEY: (gameId: string) => ['game-leaderboard', gameId, null, 10] as const,
}));

// Issue #1464 — Game memory hooks (house rules CRUD). Default: no memory, writes that succeed; the FSM/Phase 0.5
// tests don't exercise the house-rules flow, the #5419 ones do.
const houseRulesMock = {
  rules: [] as Array<{ id: string; description: string; addedAt: string; source: string }>,
  addAsync: vi.fn(),
  updateAsync: vi.fn(),
  removeAsync: vi.fn(),
};
vi.mock('@/lib/domain-hooks/useGameMemory', () => ({
  useGameMemory: () => ({
    data: houseRulesMock.rules.length > 0 ? { houseRules: houseRulesMock.rules } : null,
    isLoading: false,
    isError: false,
    isSuccess: true,
  }),
  useAddHouseRule: () => ({ mutate: vi.fn(), mutateAsync: houseRulesMock.addAsync }),
  useUpdateHouseRule: () => ({ mutate: vi.fn(), mutateAsync: houseRulesMock.updateAsync }),
  useRemoveHouseRule: () => ({ mutate: vi.fn(), mutateAsync: houseRulesMock.removeAsync }),
  GAME_MEMORY_QUERY_KEY: (gameId: string) => ['game-memory', gameId] as const,
}));

// ─── Visual fixture mock ──────────────────────────────────────────────────

let mockIsVisualTestBuild = false;
let mockFixtureData: import('@/hooks/queries/useLibrary').LibraryGameDetail | null = null;

vi.mock('@/lib/games/game-detail-visual-test-fixture', () => ({
  get IS_VISUAL_TEST_BUILD() {
    return mockIsVisualTestBuild;
  },
  tryLoadVisualTestFixture: () => mockFixtureData,
}));

// ─── react-intl messages (subset matching pages.gameDetail.* from it.json) ─

// ── i18n messages — use simple static strings to avoid ICU placeholder errors.
// Tests verify component structure/behavior, NOT i18n formatting.
const MESSAGES: Record<string, string> = {
  'pages.gameDetail.tabs.ariaLabel': 'Navigazione schede gioco',
  'pages.gameDetail.tabs.info': 'Info',
  'pages.gameDetail.tabs.rules': 'Regole',
  'pages.gameDetail.tabs.faqs': 'FAQ',
  'pages.gameDetail.tabs.sessions': 'Sessioni',
  'pages.gameDetail.tabs.stats': 'Statistiche',
  'pages.gameDetail.tabs.chat': 'Chat AI',
  'pages.gameDetail.tabs.documents': 'Documenti',
  'pages.gameDetail.states.loading.ariaLabel': 'Caricamento gioco',
  'pages.gameDetail.states.notFound.title': 'Gioco non trovato',
  'pages.gameDetail.states.notFound.subtitle': 'Il gioco non esiste nella libreria.',
  'pages.gameDetail.states.notFound.cta': 'Torna ai giochi',
  'pages.gameDetail.states.error.title': 'Errore di caricamento',
  'pages.gameDetail.states.error.subtitle': 'Si e verificato un errore. Riprova.',
  'pages.gameDetail.states.error.cta': 'Riprova',
  'pages.gameDetail.hero.back': 'Torna ai giochi',
  'pages.gameDetail.hero.backAriaLabel': 'Torna al catalogo dei giochi',
  'pages.gameDetail.hero.ownedBadge': 'In libreria',
  'pages.gameDetail.hero.communityBadge': 'Catalogo',
  // Static strings — no ICU placeholder, orchestrator appends value directly
  'pages.gameDetail.hero.metaPlayers': 'giocatori',
  'pages.gameDetail.hero.metaPlayersSingle': 'giocatore',
  'pages.gameDetail.hero.metaDuration': 'minuti',
  'pages.gameDetail.hero.metaWeight': 'peso',
  'pages.gameDetail.hero.metaRating': 'rating',
  'pages.gameDetail.hero.ctaPlay': 'Gioca',
  'pages.gameDetail.hero.ctaEdit': 'Modifica',
  'pages.gameDetail.hero.ctaShare': 'Condividi',
  'pages.gameDetail.hero.ctaShareAriaLabel': 'Condividi questo gioco',
  'pages.gameDetail.hero.ctaAddToLibrary': 'Aggiungi',
  'pages.gameDetail.hero.ctaSimilar': 'Simili',
  'pages.gameDetail.hero.favoriteAriaLabel': 'Preferito',
  'pages.gameDetail.kpi.rating': 'Rating',
  'pages.gameDetail.kpi.complexity': 'Complessita',
  'pages.gameDetail.kpi.players': 'Giocatori',
  'pages.gameDetail.kpi.playTime': 'Durata',
  'pages.gameDetail.kpi.ratingUnit': '/10',
  'pages.gameDetail.kpi.complexityUnit': '/5',
  'pages.gameDetail.kpi.playTimeUnit': 'min',
  'pages.gameDetail.kpi.notAvailable': 'N/D',
  'pages.gameDetail.kpi.playersRange': 'range',
  'pages.gameDetail.kpi.playersValue': 'valore',
  'pages.gameDetail.faqs.title': 'FAQ',
  'pages.gameDetail.faqs.subtitle': 'Domande frequenti',
  'pages.gameDetail.faqs.viewAll': 'Vedi tutte',
  'pages.gameDetail.faqs.viewAllAriaLabel': 'Vedi tutte le FAQ',
  'pages.gameDetail.faqs.empty': 'Nessuna FAQ disponibile.',
  'pages.gameDetail.faqs.questionAriaLabel': 'Domanda',
  'pages.gameDetail.rules.title': 'Regole',
  'pages.gameDetail.rules.subtitle': 'Sezioni del regolamento',
  'pages.gameDetail.rules.viewAll': 'Regolamento completo',
  'pages.gameDetail.rules.viewAllAriaLabel': 'Vedi il regolamento completo',
  'pages.gameDetail.rules.empty': 'Nessuna regola disponibile.',
  'pages.gameDetail.sessions.title': 'Sessioni',
  'pages.gameDetail.sessions.subtitle': 'Sessioni recenti',
  'pages.gameDetail.sessions.viewAll': 'Vedi tutte',
  'pages.gameDetail.sessions.viewAllAriaLabel': 'Vedi tutte le sessioni',
  'pages.gameDetail.sessions.empty': 'Nessuna sessione registrata.',
  'pages.gameDetail.sessions.emptySubtitle': 'Inizia a registrare le tue partite.',
  'pages.gameDetail.sessions.playersCount': 'giocatori',
  'pages.gameDetail.sessions.winLabel': 'Vinto',
  'pages.gameDetail.sessions.lossLabel': 'Perso',
  'pages.gameDetail.sessions.newSession': 'Nuova sessione',
  'pages.gameDetail.agents.title': 'Agenti AI',
  'pages.gameDetail.agents.subtitle': 'Agenti collegati a questo gioco.',
  'pages.gameDetail.agents.empty': 'Nessun agente disponibile.',
  'pages.gameDetail.agents.emptySubtitle': 'Crea un agente AI per chattare.',
  'pages.gameDetail.agents.createCta': '+ Crea agente',
  'pages.gameDetail.agents.openAriaLabel': 'Apri agente',
  'pages.gameDetail.agents.indexedLabel': 'KB',
  'pages.gameDetail.agents.invocationsLabel': 'invocazioni',
  'pages.gameDetail.documents.title': 'Documenti',
  'pages.gameDetail.documents.subtitle': 'Knowledge Base',
  'pages.gameDetail.documents.empty': 'Nessun documento.',
  'pages.gameDetail.documents.emptySubtitle': 'Carica un PDF per abilitare il RAG.',
  'pages.gameDetail.documents.uploadCta': 'Carica PDF',
  'pages.gameDetail.documents.openCta': 'Apri',
  'pages.gameDetail.documents.openAriaLabel': 'Apri documento',
  'pages.gameDetail.documents.statusIndexed': 'Indicizzato',
  'pages.gameDetail.documents.statusProcessing': 'Elaborazione',
  'pages.gameDetail.documents.statusFailed': 'Errore',
  'pages.gameDetail.documents.statsLine': 'statistiche',
  // Issue #1463 — GameDetailSpecsCard (rendered inline in info tab)
  'pages.gameDetail.info.specsTitle': 'Specifiche',
  'pages.gameDetail.info.specsPlayers': 'Giocatori',
  'pages.gameDetail.info.specsDuration': 'Durata',
  'pages.gameDetail.info.specsAge': 'Eta',
  'pages.gameDetail.info.specsComplexity': 'Complessita',
  'pages.gameDetail.info.specsYear': 'Anno',
  'pages.gameDetail.info.specsDesigner': 'Designer',
  'pages.gameDetail.info.specsPublisher': 'Editore',
  'pages.gameDetail.info.specsRatingBgg': 'Rating BGG',
  'pages.gameDetail.info.specsMinutesUnit': 'min',
  // Issue #1466 — Stats tab (play-KPI + leaderboard + community gate)
  'pages.gameDetail.stats.winRate': 'Win rate',
  'pages.gameDetail.stats.timesPlayed': 'Partite',
  'pages.gameDetail.stats.lastPlayed': 'Ultima',
  'pages.gameDetail.stats.lastPlayedNever': 'Mai',
  'pages.gameDetail.stats.lastPlayedDaysAgoUnit': 'g fa',
  'pages.gameDetail.stats.leaderboardTitle': 'Classifica giocatori',
  'pages.gameDetail.stats.leaderboardPlays': 'partite',
  'pages.gameDetail.stats.leaderboardAvg': 'avg',
  'pages.gameDetail.stats.leaderboardWins': 'vittorie',
  'pages.gameDetail.stats.leaderboardEmpty': 'Nessuna classifica disponibile',
  // Issue #1464 — House rules CRUD (Info tab)
  'pages.gameDetail.houseRules.title': 'House rules',
  'pages.gameDetail.houseRules.addCta': '+ Aggiungi',
  'pages.gameDetail.houseRules.addPlaceholder': 'Scrivi una regola...',
  'pages.gameDetail.houseRules.addSubmit': 'Salva',
  'pages.gameDetail.houseRules.editLabel': 'Modifica',
  'pages.gameDetail.houseRules.editSubmit': 'Aggiorna',
  'pages.gameDetail.houseRules.cancel': 'Annulla',
  'pages.gameDetail.houseRules.deleteLabel': 'Elimina',
  'pages.gameDetail.houseRules.deleteConfirmTitle': 'Elimina house rule?',
  'pages.gameDetail.houseRules.deleteConfirmMessage': 'Questa azione non e reversibile.',
  'pages.gameDetail.houseRules.deleteConfirm': 'Elimina',
  'pages.gameDetail.houseRules.empty': 'Nessuna regola',
  // Issue #1471 — Chat preview (Agents tab)
  'pages.gameDetail.chat.title': 'Chat',
  'pages.gameDetail.chat.empty': 'Nessun messaggio',
  'pages.gameDetail.chat.openCta': 'Apri chat',
  'pages.gameDetail.chat.userPrefix': 'Tu',
  'pages.gameDetail.chat.assistantPrefix': 'Agente',
  'pages.gameDetail.chat.communityGateTitle': 'Chiedi alle regole',
  'pages.gameDetail.chat.communityGateDescription': 'Le domande si fanno dalla pagina del gioco.',
  // #4155 — ownership declaration CTA
  'pages.gameDetail.ownership.message':
    "Per far consultare il manuale di {gameTitle} all'assistente, dichiara di possederne una copia.",
  'pages.gameDetail.ownership.cta': 'Dichiara di possedere {gameTitle}',
};

function renderWithIntl(ui: ReactElement) {
  return render(
    <IntlProvider locale="it" messages={MESSAGES}>
      {ui}
    </IntlProvider>
  );
}

// ─── Fixture helpers ──────────────────────────────────────────────────────

const VALID_GAME_ID = '00000000-0000-4000-8000-000000000001';

function makeDetail(
  overrides: Partial<import('@/hooks/queries/useLibrary').LibraryGameDetail> = {}
): import('@/hooks/queries/useLibrary').LibraryGameDetail {
  return {
    libraryEntryId: '00000000-0000-4000-8000-000000000lib',
    userId: '00000000-0000-4000-8000-000000000usr',
    gameId: VALID_GAME_ID,
    addedAt: '2026-01-01T00:00:00Z',
    notes: null,
    isFavorite: false,
    currentState: 'Owned',
    stateChangedAt: null,
    stateNotes: null,
    isAvailableForPlay: true,
    hasCustomPdf: false,
    hasRagAccess: false,
    gameTitle: 'Wingspan Test',
    gamePublisher: 'Stonemaier',
    gameYearPublished: 2019,
    gameIconUrl: null,
    gameImageUrl: null,
    description: 'A great game.',
    minPlayers: 1,
    maxPlayers: 5,
    playingTimeMinutes: 70,
    complexityRating: 2.4,
    averageRating: 8.1,
    timesPlayed: 5,
    lastPlayed: null,
    winRate: null,
    avgDuration: null,
    ...overrides,
  };
}

function makeAgent(
  overrides: Partial<import('@/lib/api/schemas').AgentDto> = {}
): import('@/lib/api/schemas').AgentDto {
  return {
    id: '00000000-0000-4000-8000-000000000ag1',
    name: 'Wingspan RAG',
    type: 'rag',
    strategyName: 'HybridSearch',
    strategyParameters: {},
    isActive: true,
    createdAt: '2026-01-01T00:00:00Z',
    lastInvokedAt: null,
    invocationCount: 3,
    isRecentlyUsed: false,
    isIdle: false,
    ...overrides,
  };
}

// ─── CRITICAL: assert agents mock never received bad gameId ──────────────

// ─── Setup & teardown ─────────────────────────────────────────────────────

import { GameDetailView } from '../GameDetailView';

function resetAll() {
  searchParamsState.value = '';
  // #5315: a game in the library has its own page, `/library/[gameId]`; it sees this page with `?vista=catalogo`
  // («Vedi nel catalogo ›»). Where the page sends the user is tested in GameDetailView.route.test.tsx.
  searchParamsState.vista = 'catalogo';
  routerPush.mockClear();
  routerReplace.mockClear();
  addToLibraryMutate.mockReset();
  vi.mocked(toast.error).mockClear();

  // Reset detail mock to default (loading=false, no data, no error)
  detailMockState.data = undefined;
  detailMockState.isLoading = false;
  detailMockState.isError = false;
  detailMockState.isSuccess = false;
  detailMockState.refetch = vi.fn();
  useLibraryGameDetailSpy.mockImplementation(() => ({ ...detailMockState }));

  // Reset fixture flags
  mockIsVisualTestBuild = false;
  mockFixtureData = null;

  // #2309 — Reset shared-game-detail mock state + spies
  sharedGameDetailState.kbs = [];
  useSharedGameDetailSpy.mockClear();
  trackEventSpy.mockClear();

  // #4084 — Reset rules mock state + spy
  gameRulesState.ruleSpecs = [];
  useGameRulesSpy.mockClear();

  // #5419 — house rules: none, and writes that succeed
  houseRulesMock.rules = [];
  houseRulesMock.addAsync.mockReset().mockResolvedValue(undefined);
  houseRulesMock.updateAsync.mockReset().mockResolvedValue(undefined);
  houseRulesMock.removeAsync.mockReset().mockResolvedValue(undefined);
}

describe('GameDetailView — FSM integration tests (Phase 0.5 contract)', () => {
  beforeEach(resetAll);

  // ─── Cell 1: gameId=null → not-found shell, NO sub-hook fetch ──────────
  it('Cell 1: gameId=null renders not-found shell, agents query NOT called with enabled', () => {
    renderWithIntl(<GameDetailView gameId={null} />);

    expect(screen.getByTestId !== undefined, 'RTL available').toBe(true);
    expect(screen.getByRole('heading', { name: /gioco non trovato/i })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: /Wingspan/i })).not.toBeInTheDocument();
  });

  // ─── Cell 2: detail loading → loading shell, agents NOT enabled ─────────
  it('Cell 2: detail query loading → loading shell, agents query NOT enabled', () => {
    useLibraryGameDetailSpy.mockImplementation(() => ({
      data: undefined,
      isLoading: true,
      isError: false,
      isSuccess: false,
      refetch: vi.fn(),
    }));

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    // Loading shell has aria-busy, and says what it waits for in a status (#5315: an aria-label on a div without a
    // role is not announced, and ARIA forbids it there).
    const loadingEl = document.querySelector('[data-slot="game-detail-loading"]');
    expect(loadingEl).toBeInTheDocument();
    expect(loadingEl).toHaveAttribute('aria-busy', 'true');
    expect(loadingEl).not.toHaveAttribute('aria-label');
    expect(screen.getByRole('status')).toHaveTextContent('Caricamento gioco');
  });

  // ─── Cell 3: detail error → error shell, retry CTA wired ──────────────
  it('Cell 3: detail query error → error shell with retry CTA', () => {
    const refetch = vi.fn();
    useLibraryGameDetailSpy.mockImplementation(() => ({
      data: undefined,
      isLoading: false,
      isError: true,
      isSuccess: false,
      refetch,
    }));

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    // #5315: the title of the page in this state, in its h1 (the hero's h1 is not there).
    expect(
      screen.getByRole('heading', { level: 1, name: /errore di caricamento/i })
    ).toBeInTheDocument();
    const retryCta = document.querySelector('[data-slot="game-detail-error-retry"]');
    expect(retryCta).toBeInTheDocument();

    // Click retry → refetch called
    fireEvent.click(retryCta!);
    expect(refetch).toHaveBeenCalledTimes(1);
  });

  // ─── Cell 4: detail success(null) → not-found shell ──────────────────
  it('Cell 4: detail success(null) → not-found shell (distinct from Cell 1)', () => {
    useLibraryGameDetailSpy.mockImplementation(() => ({
      data: null,
      isLoading: false,
      isError: false,
      isSuccess: true,
      refetch: vi.fn(),
    }));

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    // Not-found shell: same UI but triggered by success(null), not null gameId
    expect(
      screen.getByRole('heading', { level: 1, name: /gioco non trovato/i })
    ).toBeInTheDocument();
    const notFoundEl = document.querySelector('[data-slot="game-detail-not-found"]');
    expect(notFoundEl).toBeInTheDocument();
  });

  it('Cell 5: detail success + tab=info → default render, chat panel hidden', () => {
    useLibraryGameDetailSpy.mockImplementation(() => ({
      data: makeDetail(),
      isLoading: false,
      isError: false,
      isSuccess: true,
      refetch: vi.fn(),
    }));

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    // Default render: hero present
    const heroEl = document.querySelector('[data-slot="game-detail-hero"]');
    expect(heroEl).toBeInTheDocument();

    // Tab panel for info visible
    const infoPanel = document.querySelector('[data-slot="game-detail-panel-info"]');
    expect(infoPanel).toBeInTheDocument();

    // KPI cards inside info panel
    const kpiCards = document.querySelector('[data-slot="game-detail-kpi-cards"]');
    expect(kpiCards).toBeInTheDocument();

    // Specs card inside info panel (Issue #1463 — regression guard)
    const specsCard = document.querySelector('[data-slot="game-detail-specs-card"]');
    expect(specsCard).toBeInTheDocument();

    // Issue #4138: il pannello della tab e' ora 'chat' e non porta piu` la lista
    // agenti. Resta nascosto con tab=info.
    const chatPanel = document.querySelector('[data-slot="game-detail-panel-chat"]');
    expect(chatPanel).toBeInTheDocument();
    expect(chatPanel).toHaveAttribute('hidden');
  });

  it('?state=loading URL override → loading shell regardless of real query state', () => {
    searchParamsState.value = 'loading';
    useLibraryGameDetailSpy.mockImplementation(() => ({
      data: makeDetail(), // Real data exists but override wins
      isLoading: false,
      isError: false,
      isSuccess: true,
      refetch: vi.fn(),
    }));

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    expect(document.querySelector('[data-slot="game-detail-loading"]')).toBeInTheDocument();
    expect(document.querySelector('[data-slot="game-detail-hero"]')).not.toBeInTheDocument();
  });

  // ─── ?state=error URL override ───────────────────────────────────────────
  it('?state=error URL override → error shell', () => {
    searchParamsState.value = 'error';

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    expect(document.querySelector('[data-slot="game-detail-error"]')).toBeInTheDocument();
    expect(document.querySelector('[data-slot="game-detail-loading"]')).not.toBeInTheDocument();
  });

  // ─── ?state=not-found URL override ──────────────────────────────────────
  it('?state=not-found URL override → not-found shell', () => {
    searchParamsState.value = 'not-found';

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    expect(document.querySelector('[data-slot="game-detail-not-found"]')).toBeInTheDocument();
  });

  // ─── ?state=empty URL override (alias for not-found) ────────────────────
  it('?state=empty URL override → not-found shell (alias)', () => {
    searchParamsState.value = 'empty';

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    expect(document.querySelector('[data-slot="game-detail-not-found"]')).toBeInTheDocument();
  });

  // ─── Invalid ?state=xyz falls through to real state ─────────────────────
  it('invalid ?state=xyz falls through to real FSM state', () => {
    searchParamsState.value = 'xyz';
    useLibraryGameDetailSpy.mockImplementation(() => ({
      data: makeDetail(),
      isLoading: false,
      isError: false,
      isSuccess: true,
      refetch: vi.fn(),
    }));

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    // Invalid override ignored → real state = 'default' → hero renders
    expect(document.querySelector('[data-slot="game-detail-hero"]')).toBeInTheDocument();
    expect(document.querySelector('[data-slot="game-detail-not-found"]')).not.toBeInTheDocument();
  });

  // ─── Visual fixture short-circuit ────────────────────────────────────────
  it('IS_VISUAL_TEST_BUILD=true + fixture → default render bypassing real query', () => {
    mockIsVisualTestBuild = true;
    mockFixtureData = makeDetail({ gameTitle: 'Fixture Wingspan' });

    // Detail query returns nothing (simulating no backend in CI)
    useLibraryGameDetailSpy.mockImplementation(() => ({
      data: undefined,
      isLoading: false,
      isError: false,
      isSuccess: false,
      refetch: vi.fn(),
    }));

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    // Fixture should bypass FSM — hero renders with fixture data
    expect(document.querySelector('[data-slot="game-detail-hero"]')).toBeInTheDocument();
    expect(document.querySelector('[data-slot="game-detail-loading"]')).not.toBeInTheDocument();
  });

  it('Tab state preserved across re-renders (no reset on detail refetch)', () => {
    const detailState = {
      data: makeDetail(),
      isLoading: false,
      isError: false,
      isSuccess: true,
      refetch: vi.fn(),
    };
    useLibraryGameDetailSpy.mockImplementation(() => ({ ...detailState }));

    const { rerender } = renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    // Click the chat tab
    act(() => {
      fireEvent.click(document.querySelector('[data-tab-key="chat"]')!);
    });

    // Verify the chat panel is now visible (not hidden)
    const chatPanel = document.querySelector('[data-slot="game-detail-panel-chat"]');
    expect(chatPanel).not.toHaveAttribute('hidden');

    // Re-render (simulating detail refetch completing)
    rerender(
      <IntlProvider locale="it" messages={MESSAGES}>
        <GameDetailView gameId={VALID_GAME_ID} />
      </IntlProvider>
    );

    // Tab state still on chat (preserved)
    const chatPanelAfterRerender = document.querySelector('[data-slot="game-detail-panel-chat"]');
    expect(chatPanelAfterRerender).not.toHaveAttribute('hidden');

    // Info panel hidden (tab was changed to chat)
    const infoPanelAfterRerender = document.querySelector('[data-slot="game-detail-panel-info"]');
    expect(infoPanelAfterRerender).toHaveAttribute('hidden');
  });

  // ─── Issue #1466 — Stats tab + community gate ────────────────────────────

  // #5315: a locked tab is a disabled button, which the keyboard skips too, so its panel cannot be opened. The
  // «Aggiungi alla libreria» those panels held reached nobody: it is in the hero, and in the chat tab, which opens.
  it('Issue #1466: community variant — Sessions and Stats are locked: they do not open, and their panels hold nothing', () => {
    detailMockState.data = makeDetail({ libraryEntryId: '' });
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    for (const key of ['sessions', 'stats']) {
      const tab = document.querySelector<HTMLElement>(`[data-tab-key="${key}"]`);
      expect(tab, key).toBeDisabled();
      fireEvent.click(tab!);
      const panelEl = document.querySelector(`[data-slot="game-detail-panel-${key}"]`);
      expect(panelEl, key).toHaveAttribute('hidden');
      expect(panelEl, key).toBeEmptyDOMElement();
    }
  });

  // #5315 (C5): la chat è nella pagina del gioco, che si apre a chi ha il gioco nella libreria. A chi non ce l'ha la
  // scheda della chat offre di aggiungerlo, e la scheda resta apribile: una scheda bloccata non si apre.
  it('#5315: community variant — the chat panel offers «Aggiungi alla libreria» instead of the chat preview', () => {
    detailMockState.data = makeDetail({ libraryEntryId: '' });
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    const chatTab = document.querySelector('[data-tab-key="chat"]');
    expect(chatTab).toHaveAttribute('data-locked', 'false');
    const chatPanel = document.querySelector('[data-slot="game-detail-panel-chat"]');
    expect(chatPanel?.querySelector('[data-slot="game-detail-community-gate"]')).not.toBeNull();
    expect(chatPanel?.querySelector('[data-slot="game-detail-chat-tab"]')).toBeNull();
  });

  it('#5315: the gate of the chat panel adds the game to the library', () => {
    detailMockState.data = makeDetail({ libraryEntryId: '' });
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    const chatPanel = document.querySelector('[data-slot="game-detail-panel-chat"]');
    const cta = chatPanel?.querySelector<HTMLElement>(
      '[data-slot="game-detail-community-gate-cta"]'
    );
    expect(cta).not.toBeNull();
    fireEvent.click(cta!);
    expect(addToLibraryMutate).toHaveBeenCalledTimes(1);
    expect(addToLibraryMutate.mock.calls[0]?.[0]).toEqual({ gameId: VALID_GAME_ID });
  });

  it('#5315: own variant (?vista=catalogo) — the chat CTA links to the chat of the game page, not disabled', () => {
    // kbStatus comes only from the gamebooks: for an ordinary game it is absent, and the CTA used to stay disabled.
    detailMockState.data = makeDetail({ kbStatus: undefined });
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    const cta = document.querySelector('[data-slot="game-detail-chat-tab-open-cta"]');
    expect(cta?.tagName).toBe('A');
    expect(cta).toHaveAttribute('href', `/library/${VALID_GAME_ID}/agent`);
    expect(cta).not.toHaveAttribute('data-disabled');
  });

  it('#5315: after adding the game, replaces the address with the game page', () => {
    detailMockState.data = makeDetail({ libraryEntryId: '' });
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    addToLibraryMutate.mockImplementation((_vars: unknown, options?: { onSuccess?: () => void }) =>
      options?.onSuccess?.()
    );

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    fireEvent.click(screen.getByRole('button', { name: 'Aggiungi' }));
    expect(routerReplace).toHaveBeenCalledWith(`/library/${VALID_GAME_ID}`);
    // The catalog page of a game in the library sends the user on: it does not stay in the history.
    expect(routerPush).not.toHaveBeenCalled();
  });

  // #5397 (#5286): the server's text is in English and offered a plan. The library full is recognized by its code
  // and said in the app's words; any other refusal still shows the server's message.
  it("#5397: the library full is said in the app's words, with no plan to buy", () => {
    detailMockState.data = makeDetail({ libraryEntryId: '' });
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    addToLibraryMutate.mockImplementation(
      (_vars: unknown, options?: { onError?: (error: unknown) => void }) =>
        options?.onError?.(
          new ApiError({
            message:
              'Game library limit reached (5 games for free tier). Upgrade your subscription.',
            statusCode: 400,
            code: 'quota_exceeded',
          })
        )
    );

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    fireEvent.click(screen.getByRole('button', { name: 'Aggiungi' }));
    expect(vi.mocked(toast.error)).toHaveBeenCalledTimes(1);
    expect(vi.mocked(toast.error)).toHaveBeenCalledWith(
      'Hai raggiunto il limite di giochi in libreria del tuo piano. Togline uno per aggiungerne un altro.'
    );
    expect(routerReplace).not.toHaveBeenCalled();
  });

  it("#5397: another refusal of the add still shows the server's message", () => {
    detailMockState.data = makeDetail({ libraryEntryId: '' });
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    addToLibraryMutate.mockImplementation(
      (_vars: unknown, options?: { onError?: (error: unknown) => void }) =>
        options?.onError?.(
          new ApiError({ message: 'Game not found', statusCode: 404, code: 'not_found' })
        )
    );

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    fireEvent.click(screen.getByRole('button', { name: 'Aggiungi' }));
    expect(vi.mocked(toast.error)).toHaveBeenCalledWith('Game not found');
  });

  // #5315: two ways to see a given state of the page, both of which replace the read: they send nobody anywhere.
  it('#5315: a state forced by ?state= sends nobody anywhere, and reads nothing again', () => {
    searchParamsState.vista = '';
    searchParamsState.value = 'error';
    const refetch = vi.fn();
    useLibraryGameDetailSpy.mockImplementation(() => ({
      data: makeDetail(),
      isLoading: false,
      isError: false,
      isSuccess: true,
      isFetchedAfterMount: true,
      refetch,
    }));

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    expect(document.querySelector('[data-slot="game-detail-error"]')).toBeInTheDocument();
    expect(routerReplace).not.toHaveBeenCalled();
    expect(refetch).not.toHaveBeenCalled();
  });

  it('#5315: the visual-test fixture sends nobody anywhere, whatever the read says', () => {
    searchParamsState.vista = '';
    mockIsVisualTestBuild = true;
    mockFixtureData = makeDetail({ gameTitle: 'Fixture Wingspan' });
    const refetch = vi.fn();
    useLibraryGameDetailSpy.mockImplementation(() => ({
      data: makeDetail(),
      isLoading: false,
      isError: false,
      isSuccess: true,
      isFetchedAfterMount: true,
      refetch,
    }));

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    expect(document.querySelector('[data-slot="game-detail-hero"]')).toBeInTheDocument();
    expect(routerReplace).not.toHaveBeenCalled();
    expect(refetch).not.toHaveBeenCalled();
  });

  it('Issue #1466: own variant exposes the Stats tab with KpiCards (no gate)', () => {
    detailMockState.data = makeDetail(); // default own variant
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    // Stats tab button is present and NOT locked
    const statsTab = document.querySelector('[data-tab-key="stats"]');
    expect(statsTab).toBeInTheDocument();
    expect(statsTab).toHaveAttribute('data-locked', 'false');

    // Stats panel exists in the DOM (hidden until clicked, but its content is the own-variant flow,
    // not the gate).
    const statsPanel = document.querySelector('[data-slot="game-detail-panel-stats"]');
    expect(statsPanel).toBeInTheDocument();
    expect(statsPanel?.querySelector('[data-slot="game-detail-community-gate"]')).toBeNull();
  });

  // ─── Issue #1464 — House rules CRUD visibility per variant ───────────────

  it('Issue #1464: own variant renders GameDetailHouseRulesList inside Info panel', () => {
    detailMockState.data = makeDetail(); // own variant
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    const infoPanel = document.querySelector('[data-slot="game-detail-panel-info"]');
    expect(infoPanel).toBeInTheDocument();
    expect(
      infoPanel?.querySelector('[data-slot="game-detail-house-rules-list"]')
    ).toBeInTheDocument();
  });

  // ─── #5419 — the refusal of the cap of the house rules (#5386) ────────────

  const overTheCap = () =>
    new ApiError({
      message: 'A game\u2019s memory cannot hold more than 20 house rules.',
      statusCode: 400,
      code: 'house_rules_limit',
    });
  const LIMIT_MESSAGE =
    'Le regole della casa di questo gioco sono al limite: al massimo 20 regole, e 6000 caratteri in tutto. Accorcia o elimina una regola.';

  it('#5419: a new rule over the cap says why, and comes back in the form with its text', async () => {
    detailMockState.data = makeDetail(); // own variant
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    houseRulesMock.addAsync.mockRejectedValue(overTheCap());
    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    fireEvent.click(screen.getByRole('button', { name: '+ Aggiungi' }));
    fireEvent.change(screen.getByPlaceholderText('Scrivi una regola...'), {
      target: { value: 'Si pesca una carta in più.' },
    });
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Salva' }));
    });

    expect(houseRulesMock.addAsync).toHaveBeenCalledWith('Si pesca una carta in più.');
    expect(toast.error).toHaveBeenCalledWith(LIMIT_MESSAGE);
    expect(screen.getByPlaceholderText('Scrivi una regola...')).toHaveValue(
      'Si pesca una carta in più.'
    );
  });

  it('#5419: an edit over the cap says why, and comes back in the edit with its text', async () => {
    detailMockState.data = makeDetail();
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    houseRulesMock.rules = [
      {
        id: 'r1',
        description: 'Si pesca una carta.',
        addedAt: '2026-12-01T10:00:00Z',
        source: 'UserAdded',
      },
    ];
    houseRulesMock.updateAsync.mockRejectedValue(overTheCap());
    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    fireEvent.click(screen.getByRole('button', { name: 'Modifica' }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Modifica' }), {
      target: { value: 'Si pescano due carte.' },
    });
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Aggiorna' }));
    });

    expect(houseRulesMock.updateAsync).toHaveBeenCalledWith({
      ruleId: 'r1',
      description: 'Si pescano due carte.',
    });
    expect(toast.error).toHaveBeenCalledWith(LIMIT_MESSAGE);
    expect(screen.getByRole('textbox', { name: 'Modifica' })).toHaveValue('Si pescano due carte.');
  });

  it('#5419: a deletion the server refuses says so, with the generic message', async () => {
    detailMockState.data = makeDetail();
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    houseRulesMock.rules = [
      {
        id: 'r1',
        description: 'Si pesca una carta.',
        addedAt: '2026-12-01T10:00:00Z',
        source: 'UserAdded',
      },
    ];
    houseRulesMock.removeAsync.mockRejectedValue(
      new ApiError({ message: 'boom', statusCode: 500 })
    );
    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    fireEvent.click(screen.getByRole('button', { name: 'Elimina' }));
    const confirm = await screen.findByRole('dialog');
    await act(async () => {
      fireEvent.click(within(confirm).getByRole('button', { name: 'Elimina' }));
    });

    expect(houseRulesMock.removeAsync).toHaveBeenCalledWith('r1');
    expect(toast.error).toHaveBeenCalledWith('Non è stato possibile eliminare la regola. Riprova.');
  });

  it('Issue #1464: community variant skips the house-rules list', () => {
    detailMockState.data = makeDetail({ libraryEntryId: '' });
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    expect(document.querySelector('[data-slot="game-detail-house-rules-list"]')).toBeNull();
  });

  // ─── #2309 — Documents tab wiring (lazy useSharedGameDetail) ──────────────

  it('#2309 DEC-B: does NOT fetch SharedGameDetail when default tab=info', () => {
    detailMockState.data = makeDetail();
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    // Default tab is 'info'; lazy gate must NOT fetch.
    expect(useSharedGameDetailSpy).toHaveBeenCalledWith(
      expect.objectContaining({ id: VALID_GAME_ID, enabled: false })
    );
  });

  it('#2309 DEC-B: fetches SharedGameDetail when user clicks Documents tab', async () => {
    detailMockState.data = makeDetail();
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    const docsTabButton = document.getElementById('game-detail-tab-documents');
    expect(docsTabButton).not.toBeNull();
    act(() => {
      fireEvent.click(docsTabButton as HTMLElement);
    });

    // Post-click the hook re-renders with enabled=true.
    expect(useSharedGameDetailSpy).toHaveBeenCalledWith(
      expect.objectContaining({ id: VALID_GAME_ID, enabled: true })
    );
  });

  it('#2309 DEC-A: maps PublishedKbPreview to GameDetailKbDocEntry on Documents tab', () => {
    detailMockState.data = makeDetail();
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    sharedGameDetailState.kbs = [
      {
        id: 'kb-azul-ita',
        language: 'it',
        totalChunks: 42,
        indexedAt: '2026-01-15T00:00:00Z',
      },
    ];

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);
    const docsTabButton = document.getElementById('game-detail-tab-documents');
    act(() => {
      fireEvent.click(docsTabButton as HTMLElement);
    });

    // The list component renders the title we mapped (`KB IT`).
    expect(document.body.textContent).toContain('KB IT');
  });

  it('#2309 DEC-C: fires telemetry when kbStatus=ready but kbs[] empty (Documents tab open)', async () => {
    detailMockState.data = makeDetail(); // kbStatus default likely undefined; override:
    detailMockState.data = { ...detailMockState.data!, kbStatus: 'ready' };
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    sharedGameDetailState.kbs = []; // empty list — DEC-C edge

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);
    const docsTabButton = document.getElementById('game-detail-tab-documents');
    act(() => {
      fireEvent.click(docsTabButton as HTMLElement);
    });

    expect(trackEventSpy).toHaveBeenCalledWith('documents_tab_empty_when_kb_ready', {
      gameId: VALID_GAME_ID,
    });
  });

  it('#2309 DEC-C: does NOT fire telemetry when kbStatus=indexing (transient state, not a real gap)', () => {
    detailMockState.data = { ...makeDetail(), kbStatus: 'indexing' };
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    sharedGameDetailState.kbs = [];

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);
    const docsTabButton = document.getElementById('game-detail-tab-documents');
    act(() => {
      fireEvent.click(docsTabButton as HTMLElement);
    });

    expect(trackEventSpy).not.toHaveBeenCalledWith(
      'documents_tab_empty_when_kb_ready',
      expect.anything()
    );
  });

  // ─── #4084 — Rules tab wiring (lazy useGameRules, real data not a literal) ───
  //
  // Before this fix GameDetailView passed `sections={[]}` straight to
  // GameDetailRulesAccordion — no hook, no query, no gate. These tests guard the
  // fix the same way #2309's DEC-B tests guard the Documents tab: gating on open,
  // AND that opening it actually surfaces real data, not a dead literal.

  it('#4084: does NOT fetch rules when default tab=info', () => {
    detailMockState.data = makeDetail();
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    expect(useGameRulesSpy).toHaveBeenCalledWith(
      VALID_GAME_ID,
      expect.objectContaining({ enabled: false })
    );
  });

  it('#4084: fetches rules when user clicks the Rules tab', () => {
    detailMockState.data = makeDetail();
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    const rulesTabButton = document.getElementById('game-detail-tab-rules');
    expect(rulesTabButton).not.toBeNull();
    act(() => {
      fireEvent.click(rulesTabButton as HTMLElement);
    });

    expect(useGameRulesSpy).toHaveBeenCalledWith(
      VALID_GAME_ID,
      expect.objectContaining({ enabled: true })
    );
  });

  it('#4084: renders a real rule section on the Rules tab instead of the dead literal', () => {
    detailMockState.data = makeDetail();
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    gameRulesState.ruleSpecs = [
      {
        id: 'spec-1',
        gameId: VALID_GAME_ID,
        version: 'v1',
        createdAt: '2026-01-01T00:00:00.000Z',
        createdByUserId: null,
        parentVersionId: null,
        atoms: [
          {
            id: 'a1',
            text: 'Mescola il mazzo prima di iniziare.',
            section: 'Setup',
            page: null,
            line: null,
          },
        ],
      },
    ];

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);
    const rulesTabButton = document.getElementById('game-detail-tab-rules');
    act(() => {
      fireEvent.click(rulesTabButton as HTMLElement);
    });

    // Regression guard: `sections={[]}` can never render this, since [] has no section
    // to group into — this text can ONLY appear if real data reached the component.
    expect(document.body.textContent).toContain('Setup');
  });

  it('#4084: the "view all rules" link survives a genuinely empty rule-spec list', () => {
    detailMockState.data = makeDetail();
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);
    gameRulesState.ruleSpecs = []; // real backend "no rules published" — not the old literal

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);
    const rulesTabButton = document.getElementById('game-detail-tab-rules');
    act(() => {
      fireEvent.click(rulesTabButton as HTMLElement);
    });

    const rulesPanel = document.querySelector('[data-slot="game-detail-panel-rules"]');
    expect(
      rulesPanel?.querySelector('[data-slot="game-detail-rules-view-all"]')
    ).toBeInTheDocument();
  });

  // ─── Issue #1471 — Chat preview in the chat panel, regression guard ───

  it('Issue #1471: chat panel contains GameDetailChatTab inline preview', () => {
    detailMockState.data = makeDetail(); // own variant
    detailMockState.isSuccess = true;
    useLibraryGameDetailSpy.mockReturnValue(detailMockState);

    renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);

    const chatPanel = document.querySelector('[data-slot="game-detail-panel-chat"]');
    expect(chatPanel).toBeInTheDocument();
    expect(chatPanel?.querySelector('[data-slot="game-detail-chat-tab"]')).toBeInTheDocument();
    // Issue #4138: e la lista agenti NON c'e' piu`.
    expect(document.querySelector('[data-slot="game-detail-agents-list"]')).not.toBeInTheDocument();
  });

  // #4155: il cancello RAG apre il manuale solo a chi dichiara di possedere il gioco. Il dettaglio
  // offre la dichiarazione per un gioco in libreria che non ha ancora accesso, e solo per quello.
  describe('ownership declaration CTA (#4155)', () => {
    function renderWith(detail: Partial<import('@/hooks/queries/useLibrary').LibraryGameDetail>) {
      detailMockState.data = makeDetail(detail);
      detailMockState.isSuccess = true;
      useLibraryGameDetailSpy.mockImplementation(() => ({ ...detailMockState }));
      renderWithIntl(<GameDetailView gameId={VALID_GAME_ID} />);
    }

    it('is offered for a game in the library without access to its manual', () => {
      renderWith({ hasRagAccess: false });

      expect(screen.getByTestId('game-detail-ownership-cta')).toBeInTheDocument();
      expect(
        screen.getByRole('button', { name: 'Dichiara di possedere Wingspan Test' })
      ).toBeInTheDocument();
    });

    it('is not offered once the user can read the manual', () => {
      renderWith({ hasRagAccess: true });

      expect(screen.queryByTestId('game-detail-ownership-cta')).not.toBeInTheDocument();
    });

    it('is not offered for a wishlist entry, where the declaration is refused', () => {
      // UserLibraryEntry.DeclareOwnership rifiuta una voce in wishlist (DomainException → 400):
      // offrirla lì sarebbe un pulsante che fallisce sempre.
      renderWith({ currentState: 'Wishlist', hasRagAccess: false });

      expect(screen.queryByTestId('game-detail-ownership-cta')).not.toBeInTheDocument();
    });

    it('is not offered for a game outside the library', () => {
      renderWith({ libraryEntryId: '', hasRagAccess: false });

      expect(screen.queryByTestId('game-detail-ownership-cta')).not.toBeInTheDocument();
    });
  });
});
