/**
 * #5315 (tappa 2 di #5297, decisione 14 del piano): dalla libreria alla partita, sul telefono. La copertina del gioco
 * apre la pagina del gioco, «Gioca adesso» il foglio «Chi gioca?», e «Inizia la partita» crea, fa sedere e avvia la
 * partita in una richiesta sola, poi porta alla pagina live. Due percorsi: un gioco del catalogo dalla libreria, e un
 * gioco privato senza PDF dalla lista dei giochi privati (la libreria del catalogo non li elenca:
 * `GetUserLibraryQueryHandler`).
 *
 * Il backend è finto e tenuto in memoria (`FakeBackend`): registra ogni richiesta con il suo corpo, e fa fallire il test
 * su qualunque richiesta a `/api/v1/` che nessuna rotta serve. Le asserzioni leggono il corpo della `POST` che crea la
 * partita, non solo lo schermo; la pagina live si regge sulla partita che quella `POST` ha descritto.
 *
 * Le trappole di uno spec con un finto backend (vedi `chat-answer-intent.spec.ts`, #5000):
 * - nel browser `getApiBase()` è `''`: le chiamate sono relative, e le rotte usano `**\/api/v1/**`;
 * - il cookie di sessione vale solo con `PLAYWRIGHT_AUTH_BYPASS=true`, che il `webServer` di `playwright.config.ts`
 *   imposta; un `next dev` avviato a mano lo vuole esplicito;
 * - le risposte devono passare gli schemi Zod, con UUID validi; le forme senza schema si leggono nel client;
 * - il service worker della PWA scavalca `page.route`: `serviceWorkers: 'block'`;
 * - il controllo finale sta nello smontaggio del fixture, che un test saltato non crea: un `afterEach` girerebbe anche
 *   sui progetti saltati e leggerebbe un finto che non c'è.
 *
 * Su una PR verso `main-dev` Playwright non gira: lo spec si fa girare in locale
 * (`pnpm exec playwright test e2e/flows/library-to-live-game.spec.ts --project=mobile-chrome`).
 */

import { test as base, expect, type Page, type Route } from '@playwright/test';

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

/** The game the test plays: a catalog game in the library, or a private game of the user. */
type Scenario = 'catalog' | 'private';

/**
 * `fakeBackend(...)` builds the fake of a test. The check that every request had an answer runs in the teardown of the
 * fixture, which a skipped test never creates.
 */
const test = base.extend<{ fakeBackend: (scenario: Scenario) => FakeBackend }>({
  // eslint-disable-next-line no-empty-pattern -- Playwright fixtures destructure their dependencies; this has none
  fakeBackend: async ({}, use) => {
    const created: FakeBackend[] = [];
    await use(scenario => {
      const backend = new FakeBackend(scenario);
      created.push(backend);
      return backend;
    });
    for (const backend of created) {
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

  constructor(private readonly scenario: Scenario) {}

  async install(page: Page): Promise<void> {
    // The consent banner covers the bottom of every page: answered before the first load.
    await seedCookieConsent(page);
    await page.context().addCookies([
      { name: 'meepleai_session', value: 'fake-session', domain: 'localhost', path: '/' },
      { name: 'meepleai_user_role', value: 'user', domain: 'localhost', path: '/' },
    ]);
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
    if (at('GET', '/api/v1/sessions/active')) {
      return json(200, {
        sessions: [],
        total: 0,
        page: 1,
        pageSize: Number(url.searchParams.get('limit') ?? 1),
      });
    }
    if (at('GET', `/api/v1/users/${USER_ID}/chat-sessions/recent`)) {
      return json(200, []);
    }

    if (this.scenario === 'catalog') {
      // ── The library: one catalog game, Catan, and nothing else in its other sources ──
      if (at('GET', '/api/v1/library')) {
        return json(200, {
          items: [this.libraryEntry()],
          page: 1,
          pageSize: 50,
          totalCount: 1,
          totalPages: 1,
          hasNextPage: false,
          hasPreviousPage: false,
        });
      }
      if (at('GET', '/api/v1/kb-docs')) {
        return json(200, { items: [], total: 0, page: 1, pageSize: 20 });
      }
      if (at('GET', '/api/v1/activity')) {
        return json(200, { success: true, items: [], count: 0 });
      }

      // ── The page of the game ──
      if (at('GET', `/api/v1/library/games/${GAME_ID}`)) {
        return json(200, this.libraryGameDetail());
      }
      if (at('GET', `/api/v1/shared-games/${GAME_ID}`)) {
        return json(200, this.sharedGame());
      }
      // A catalog game, not a private one: the page asks both, and the private route answers what the server would.
      if (at('GET', `/api/v1/private-games/${GAME_ID}`)) {
        return json(404, { error: 'not a private game' });
      }
      // No game books (the libro-game view); the endpoints answer [] for a game without them.
      if (at('GET', '/api/v1/gamebooks') || at('GET', '/api/v1/gamebook/books')) {
        return json(200, []);
      }
      // No house rules yet: the server answers 404 (`HandleGetGameMemory`), which the section reads as «none».
      if (at('GET', `/api/v1/agent-memory/games/${GAME_ID}/memory`)) {
        return json(404, { error: 'no memory yet' });
      }
    } else {
      // ── The private games of the user, and the page of the one of the test ──
      if (at('GET', '/api/v1/private-games')) {
        return json(200, {
          items: [this.privateGame()],
          page: 1,
          pageSize: 12,
          totalCount: 1,
          totalPages: 1,
          hasNextPage: false,
          hasPreviousPage: false,
        });
      }
      if (at('GET', `/api/v1/private-games/${PRIVATE_GAME_ID}`)) {
        return json(200, this.privateGame());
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
        rulesLoaded: this.scenario === 'catalog' ? true : null,
      });
    }
    if (at('GET', `/api/v1/live-sessions/${SESSION_ID}/stream`)) {
      // The events of the game: none yet. `retry` keeps the browser from reconnecting while the test runs.
      return route.fulfill({
        status: 200,
        contentType: 'text/event-stream',
        body: 'retry: 600000\n\n',
      });
    }

    this.unserved.push(`${method} ${url.pathname}${url.search}`);
    return route.fulfill({ status: 404, contentType: 'application/json', body: '{}' });
  }

  /** The summary asked for this game, by the parameter of its kind (`liveSessionsClient.getGamePlaySummary`). */
  private isSummaryOfThisGame(url: URL): boolean {
    const param = this.scenario === 'catalog' ? 'gameId' : 'privateGameId';
    return url.searchParams.get(param) === this.gameId() && url.searchParams.size === 1;
  }

  /** `UserLibraryEntryDto` of Catan, in the list of the library. */
  private libraryEntry() {
    return {
      id: LIBRARY_ENTRY_ID,
      userId: USER_ID,
      gameId: GAME_ID,
      gameTitle: 'Catan',
      gamePublisher: 'Kosmos',
      gameYearPublished: 1995,
      gameIconUrl: null,
      gameImageUrl: null,
      coverUrl: null,
      addedAt: NOW,
      notes: null,
      isFavorite: false,
      currentState: 'Owned',
      stateChangedAt: null,
      stateNotes: null,
      hasKb: true,
      kbCardCount: 1,
      kbIndexedCount: 1,
      kbProcessingCount: 0,
      ownershipDeclaredAt: NOW,
      hasRagAccess: true,
      agentIsOwned: true,
      minPlayers: 3,
      maxPlayers: 4,
      playingTimeMinutes: 90,
      complexityRating: null,
      averageRating: null,
      timesPlayed: 0,
      lastPlayed: null,
    };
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
    return this.scenario === 'catalog'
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
    return this.scenario === 'catalog'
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
 * The paths the page goes through from now on (the main frame, history navigations included). A card must open the page
 * of the game itself: `/games/[id]` sends a game of the library on to `/library/[id]` (C5), so a card pointing there
 * would land on the same address after a detour that the final address does not show.
 */
function recordPaths(page: Page): string[] {
  const paths: string[] = [];
  page.on('framenavigated', frame => {
    if (frame === page.mainFrame()) paths.push(new URL(frame.url()).pathname);
  });
  return paths;
}

/** The live page shows the game the request created: its title comes from `GET /live-sessions/{id}`. */
async function expectLivePage(page: Page, title: string): Promise<void> {
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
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
    expect([...new Set(paths)]).toEqual([`/library/${GAME_ID}`]);

    await page.getByRole('button', { name: 'Gioca adesso' }).click();
    await seatAndStart(page, 'Punti vittoria');

    await expect(page).toHaveURL(new RegExp(`/sessions/${SESSION_ID}/live$`));
    // One request, with the whole table and the scoring of the game's toolkit.
    expect(backend.bodiesOf('POST', '/api/v1/live-sessions')).toEqual([
      {
        gameName: 'Catan',
        gameId: GAME_ID,
        initialPlayers: [
          { displayName: USER_NAME, userId: USER_ID },
          { displayName: COMPANION.displayName, userId: COMPANION.userId },
          { displayName: GUEST_NAME },
        ],
        startImmediately: true,
        scoringDimensions: ['Punti vittoria'],
        dimensionUnits: { 'Punti vittoria': 'PV' },
      },
    ]);
    await expectLivePage(page, 'Catan');
  });

  test('a private game without a PDF: the same sheet, the game by its private id, scored in «Punti»', async ({
    page,
    fakeBackend,
  }) => {
    const backend = fakeBackend('private');
    await backend.install(page);
    await page.goto('/library/private');

    const card = page.getByTestId('games-grid').getByText('Tombola di famiglia');
    await expect(card).toBeVisible();
    const paths = recordPaths(page);
    await card.click();
    await expect(page).toHaveURL(new RegExp(`/library/private/${PRIVATE_GAME_ID}$`));
    await expect(
      page.getByRole('heading', { level: 1, name: 'Tombola di famiglia' })
    ).toBeVisible();
    expect([...new Set(paths)]).toEqual([`/library/private/${PRIVATE_GAME_ID}`]);
    // No PDF, and the game starts all the same.
    await expect(page.getByRole('status').filter({ hasText: 'Regole da caricare' })).toBeVisible();

    await page.getByRole('button', { name: 'Gioca adesso' }).click();
    await seatAndStart(page, 'Punti');

    await expect(page).toHaveURL(new RegExp(`/sessions/${SESSION_ID}/live$`));
    // The private game goes by its own id, never as `gameId` (the column of the catalog games), and without a toolkit
    // the scoring is the default one.
    expect(backend.bodiesOf('POST', '/api/v1/live-sessions')).toEqual([
      {
        gameName: 'Tombola di famiglia',
        privateGameId: PRIVATE_GAME_ID,
        initialPlayers: [
          { displayName: USER_NAME, userId: USER_ID },
          { displayName: COMPANION.displayName, userId: COMPANION.userId },
          { displayName: GUEST_NAME },
        ],
        startImmediately: true,
        scoringDimensions: ['Punti'],
        dimensionUnits: { Punti: 'pts' },
      },
    ]);
    await expectLivePage(page, 'Tombola di famiglia');
  });
});
