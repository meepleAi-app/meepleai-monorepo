/**
 * #5315 (tappa 2 di #5297, decisione 14 del piano): dalla libreria alla partita, sul telefono. La copertina del gioco
 * apre la pagina del gioco, «Gioca adesso» il foglio «Chi gioca?», e «Inizia la partita» crea, fa sedere e avvia la
 * partita in una richiesta sola, poi porta alla pagina live. Due percorsi, tutti e due dalla libreria (`/library`, la home
 * «I miei giochi», che dal #5464 elenca anche i giochi privati): un gioco del catalogo, e un gioco privato senza PDF.
 *
 * I link vecchi portano allo stesso avvio (Review Focus del piano, «Link vecchi»): `/sessions/new?gameId=` apre la pagina
 * del gioco con il foglio aperto, anche per un gioco privato (tre pagine: `/sessions/new`, `/library/[id]`,
 * `/library/private/[id]`); `/games/[id]` di un gioco nella libreria porta alla sua pagina; `/library/[id]` di un gioco
 * del catalogo che non è nella libreria porta a `/games/[id]`, e lì resta. Ogni passo ha i suoi test unitari, con il router finto: solo qui si
 * segue la catena intera.
 *
 * Il backend è finto e tenuto in memoria (`FakeBackend`): registra ogni richiesta con il suo corpo, e fa fallire il test
 * su qualunque richiesta a `/api/v1/` che nessuna rotta serve, anche dopo la fine del test, finché la pagina chiede.
 * Le asserzioni leggono il corpo della `POST` che crea la partita, non solo lo schermo; la pagina live si regge sulla
 * partita che quella `POST` ha descritto.
 *
 * Le trappole di uno spec con un finto backend (vedi `_helpers/fakeGameChatBackend.ts`, #5000):
 * - le rotte non guardano l'host (`**\/api/v1/**`): quasi tutte le chiamate sono relative (nel browser `getApiBase()` è
 *   `''`), ma i client dei librigame usano `NEXT_PUBLIC_API_BASE || 'http://localhost:8080'` (`gamebooks-list.ts`,
 *   `gamebook.ts`), e su questa macchina la 8080 è l'API vera di Docker: una rotta ristretta all'origine della pagina
 *   le manderebbe lì;
 * - il cookie di sessione vale solo con `PLAYWRIGHT_AUTH_BYPASS=true`, che il `webServer` di `playwright.config.ts`
 *   imposta; un `next dev` avviato a mano lo vuole esplicito;
 * - le risposte devono passare gli schemi Zod, con UUID validi; le forme senza schema si leggono nel client;
 * - il service worker della PWA scavalca `page.route`: `serviceWorkers: 'block'`;
 * - il controllo finale sta nello smontaggio del fixture, che un test saltato non crea: un `afterEach` girerebbe anche
 *   sui progetti saltati e leggerebbe un finto che non c'è;
 * - lo stream della partita (`useSessionStream`) si riapre da sé un secondo dopo ogni chiusura, `retry:` o no: il finto
 *   lo tiene aperto, senza eventi;
 * - un build con `NEXT_PUBLIC_VISUAL_TEST_FIXTURE_ENABLED=1` (quello del gate a11y e delle baseline dei mockup) mostra i
 *   fixture visivi al posto dei dati del finto: `/games/[id]` non porta più alla libreria, e la pagina live è la partita
 *   finta, con gli stessi giocatori (Marco, Luca, Giulia). Lo spec vuole un build senza quel flag (#5405): le
 *   asserzioni che il flag fa cadere lo dicono nel messaggio (`WITHOUT_VISUAL_FIXTURES`), e l'avvio controlla il nome
 *   provvisorio della partita, `Sessione <id>`, che il fixture non ha.
 *
 * Su una PR verso `main-dev` Playwright non gira: lo spec si fa girare in locale
 * (`pnpm exec playwright test e2e/flows/library-to-live-game.spec.ts --project=mobile-chrome`). Il percorso contro
 * l'API vera del ramo (l'avvio atomico, la quota, il titolo del gioco privato) è nella «Verifica finale» del piano.
 */

import { test as base, expect, type Page, type Route } from '@playwright/test';

import { seedAuthSession } from '../_helpers/seedAuthSession';
import { seedCookieConsent } from '../_helpers/seedCookieConsent';

const USER_ID = '5a1e0c2d-3b4f-4a6e-8c7d-9e0f1a2b3c4d';
const USER_NAME = 'Giulia';
const GAME_ID = '0c9e8d7f-6a5b-4c3d-9e2f-1a0b9c8d7e6f';
const LIBRARY_ENTRY_ID = '1d0f9e8a-7b6c-4d5e-8f3a-2b1c0d9e8f7a';
const PRIVATE_GAME_ID = '2e1a0f9b-8c7d-4e6f-9a4b-3c2d1e0f9a8b';
const SESSION_ID = '3f2b1a0c-9d8e-4f7a-8b5c-4d3e2f1a0b9c';
/** A companion with an account, the one the test seats. */
const COMPANION = { userId: '4a3c2b1d-0e9f-4a8b-9c6d-5e4f3a2b1c0d', displayName: 'Marco' } as const;
/** A companion without an account, recent but left out of the table. */
const RECENT_GUEST = { userId: null, displayName: 'Nonna Pina' } as const;
const GUEST_NAME = 'Luca';
const NOW = '2026-12-13T12:00:00Z';
/**
 * The message of the assertions that a build with `NEXT_PUBLIC_VISUAL_TEST_FIXTURE_ENABLED=1` makes fail (#5405): with
 * the flag the pages show their visual fixtures, not the fake backend.
 */
const WITHOUT_VISUAL_FIXTURES =
  'this spec needs a build without NEXT_PUBLIC_VISUAL_TEST_FIXTURE_ENABLED: with the flag the pages show their visual fixtures, not the fake backend (#5405)';
/** Quiet this long, the page has stopped asking (Playwright's `networkidle` waits 500 ms). */
const QUIET_MS = 1_000;
const SETTLE_MAX_MS = 15_000;

interface RecordedRequest {
  readonly method: string;
  readonly path: string;
  readonly body: unknown;
}

interface CreateSessionBody {
  readonly gameName: string;
  readonly gameId?: string;
  readonly privateGameId?: string;
  readonly initialPlayers: ReadonlyArray<{ displayName: string; userId?: string }>;
  readonly scoringDimensions: readonly string[];
  readonly dimensionUnits: Record<string, string>;
}

/** The game the test plays: a catalog game, or a private game of the user. */
type Scenario = 'catalog' | 'private';

interface FakeBackendOptions {
  /** The catalog game is in the library of the user (default). Out of it, the library answers 404 for it. */
  readonly inLibrary?: boolean;
  /**
   * Other catalog games in the library, whose titles sort before Catan's, so that the library lists them first and
   * Catan's card is reached by scrolling the list. Never opened: no route of the fake serves their pages.
   */
  readonly otherGames?: number;
  /**
   * The rulebook of the catalog game (#4729): `ready` (default) has its PDF read; `missing` has none, so the page of the
   * game says «Regole da caricare» and the assistant of the started game says it cannot answer on the rules. The
   * private game has no PDF in either case.
   */
  readonly rules?: 'ready' | 'missing';
}

/**
 * `fakeBackend(...)` builds the fake of a test. The check that every request had an answer runs in the teardown of the
 * fixture, which a skipped test never creates.
 */
const test = base.extend<{
  fakeBackend: (scenario: Scenario, options?: FakeBackendOptions) => FakeBackend;
}>({
  // `page`: torn down after this fixture, so the page is still open, and still asking, while the check waits.
  fakeBackend: async ({ page: _page }, use) => {
    const created: FakeBackend[] = [];
    await use((scenario, options) => {
      const backend = new FakeBackend(scenario, options);
      created.push(backend);
      return backend;
    });
    for (const backend of created) {
      // The test ends on what it saw, and the page goes on asking: the live page opens its stream after its title is
      // on screen. Read too early, the list would miss a request that comes later, on some runs only.
      expect(await backend.settled(), 'the page stops asking the fake backend').toBe(true);
      expect(backend.unserved, 'every request to /api/v1/ has a route in the fake backend').toEqual(
        []
      );
    }
  },
});

test.use({ serviceWorkers: 'block' });
// The phone (decision 14): one run, on the mobile-chrome project (390×844). The other projects skip it.
test.skip(
  ({ browserName, isMobile, viewport }) =>
    browserName !== 'chromium' || !isMobile || (viewport?.width ?? Infinity) > 480,
  'Phone in Chromium only (mobile-chrome, 390×844)'
);

class FakeBackend {
  readonly requests: RecordedRequest[] = [];
  readonly unserved: string[] = [];
  /** The body of the `POST` that created the game, once it came: the live page shows that game. */
  private created: CreateSessionBody | null = null;
  /** When the last request reached the fake. */
  private lastRequestAt = Date.now();

  private readonly inLibrary: boolean;
  private readonly otherGames: number;
  /** The catalog game has its rulebook read (`FakeBackendOptions.rules`); never the private one. */
  private readonly rulesReady: boolean;

  constructor(
    private readonly scenario: Scenario,
    options: FakeBackendOptions = {}
  ) {
    this.inLibrary = options.inLibrary ?? true;
    this.otherGames = options.otherGames ?? 0;
    this.rulesReady = scenario === 'catalog' && (options.rules ?? 'ready') === 'ready';
  }

  /**
   * Waits until no request has reached the fake for `QUIET_MS` (the page has made the requests of what it shows), for
   * `SETTLE_MAX_MS` at most. `false` if the page never stopped: a page that keeps asking, or two that keep sending the
   * user to each other.
   */
  async settled(): Promise<boolean> {
    const start = Date.now();
    while (Date.now() - start < SETTLE_MAX_MS) {
      if (Date.now() - this.lastRequestAt >= QUIET_MS) return true;
      await new Promise(resolve => setTimeout(resolve, 100));
    }
    return false;
  }

  async install(page: Page): Promise<void> {
    // The consent banner covers the bottom of every page: answered before the first load.
    await seedCookieConsent(page);
    await seedAuthSession(page);
    // The live page opens its SignalR hub on the API host (`getHubBase()`, an absolute address, not under /api/v1):
    // refused here, so that the browser never reaches a real API, and the page goes on without it.
    await page.route('**/hubs/**', route => route.abort('failed'));
    await page.route('**/api/v1/**', route => this.handle(route));
  }

  /** The bodies of the requests to one path, in order. */
  bodiesOf(method: string, path: string): unknown[] {
    return this.requests.filter(r => r.method === method && r.path === path).map(r => r.body);
  }

  private gameId(): string {
    return this.scenario === 'catalog' ? GAME_ID : PRIVATE_GAME_ID;
  }

  /** The game as `GET /live-sessions/{id}` returns it: what the `POST` asked for, started. */
  private liveSessionDto(body: CreateSessionBody) {
    const players = body.initialPlayers.map((player, index) => ({
      id: `9a8b7c6d-5e4f-4a3b-8c2d-${String(index + 1).padStart(12, '0')}`,
      userId: player.userId ?? null,
      displayName: player.displayName,
      avatarUrl: null,
      color: ['Red', 'Blue', 'Green'][index] ?? 'Yellow',
      role: index === 0 ? 'Host' : 'Player',
      teamId: null,
      totalScore: 0,
      currentRank: index + 1,
      joinedAt: NOW,
      isActive: true,
    }));
    return {
      id: SESSION_ID,
      sessionCode: 'ABC123',
      gameId: body.gameId ?? null,
      gameName: body.gameName,
      gameSlug: 'gioco',
      createdByUserId: USER_ID,
      status: 'InProgress',
      visibility: 'Private',
      groupId: null,
      createdAt: NOW,
      startedAt: NOW,
      pausedAt: null,
      completedAt: null,
      updatedAt: NOW,
      lastSavedAt: null,
      currentTurnIndex: 0,
      currentTurnPlayerId: players[0]?.id ?? null,
      agentMode: 'None',
      notes: null,
      players,
      teams: [],
      roundScores: [],
      scoringConfig: {
        enabledDimensions: body.scoringDimensions,
        dimensionUnits: body.dimensionUnits,
      },
    };
  }

  private async handle(route: Route): Promise<void> {
    const request = route.request();
    const url = new URL(request.url());
    const method = request.method();
    let body: unknown = null;
    try {
      body = request.postDataJSON();
    } catch {
      body = request.postData();
    }
    this.requests.push({ method, path: url.pathname, body });
    this.lastRequestAt = Date.now();

    const json = (status: number, payload: unknown) =>
      route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(payload) });
    const at = (m: string, path: string) => method === m && url.pathname === path;
    const gameId = this.gameId();

    // ── The user ──
    if (at('GET', '/api/v1/auth/me')) {
      return json(200, {
        user: {
          id: USER_ID,
          email: 'giulia@meepleai.dev',
          displayName: USER_NAME,
          role: 'User',
          onboardingCompleted: true,
          onboardingSkipped: false,
          emailVerified: true,
        },
        expiresAt: '2099-01-01T00:00:00Z',
      });
    }
    if (at('GET', '/api/v1/auth/session/status')) {
      return json(200, {
        expiresAt: '2099-01-01T00:00:00Z',
        lastSeenAt: null,
        remainingMinutes: 60,
      });
    }

    // ── The shell of the app around the pages: not under test, answered empty and valid for its schema. Named one by
    // one, so that a request nobody expected still fails the test. ──
    if (at('GET', '/api/v1/status-banner') || at('GET', '/api/v1/sessions/current')) {
      return route.fulfill({ status: 204 });
    }
    // #5464: the bar of the game in progress, on top of every page of the shell. The user has none until the test starts one,
    // and the live page it opens is immersive (no bar): «nothing in progress», 204.
    if (at('GET', '/api/v1/live-sessions/in-progress')) {
      return route.fulfill({ status: 204 });
    }
    if (at('GET', '/api/v1/sessions/active')) {
      return json(200, {
        sessions: [],
        total: 0,
        page: 1,
        pageSize: Number(url.searchParams.get('limit') ?? 1),
      });
    }

    // No game books (the libro-game view, and the counters of `useLibraryGameDetail`); the endpoints answer [] for a
    // user without them. Asked at `http://localhost:8080`, not at the page's origin.
    if (at('GET', '/api/v1/gamebooks') || at('GET', '/api/v1/gamebook/books')) {
      return json(200, []);
    }

    // ── The library, `/library` (#5464): the games of the scenario, the catalog ones and the private ones in one list ──
    if (at('GET', '/api/v1/library/home')) {
      return json(200, { games: this.homeGames() });
    }

    if (this.scenario === 'catalog') {
      // ── The page of the game ──
      if (at('GET', `/api/v1/library/games/${GAME_ID}`)) {
        // Out of the library, the server answers 404 (`GetGameDetailQueryHandler`, no entry).
        return this.inLibrary
          ? json(200, this.libraryGameDetail())
          : json(404, { error: 'not in the library' });
      }
      if (at('GET', `/api/v1/shared-games/${GAME_ID}`)) {
        return json(200, this.sharedGame());
      }
      // A catalog game, not a private one: the page asks both, and the private route answers what the server would.
      if (at('GET', `/api/v1/private-games/${GAME_ID}`)) {
        return json(404, { error: 'not a private game' });
      }
      // No house rules yet: the server answers 404 (`HandleGetGameMemory`), which the section reads as «none».
      if (at('GET', `/api/v1/agent-memory/games/${GAME_ID}/memory`)) {
        return json(404, { error: 'no memory yet' });
      }
    } else {
      // ── The page of the private game of the test ──
      if (at('GET', `/api/v1/private-games/${PRIVATE_GAME_ID}`)) {
        return json(200, this.privateGame());
      }
      // `/library/[id]` asks the three sources for the id (`useLibraryGameDetail`): neither the library nor the catalog
      // knows a private game (the library entry has no catalog game: `UserLibraryRepository.GetUserGameWithStatsAsync`).
      if (
        at('GET', `/api/v1/library/games/${PRIVATE_GAME_ID}`) ||
        at('GET', `/api/v1/shared-games/${PRIVATE_GAME_ID}`)
      ) {
        return json(404, { error: 'not found' });
      }
      // The indexing badge of the card. No PDF, no indexed document: the server answers 404
      // (`GetGamePdfIndexingStatusQueryHandler`), and the badge shows nothing.
      if (at('GET', `/api/v1/library/games/${PRIVATE_GAME_ID}/pdf-status`)) {
        return json(404, { error: 'VectorDocument not found' });
      }
    }

    // ── The page of the game, for both kinds ──
    if (at('GET', `/api/v1/knowledge-base/${gameId}/status`)) {
      return json(200, this.rulesStatus());
    }
    if (at('GET', `/api/v1/games/${gameId}/pdfs`)) {
      // `{ pdfs }`, as `documentsClient.getDocumentsByGame` reads it.
      return json(200, { pdfs: this.documents() });
    }
    if (at('GET', '/api/v1/chat-threads') && url.searchParams.get('gameId') === gameId) {
      // `{ threads, count }`, as `chatClient.getThreadsByGame` reads it.
      return json(200, { threads: [], count: 0 });
    }
    if (at('GET', '/api/v1/live-sessions/game-summary') && this.isSummaryOfThisGame(url)) {
      return json(200, { active: null, lastCompleted: null });
    }

    // ── The sheet «Chi gioca?» ──
    if (at('GET', '/api/v1/live-sessions/recent-companions')) {
      return json(200, [
        { ...COMPANION, lastPlayedAt: '2026-12-10T20:00:00Z' },
        { ...RECENT_GUEST, lastPlayedAt: '2026-12-01T20:00:00Z' },
      ]);
    }
    if (at('GET', `/api/v1/game-toolkits/by-game/${GAME_ID}`) && this.scenario === 'catalog') {
      // A published toolkit with its scoring: the default of the sheet.
      return json(200, [
        {
          isPublished: true,
          scoringTemplate: { dimensions: ['Punti vittoria'], defaultUnit: 'PV' },
        },
      ]);
    }
    if (
      at('GET', `/api/v1/game-toolkits/by-private-game/${PRIVATE_GAME_ID}`) &&
      this.scenario === 'private'
    ) {
      // No toolkit: the sheet scores in «Punti».
      return json(200, []);
    }

    // ── The start of the game: one request creates, seats and starts it ──
    if (at('POST', '/api/v1/live-sessions')) {
      this.created = body as CreateSessionBody;
      return route.fulfill({
        status: 201,
        contentType: 'application/json',
        body: JSON.stringify(SESSION_ID),
      });
    }

    // ── The live page of the game just created ──
    if (at('GET', `/api/v1/live-sessions/${SESSION_ID}`) && this.created) {
      return json(200, this.liveSessionDto(this.created));
    }
    if (at('GET', `/api/v1/live-sessions/${SESSION_ID}/diary`)) {
      return json(200, []);
    }
    if (at('GET', `/api/v1/live-sessions/${SESSION_ID}/assistant`)) {
      // `SessionAssistantPanelDto` of a game just started: nothing said yet. `rulesLoaded` is null for a private game.
      return json(200, {
        availability: { enabled: true, code: null },
        messages: [],
        proposals: [],
        rulesLoaded: this.scenario === 'catalog' ? this.rulesReady : null,
      });
    }
    if (at('GET', `/api/v1/live-sessions/${SESSION_ID}/stream`)) {
      // The events of the game: none yet, and the stream stays open. Not answered: a fulfilled body ends the stream,
      // and `useSessionStream` opens it again a second later, whatever `retry:` says, for as long as the page lives.
      return;
    }

    this.unserved.push(`${method} ${url.pathname}${url.search}`);
    return route.fulfill({ status: 404, contentType: 'application/json', body: '{}' });
  }

  /** The summary asked for this game, by the parameter of its kind (`liveSessionsClient.getGamePlaySummary`). */
  private isSummaryOfThisGame(url: URL): boolean {
    const param = this.scenario === 'catalog' ? 'gameId' : 'privateGameId';
    return url.searchParams.get(param) === this.gameId() && url.searchParams.size === 1;
  }

  /**
   * `LibraryHomeGame` (`GET /library/home`) of the scenario. The catalog one: Catan if it is in the library, after
   * `otherGames` games whose titles sort before it (the home lists by title, so that Catan's card is reached by
   * scrolling the list). The private one: the game of the user, which the list now has.
   */
  private homeGames() {
    const game = (
      gameId: string,
      isPrivate: boolean,
      title: string,
      tint: 'Bosco' | 'Terracotta',
      minPlayers: number,
      maxPlayers: number,
      rulesReady: boolean
    ) => ({
      gameId,
      isPrivate,
      title,
      tint,
      coverUrl: null,
      minPlayers,
      maxPlayers,
      rulesReady,
      lastCompletedAt: null,
      inProgress: false,
    });
    if (this.scenario === 'private') {
      return [game(PRIVATE_GAME_ID, true, 'Tombola di famiglia', 'Terracotta', 2, 10, false)];
    }
    return [
      ...Array.from({ length: this.otherGames }, (_, index) =>
        game(
          `8d7c6b5a-4e3f-4b2a-9c8d-${String(index + 1).padStart(12, '0')}`,
          false,
          `Alfa ${index + 1}`,
          'Bosco',
          3,
          4,
          false
        )
      ),
      ...(this.inLibrary ? [game(GAME_ID, false, 'Catan', 'Bosco', 3, 4, this.rulesReady)] : []),
    ];
  }

  /** `GameDetailDto` (`GET /library/games/{id}`): Catan is in the library. */
  private libraryGameDetail() {
    return {
      id: LIBRARY_ENTRY_ID,
      userId: USER_ID,
      gameId: GAME_ID,
      gameTitle: 'Catan',
      gamePublisher: 'Kosmos',
      gameYearPublished: 1995,
      gameDescription: null,
      gameIconUrl: null,
      gameImageUrl: null,
      minPlayers: 3,
      maxPlayers: 4,
      playTimeMinutes: 90,
      complexityRating: null,
      averageRating: null,
      addedAt: NOW,
      notes: null,
      isFavorite: false,
      currentState: 'Owned',
      stateChangedAt: null,
      stateNotes: null,
      isAvailableForPlay: true,
      timesPlayed: 0,
      lastPlayed: null,
      winRate: null,
      avgDuration: null,
      hasRagAccess: true,
    };
  }

  private sharedGame() {
    return {
      id: GAME_ID,
      bggId: null,
      title: 'Catan',
      yearPublished: 1995,
      description: '',
      minPlayers: 3,
      maxPlayers: 4,
      playingTimeMinutes: 90,
      minAge: 10,
      complexityRating: null,
      averageRating: null,
      rules: null,
      status: 'Published',
      createdBy: USER_ID,
      modifiedBy: null,
      createdAt: NOW,
      modifiedAt: null,
      faqs: [],
      erratas: [],
      designers: [],
      publishers: [],
      categories: [],
      mechanics: [],
      tint: 'Bosco',
    };
  }

  /** `PrivateGameDto`: added by hand, no cover, so the tint of the house. */
  private privateGame() {
    return {
      id: PRIVATE_GAME_ID,
      ownerId: USER_ID,
      source: 'Manual',
      bggId: null,
      title: 'Tombola di famiglia',
      minPlayers: 2,
      maxPlayers: 10,
      yearPublished: null,
      description: null,
      playingTimeMinutes: 45,
      minAge: null,
      complexityRating: null,
      imageUrl: null,
      thumbnailUrl: null,
      createdAt: NOW,
      updatedAt: null,
      bggSyncedAt: null,
      canProposeToCatalog: false,
      tint: 'Terracotta',
      agentDefinitionId: null,
    };
  }

  /** Catan has its rules ready; the private game has no PDF. */
  private rulesStatus() {
    return this.rulesReady
      ? {
          status: 'Completed',
          progress: 100,
          totalChunks: 12,
          processedChunks: 12,
          indexedDocumentCount: 1,
          readinessErrorCode: null,
        }
      : {
          status: 'Pending',
          progress: 0,
          totalChunks: 0,
          processedChunks: 0,
          indexedDocumentCount: 0,
          readinessErrorCode: null,
        };
  }

  /** `PdfDocumentDto`, in the shape the server sends (`documentsClient.test.ts`, #4356). */
  private documents() {
    return this.rulesReady
      ? [
          {
            id: '6b5d4c3e-2f1a-4b0c-9d8e-7f6a5b4c3d2e',
            gameId: GAME_ID,
            fileName: 'catan-regolamento.pdf',
            filePath: `pdfs/${GAME_ID}/catan-regolamento.pdf`,
            fileSizeBytes: 28963,
            uploadedAt: NOW,
            processedAt: NOW,
            pageCount: 12,
            documentType: 'base',
            isPublic: false,
            processingState: 'Ready',
            progressPercentage: 100,
            retryCount: 0,
            maxRetries: 3,
            canRetry: false,
            errorCategory: null,
            processingError: null,
            documentCategory: 'Rulebook',
            baseDocumentId: null,
            isActiveForRag: true,
            hasAcceptedDisclaimer: false,
            versionLabel: null,
          },
        ]
      : [];
  }
}

/**
 * The sheet «Chi gioca?»: seats the recent companion with an account and a guest typed by name, then starts.
 * `scoring` is what the closed scoring entry shows: the default the request will carry.
 */
async function seatAndStart(page: Page, scoring: string): Promise<void> {
  const sheet = page.getByTestId('who-plays-sheet');
  await expect(sheet).toBeVisible();
  const players = sheet.getByTestId('who-plays-player-name');
  // The user is at the table already, as host.
  await expect(players).toHaveText(['Tu']);

  // `exact`: the ✕ of a seated player is «Togli Marco dal tavolo».
  const companion = sheet.getByRole('button', { name: COMPANION.displayName, exact: true });
  await expect(companion).toHaveAttribute('aria-pressed', 'false');
  await companion.click();
  await expect(companion).toHaveAttribute('aria-pressed', 'true');

  await sheet.getByRole('textbox', { name: "Nome dell'ospite" }).fill(GUEST_NAME);
  await sheet.getByRole('button', { name: 'Aggiungi', exact: true }).click();

  // The order of the table is the order of the turns: the host, then who was added, in that order.
  await expect(players).toHaveText(['Tu', COMPANION.displayName, GUEST_NAME]);
  await expect(sheet.getByRole('button', { name: /^Punteggio/ })).toHaveText(
    new RegExp(`^Punteggio\\s*${scoring}\\s*›$`)
  );

  await sheet.getByRole('button', { name: 'Inizia la partita' }).click();
}

/**
 * The empty assistant of a game just started, and its notice that the game has no rulebook ready (#4729). The live page
 * reads its words from the catalogue, in the language of the browser (`en-US` in this config), so they match both; and
 * it mounts the panel twice, for the phone and for the desktop, one of them hidden: the visible one is the one read.
 */
const ASSISTANT_EMPTY =
  /Dimmi un punteggio o chiedimi a chi tocca|Tell me a score or ask whose turn it is/;
const RULES_MISSING = '[data-slot="session-assistant-rules-missing"]';
const visibleRulesMissing = (page: Page) => page.locator(RULES_MISSING).filter({ visible: true });

/**
 * The paths the page goes through from now on (the main frame, history navigations included), a path repeated in a row
 * counted once. A card must open the page of the game itself: `/games/[id]` sends a game of the library on to
 * `/library/[id]` (C5), so a card pointing there would land on the same address after a detour that the final address
 * does not show. And two pages that send the user to each other show up as a path that comes back.
 */
function recordPaths(page: Page): string[] {
  const paths: string[] = [];
  page.on('framenavigated', frame => {
    if (frame !== page.mainFrame()) return;
    const path = new URL(frame.url()).pathname;
    if (paths.at(-1) !== path) paths.push(path);
  });
  return paths;
}

/**
 * The body of the one `POST` that starts the game of the test: the whole table, the host first with their id, the
 * companion with theirs, the guest without; the game by the id of its kind (a private game never as `gameId`, the
 * column of the catalog games); the scoring of the game's toolkit, or the default «Punti» without one.
 */
function expectedStart(scenario: Scenario): CreateSessionBody & { startImmediately: true } {
  const initialPlayers = [
    { displayName: USER_NAME, userId: USER_ID },
    { displayName: COMPANION.displayName, userId: COMPANION.userId },
    { displayName: GUEST_NAME },
  ];
  return scenario === 'catalog'
    ? {
        gameName: 'Catan',
        gameId: GAME_ID,
        initialPlayers,
        startImmediately: true,
        scoringDimensions: ['Punti vittoria'],
        dimensionUnits: { 'Punti vittoria': 'PV' },
      }
    : {
        gameName: 'Tombola di famiglia',
        privateGameId: PRIVATE_GAME_ID,
        initialPlayers,
        startImmediately: true,
        scoringDimensions: ['Punti'],
        dimensionUnits: { Punti: 'pts' },
      };
}

/**
 * From the open sheet to the live page: seats and starts, checks the one request that started the game, and the live
 * page, which shows the game that request described (its title comes from `GET /live-sessions/{id}`).
 */
async function playFromTheSheet(
  page: Page,
  backend: FakeBackend,
  scenario: Scenario
): Promise<void> {
  const start = expectedStart(scenario);
  await seatAndStart(page, start.scoringDimensions[0]);

  await expect(page).toHaveURL(new RegExp(`/sessions/${SESSION_ID}/live$`));
  expect(backend.bodiesOf('POST', '/api/v1/live-sessions')).toEqual([start]);
  await expect(page.getByRole('heading', { level: 1, name: start.gameName })).toBeVisible();
  // The live page of this game, not the visual fixture: the fixture seats the same players, but its session is not
  // named after the id of the one the fake created (`Sessione <id>`, SessionLiveView).
  await expect(
    page.locator('[data-slot="session-live-top-bar"]'),
    WITHOUT_VISUAL_FIXTURES
  ).toHaveAttribute('aria-label', new RegExp(SESSION_ID.slice(0, 8)));
}

test.describe('from the library to a started game, on the phone (#5315)', () => {
  test('a catalog game: the cover, «Gioca adesso», a companion and a guest, the live page', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('catalog');
    await backend.install(page);
    await page.goto('/library');

    const card = page.locator('[data-slot="library-grid-card"]', { hasText: 'Catan' });
    await expect(card).toBeVisible();
    const paths = recordPaths(page);
    await card.click();
    await expect(page).toHaveURL(new RegExp(`/library/${GAME_ID}$`));
    await expect(page.getByRole('heading', { level: 1, name: 'Catan' })).toBeVisible();
    expect(paths).toEqual([`/library/${GAME_ID}`]);

    await page.getByRole('button', { name: 'Gioca adesso' }).click();
    await playFromTheSheet(page, backend, 'catalog');
    // With the rulebook read, the assistant says nothing about it (#4729).
    await expect(page.getByText(ASSISTANT_EMPTY).filter({ visible: true })).toBeVisible();
    await expect(page.locator(RULES_MISSING)).toHaveCount(0);
  });

  // #4729: a game without a rulebook starts all the same, and the assistant of the game says what it cannot do, with
  // the way to the upload: the documents of the game, where the page of the game sends too.
  test('a catalog game without a rulebook: it starts, and the assistant says so, with the way to the upload', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('catalog', { rules: 'missing' });
    await backend.install(page);
    await page.goto(`/library/${GAME_ID}`);
    await expect(page.getByRole('heading', { level: 1, name: 'Catan' })).toBeVisible();
    await expect(page.getByRole('status').filter({ hasText: 'Regole da caricare' })).toBeVisible();

    await page.getByRole('button', { name: 'Gioca adesso' }).click();
    await playFromTheSheet(page, backend, 'catalog');

    const notice = visibleRulesMissing(page);
    await expect(notice).toBeVisible();
    await expect(notice).toHaveAttribute('role', 'status');
    await expect(notice).toContainText(
      /non posso rispondere sulle regole|cannot answer rules questions/
    );
    await expect(
      notice.getByRole('link', { name: /Carica il PDF delle regole|Upload the rules PDF/ })
    ).toHaveAttribute('href', `/library/${GAME_ID}/kb`);
  });

  test('a private game without a PDF: the same sheet, the game by its private id, scored in «Punti»', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('private');
    await backend.install(page);
    await page.goto('/library');

    // The home lists the private games with the catalog ones (#5464): the card is the same, and leads to the private page.
    const card = page.locator('[data-slot="library-grid-card"]', {
      hasText: 'Tombola di famiglia',
    });
    await expect(card).toBeVisible();
    const paths = recordPaths(page);
    await card.click();
    await expect(page).toHaveURL(new RegExp(`/library/private/${PRIVATE_GAME_ID}$`));
    await expect(
      page.getByRole('heading', { level: 1, name: 'Tombola di famiglia' })
    ).toBeVisible();
    expect(paths).toEqual([`/library/private/${PRIVATE_GAME_ID}`]);
    // No PDF, and the game starts all the same.
    await expect(page.getByRole('status').filter({ hasText: 'Regole da caricare' })).toBeVisible();

    await page.getByRole('button', { name: 'Gioca adesso' }).click();
    await playFromTheSheet(page, backend, 'private');
  });
});

test.describe('the old addresses lead to the same start (#5315, «Link vecchi»)', () => {
  test('/sessions/new?gameId= of a catalog game: the page of the game with the sheet open, then the same start', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('catalog');
    await backend.install(page);
    await page.goto(`/sessions/new?gameId=${GAME_ID}`);

    // `/library/[id]?play=1` opened the sheet, and `play` left the address.
    await expect(page).toHaveURL(new RegExp(`/library/${GAME_ID}$`));
    await playFromTheSheet(page, backend, 'catalog');
  });

  test('/sessions/new?gameId= of a private game: through /library/[id] to its own page, the sheet open', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('private');
    await backend.install(page);
    const paths = recordPaths(page);
    await page.goto(`/sessions/new?gameId=${PRIVATE_GAME_ID}`);

    // `/library/[id]` passes the private id on to `/library/private/[id]` with its `?play=1`, which opens the sheet
    // there and leaves the address.
    await expect(page).toHaveURL(new RegExp(`/library/private/${PRIVATE_GAME_ID}$`));
    expect(paths).toContain(`/library/${PRIVATE_GAME_ID}`);
    await playFromTheSheet(page, backend, 'private');
  });

  test('/games/[id] of a game in the library: the page of the game', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('catalog');
    await backend.install(page);
    const paths = recordPaths(page);
    await page.goto(`/games/${GAME_ID}`);

    await expect(page, WITHOUT_VISUAL_FIXTURES).toHaveURL(new RegExp(`/library/${GAME_ID}$`));
    await expect(page.getByRole('button', { name: 'Gioca adesso' })).toBeVisible();
    expect(paths).toEqual([`/games/${GAME_ID}`, `/library/${GAME_ID}`]);
  });

  test('/library/[id] of a catalog game out of the library: the catalog page, and it stays there', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('catalog', { inLibrary: false });
    await backend.install(page);
    const paths = recordPaths(page);
    await page.goto(`/library/${GAME_ID}`);

    await expect(page).toHaveURL(new RegExp(`/games/${GAME_ID}$`));
    // `/games/[id]` sends the games of the library to `/library/[id]` (C5), and `/library/[id]` sends the others here:
    // if either decided wrong, the two pages would send the user to each other, and the page would never stop asking.
    expect(await backend.settled(), 'the page stops asking the fake backend').toBe(true);
    expect(paths).toEqual([`/library/${GAME_ID}`, `/games/${GAME_ID}`]);
    await expect(
      page.getByRole('heading', { level: 1, name: 'Catan' }),
      WITHOUT_VISUAL_FIXTURES
    ).toBeVisible();
  });
});

test.describe('the page of the game opens from its top (#5315)', () => {
  // Next brings a new page to the top with one write of `scrollTop`; with `html { scroll-behavior: smooth }` and no
  // `data-scroll-behavior="smooth"` on <html> that write only started an animation, and Next fell back to
  // `scrollIntoView()` on the first element of the page: the band ended 56 px up, under the sticky top bar. A card at
  // the top of the list hid it (nothing to scroll back); a card far down the list showed it.
  test('a card far down the library: the page starts at its top, the band not under the top bar', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('catalog', { otherGames: 16 });
    await backend.install(page);
    await page.goto('/library');

    const card = page.locator('[data-slot="library-grid-card"]', { hasText: 'Catan' });
    await card.scrollIntoViewIfNeeded();
    // The case under test: the list is scrolled down to reach the card.
    expect(await page.evaluate(() => window.scrollY)).toBeGreaterThan(400);
    await card.click();
    await expect(page).toHaveURL(new RegExp(`/library/${GAME_ID}$`));
    await expect(page.getByRole('heading', { level: 1, name: 'Catan' })).toBeVisible();
    // Once the page has made its requests, any scroll it started has ended.
    expect(await backend.settled(), 'the page stops asking the fake backend').toBe(true);

    const start = await page.evaluate(() => {
      const band = document.querySelector('header[aria-label="Catan"]');
      if (!band) return null;
      const rect = band.getBoundingClientRect();
      // What the user sees at the top edge of the band: the band itself, or what covers it.
      const seen = document.elementFromPoint(rect.left + rect.width / 2, Math.max(rect.top, 0) + 1);
      return { scrollY: window.scrollY, bandTopSeen: band.contains(seen) };
    });
    expect(start).toEqual({ scrollY: 0, bandTopSeen: true });
  });
});

test.describe('Back and Forward bring back the scroll of the page (#5358)', () => {
  /** Waits until `window.scrollY` stays put, and returns it: the restore can land a few frames after the URL. */
  async function settledScrollY(page: Page): Promise<number> {
    let last = -1;
    for (let attempt = 0; attempt < 40; attempt++) {
      const now = await page.evaluate(() => window.scrollY);
      if (now === last) return now;
      last = now;
      await page.waitForTimeout(150);
    }
    return last;
  }

  test('the library: Back from the page of the game returns to the card that opened it', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('catalog', { otherGames: 16 });
    await backend.install(page);
    await page.goto('/library');

    const card = page.locator('[data-slot="library-grid-card"]', { hasText: 'Catan' });
    await card.scrollIntoViewIfNeeded();
    const before = await settledScrollY(page);
    // The case under test: the list is scrolled down to reach the card.
    expect(before).toBeGreaterThan(400);
    await card.click();
    await expect(page).toHaveURL(new RegExp(`/library/${GAME_ID}$`));
    await expect(page.getByRole('heading', { level: 1, name: 'Catan' })).toBeVisible();
    expect(await backend.settled(), 'the page of the game stops asking').toBe(true);

    await page.goBack();
    await expect(page).toHaveURL(/\/library$/);
    await expect(card).toBeVisible();
    expect(Math.abs((await settledScrollY(page)) - before)).toBeLessThanOrEqual(2);
  });

  test('the page of the game: Forward returns to where it was scrolled', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('catalog', { otherGames: 16 });
    await backend.install(page);
    await page.goto('/library');
    await page.locator('[data-slot="library-grid-card"]', { hasText: 'Catan' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Catan' })).toBeVisible();
    expect(await backend.settled(), 'the page of the game stops asking').toBe(true);

    await page.evaluate(() =>
      window.scrollTo({ top: document.documentElement.scrollHeight, behavior: 'instant' })
    );
    const scrolled = await settledScrollY(page);
    expect(scrolled, 'the page of the game is long enough to scroll').toBeGreaterThan(200);

    await page.goBack();
    await expect(page).toHaveURL(/\/library$/);
    await page.goForward();
    await expect(page).toHaveURL(new RegExp(`/library/${GAME_ID}$`));
    await expect(page.getByRole('heading', { level: 1, name: 'Catan' })).toBeVisible();
    expect(Math.abs((await settledScrollY(page)) - scrolled)).toBeLessThanOrEqual(2);
  });
});
