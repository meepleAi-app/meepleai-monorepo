/**
 * Journey 1: Pre-Game Assistance E2E Tests
 *
 * Tests the complete pre-game workflow for users preparing to play:
 * 1. AI Chat - Ask setup questions
 * 2. Checklist - Mark setup items completed (future feature)
 * 3. Regolamento (Rules) - View/access rulebook PDF
 *
 * The chat of the game (#5367) runs on a fake backend held in memory (`FakeGameChatBackend`): the game page and its
 * chat read the game from the library, the state of its rules and its conversations; the first question creates the
 * thread, the stream answers, and the chat reads the saved exchange again when the stream closes, as the server saves
 * it (D1). The answer of a real model is the subject of `smoke-real-llm/game-night-happy-path.spec.ts`.
 *
 * Related Issue: #2843 - E2E User Journey Tests
 * Epic: #2823
 */

import { seedCookieConsent } from '../_helpers/seedCookieConsent';
import { expect, test, type Page, type Route } from '../fixtures';
import { WaitHelper } from '../helpers/WaitHelper';
import { AuthHelper, USER_FIXTURES } from '../pages';

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';

// UUIDs: the library client refuses any other id before asking, and the chat says «Gioco non trovato».
const MOCK_GAME = {
  id: '5b2f7c1e-8d4a-4e6b-9f30-1a2b3c4d5e6f',
  title: 'Wingspan',
  bggId: 266192,
  minPlayers: 1,
  maxPlayers: 5,
  minPlayTimeMinutes: 40,
  maxPlayTimeMinutes: 70,
  complexity: 2.44,
  yearPublished: 2019,
  description: 'Bird collection and habitat building game',
  thumbnailUrl: 'https://cf.geekdo-images.com/wingspan-thumb.jpg',
  imageUrl: 'https://cf.geekdo-images.com/wingspan-full.jpg',
};

const MOCK_BGG_DETAILS = {
  bggId: 266192,
  name: 'Wingspan',
  yearPublished: 2019,
  description: MOCK_GAME.description,
  thumbnailUrl: MOCK_GAME.thumbnailUrl,
  imageUrl: MOCK_GAME.imageUrl,
  minPlayers: 1,
  maxPlayers: 5,
  playingTime: 70,
  minPlayTime: 40,
  maxPlayTime: 70,
  publishers: ['Stonemaier Games'],
  designers: ['Elizabeth Hargrave'],
  categories: ['Animals', 'Card Game'],
  mechanics: ['Set Collection', 'Hand Management', 'Dice Rolling'],
};

const MOCK_PDF = {
  id: '6c3a8d2f-9e5b-4f7c-8a41-2b3c4d5e6f70',
  gameId: MOCK_GAME.id,
  fileName: 'wingspan_rulebook.pdf',
  filePath: '/pdfs/wingspan_rulebook.pdf',
  fileSizeBytes: 2048000,
  processingStatus: 'Completed',
  uploadedAt: new Date().toISOString(),
  processedAt: new Date().toISOString(),
  pageCount: 12,
  documentType: 'base',
  isPublic: false,
};

// ── The fake backend of the chat of the game (#5367) ──

const USER_ID = '7d4b9e3a-0f6c-4a8d-9b52-3c4d5e6f7081';
const LIBRARY_ENTRY_ID = '8e5c0f4b-1a7d-4b9e-8c63-4d5e6f708192';
const THREAD_ID = '9f6d1a5c-2b8e-4c0f-9d74-5e6f708192a3';
const QUESTION_ID = 'a07e2b6d-3c9f-4d1a-8e85-6f708192a3b4';
const ANSWER_ID = 'b18f3c7e-4d0a-4e2b-9f96-708192a3b4c5';
const NOW = '2026-12-15T10:00:00Z';
/** The page of the rulebook the answer refers to. */
const ANSWER_PAGE = 3;
/** The answer of the fake, one token at a time. */
const SETUP_ANSWER_TOKENS = [
  'Place the board in the middle of the table, ',
  'shuffle the bird cards ',
  'and give each player five of them.',
] as const;
const SETUP_ANSWER = SETUP_ANSWER_TOKENS.join('');
/** `QA_EVENT_TYPES` of `chatClient.ts`. */
const TOKEN_EVENT = 7;
const COMPLETE_EVENT = 4;

interface RecordedRequest {
  readonly method: string;
  readonly path: string;
  readonly body: unknown;
}

interface ThreadMessage {
  readonly id: string;
  readonly role: 'user' | 'assistant';
  readonly content: string;
  readonly timestamp: string;
  readonly references?: ReadonlyArray<{ pdfId: string; page: number }>;
}

/**
 * Wingspan is a catalog game in the library of the user, with its rules ready, and no conversation yet. Every request
 * to `/api/v1/` comes here, whatever the host (`**\/api/v1/**`): the browser asks the page's origin, the game book
 * clients `http://localhost:8080`. A request no route serves is answered 404, so that none reaches a real API.
 */
class FakeGameChatBackend {
  readonly requests: RecordedRequest[] = [];
  private messages: ThreadMessage[] = [];
  private threadCreated = false;

  async install(page: Page): Promise<void> {
    // The consent banner covers the bottom of the page, where the field is.
    await seedCookieConsent(page);
    await page.route('**/api/v1/**', route => this.handle(route));
  }

  /** The bodies of the requests to one path, in order. */
  bodiesOf(method: string, path: string): unknown[] {
    return this.requests.filter(r => r.method === method && r.path === path).map(r => r.body);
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

    // ── The user, and the shell of the app around the pages ──
    if (at('GET', '/api/v1/auth/me')) {
      return json(200, {
        user: {
          id: USER_ID,
          email: 'user@meepleai.dev',
          displayName: 'Regular User',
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
    if (at('GET', '/api/v1/status-banner') || at('GET', '/api/v1/sessions/current')) {
      return route.fulfill({ status: 204 });
    }
    if (at('GET', '/api/v1/sessions/active')) {
      return json(200, { sessions: [], total: 0, page: 1, pageSize: 1 });
    }
    if (at('GET', '/api/v1/gamebooks') || at('GET', '/api/v1/gamebook/books')) {
      return json(200, []);
    }

    // ── The game: in the library, so its page and its chat open (`useLibraryGameDetail`) ──
    if (at('GET', `/api/v1/library/games/${MOCK_GAME.id}`)) {
      return json(200, libraryGameDetail());
    }
    if (at('GET', `/api/v1/shared-games/${MOCK_GAME.id}`)) {
      return json(200, sharedGame());
    }
    if (at('GET', `/api/v1/private-games/${MOCK_GAME.id}`)) {
      return json(404, { error: 'not a private game' });
    }
    if (at('GET', `/api/v1/knowledge-base/${MOCK_GAME.id}/status`)) {
      return json(200, {
        status: 'Completed',
        progress: 100,
        totalChunks: 12,
        processedChunks: 12,
        indexedDocumentCount: 1,
        readinessErrorCode: null,
      });
    }
    if (at('GET', `/api/v1/games/${MOCK_GAME.id}/pdfs`)) {
      return json(200, { pdfs: [rulebook()] });
    }

    // ── The page of the game, around «Chiedi alle regole» ──
    if (at('GET', `/api/v1/agent-memory/games/${MOCK_GAME.id}/memory`)) {
      return json(404, { error: 'no memory yet' });
    }
    if (
      at('GET', '/api/v1/live-sessions/game-summary') &&
      url.searchParams.get('gameId') === MOCK_GAME.id
    ) {
      return json(200, { active: null, lastCompleted: null });
    }

    // ── The conversations of the game ──
    if (at('GET', '/api/v1/chat-threads') && url.searchParams.get('gameId') === MOCK_GAME.id) {
      const threads = this.messages.length > 0 ? [this.thread()] : [];
      return json(200, { threads, count: threads.length });
    }
    if (at('POST', '/api/v1/chat-threads')) {
      this.threadCreated = true;
      return json(201, this.thread());
    }
    if (at('GET', `/api/v1/chat-threads/${THREAD_ID}`) && this.threadCreated) {
      return json(200, this.thread());
    }

    // ── The answer: the server saves question and answer before the Complete (D1) ──
    if (at('POST', '/api/v1/agents/qa/stream')) {
      const question = (body as { query?: string } | null)?.query ?? '';
      const references = [{ pdfId: MOCK_PDF.id, page: ANSWER_PAGE }];
      this.messages = [
        { id: QUESTION_ID, role: 'user', content: question, timestamp: NOW },
        { id: ANSWER_ID, role: 'assistant', content: SETUP_ANSWER, timestamp: NOW, references },
      ];
      const events = [
        ...SETUP_ANSWER_TOKENS.map(token => ({ type: TOKEN_EVENT, data: { token } })),
        { type: COMPLETE_EVENT, data: { answerMessageId: ANSWER_ID, references } },
      ];
      return route.fulfill({
        status: 200,
        contentType: 'text/event-stream',
        body: [
          ...events.map(event => `data: ${JSON.stringify(event)}\n\n`),
          'data: [DONE]\n\n',
        ].join(''),
      });
    }

    return route.fulfill({ status: 404, contentType: 'application/json', body: '{}' });
  }

  /** `ChatThreadDto` of the conversation, with what the server saved. */
  private thread() {
    return {
      id: THREAD_ID,
      gameId: MOCK_GAME.id,
      privateGameId: null,
      agentId: null,
      agentType: 'auto',
      title: null,
      createdAt: NOW,
      lastMessageAt: this.messages.length > 0 ? NOW : null,
      messageCount: this.messages.length,
      messages: this.messages,
    };
  }
}

/** `GameDetailDto` (`GET /library/games/{id}`): Wingspan is in the library, with access to its rules. */
function libraryGameDetail() {
  return {
    id: LIBRARY_ENTRY_ID,
    userId: USER_ID,
    gameId: MOCK_GAME.id,
    gameTitle: MOCK_GAME.title,
    gamePublisher: 'Stonemaier Games',
    gameYearPublished: MOCK_GAME.yearPublished,
    gameDescription: MOCK_GAME.description,
    // No cover: the images of BGG never reach the browser (#2123).
    gameIconUrl: null,
    gameImageUrl: null,
    minPlayers: MOCK_GAME.minPlayers,
    maxPlayers: MOCK_GAME.maxPlayers,
    playTimeMinutes: MOCK_GAME.maxPlayTimeMinutes,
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

function sharedGame() {
  return {
    id: MOCK_GAME.id,
    bggId: null,
    title: MOCK_GAME.title,
    yearPublished: MOCK_GAME.yearPublished,
    description: MOCK_GAME.description,
    minPlayers: MOCK_GAME.minPlayers,
    maxPlayers: MOCK_GAME.maxPlayers,
    playingTimeMinutes: MOCK_GAME.maxPlayTimeMinutes,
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

/** `PdfDocumentDto` of the rulebook, in the shape the server sends. */
function rulebook() {
  return {
    id: MOCK_PDF.id,
    gameId: MOCK_GAME.id,
    fileName: MOCK_PDF.fileName,
    filePath: `pdfs/${MOCK_GAME.id}/${MOCK_PDF.fileName}`,
    fileSizeBytes: MOCK_PDF.fileSizeBytes,
    uploadedAt: NOW,
    processedAt: NOW,
    pageCount: MOCK_PDF.pageCount,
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
  };
}

/** Asks `question` in the chat of the game and waits for the whole answer, once the stream has closed. */
async function askTheChat(page: Page, question: string): Promise<void> {
  const messageInput = page.getByPlaceholder('Chiedi una regola…');
  await expect(messageInput).toBeEnabled({ timeout: 10000 });
  await messageInput.fill(question);
  await page.getByRole('button', { name: 'Invia la domanda' }).click();

  await expect(page.getByRole('article', { name: 'Domanda' })).toContainText(question);
  await expect(page.getByRole('article', { name: 'Risposta' })).toContainText(SETUP_ANSWER, {
    timeout: 30000,
  });
  // While the answer is being written the send button is «Ferma la risposta».
  await expect(page.getByRole('button', { name: 'Ferma la risposta' })).toHaveCount(0, {
    timeout: 30000,
  });
}

test.describe('Journey 1: Pre-Game Assistance', () => {
  // The service worker of the PWA would send the requests past `page.route`.
  test.use({ serviceWorkers: 'block' });

  test.beforeEach(async ({ page }) => {
    const authHelper = new AuthHelper(page);
    await page.emulateMedia({ reducedMotion: 'reduce' });

    // Auth: Mock authenticated session (skip OAuth)
    await authHelper.mockAuthenticatedSession(USER_FIXTURES.user);

    // Mock: BGG API (external)
    await page.route(`${API_BASE}/api/v1/bgg/games/${MOCK_GAME.bggId}`, async route => {
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(MOCK_BGG_DETAILS),
      });
    });

    // Mock: Games endpoints (for test isolation)
    await page.route(`${API_BASE}/api/v1/games/${MOCK_GAME.id}`, async route => {
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(MOCK_GAME),
      });
    });

    // Mock: Game PDFs (Rules tab)
    await page.route(`${API_BASE}/api/v1/games/${MOCK_GAME.id}/pdfs`, async route => {
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify([MOCK_PDF]),
      });
    });

    // Mock: Game Rules (for Rules tab)
    await page.route(`${API_BASE}/api/v1/games/${MOCK_GAME.id}/rules`, async route => {
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify([]),
      });
    });

    // Mock: PDF Download
    await page.route(`${API_BASE}/api/v1/pdfs/${MOCK_PDF.id}/download`, async route => {
      // Minimal valid PDF
      const pdfContent =
        '%PDF-1.4\n1 0 obj\n<<\n/Type /Catalog\n/Pages 2 0 R\n>>\nendobj\nxref\n0 2\ntrailer\n<<\n/Size 2\n/Root 1 0 R\n>>\nstartxref\n50\n%%EOF';
      await route.fulfill({
        status: 200,
        contentType: 'application/pdf',
        body: pdfContent,
      });
    });
  });

  test('should access rulebook PDF from Rules tab', async ({ page }) => {
    await test.step('Navigate to game detail page', async () => {
      await page.goto(`/games/${MOCK_GAME.id}`);
      await expect(page).toHaveURL(new RegExp(`/games/${MOCK_GAME.id}`));

      // Verify game loaded
      await expect(page.locator(`text=${MOCK_GAME.title}`).first()).toBeVisible({ timeout: 10000 });
    });

    await test.step('Navigate to Rules tab', async () => {
      // Click Rules tab
      const rulesTab = page.getByRole('tab', { name: /rules/i });
      await rulesTab.click();

      // Wait for tab content
      const waitHelper = new WaitHelper(page);
      await waitHelper.waitForNetworkIdle(3000);
    });

    await test.step('Verify rulebook PDF is listed', async () => {
      // Check PDF appears in Rules tab
      await expect(page.locator(`text=${MOCK_PDF.fileName}`)).toBeVisible({ timeout: 5000 });
      await expect(page.locator('text=12 pages')).toBeVisible();
    });

    await test.step('View PDF rulebook', async () => {
      // Find and click View PDF button
      const viewButton = page.getByRole('button', { name: /view pdf|visualizza|view/i }).first();
      await viewButton.click();

      // Wait for PDF viewer modal
      const waitHelper = new WaitHelper(page);
      await waitHelper.waitForDOMStable('body', 3000);

      // Verify PDF viewer opened
      await expect(page.locator(`text=${MOCK_PDF.fileName}`).last()).toBeVisible({ timeout: 5000 });
    });

    console.log('✅ Journey 1 (Regolamento): Rulebook PDF access successful');
  });

  test('should ask setup question via AI chat', async ({ page }) => {
    const backend = new FakeGameChatBackend();
    await backend.install(page);
    const question = 'How do I set up the game for the first time?';

    await test.step('Navigate to the chat of the game', async () => {
      // One chat per game (#5367): it is already scoped to the game, there is nothing to select.
      await page.goto(`/library/${MOCK_GAME.id}/agent`);
      await expect(page.getByRole('heading', { level: 1, name: MOCK_GAME.title })).toBeVisible({
        timeout: 30000,
      });
    });

    await test.step('Ask setup question and wait for the answer', async () => {
      await askTheChat(page, question);
    });

    await test.step('Verify the answer, where it comes from, and what the page asked', async () => {
      // One answer: the one the server saved took the place of the one being written.
      const answer = page.getByRole('article', { name: 'Risposta' });
      await expect(answer).toHaveCount(1);
      await expect(
        answer.getByRole('button', { name: `${MOCK_PDF.fileName} · p. ${ANSWER_PAGE}` })
      ).toBeVisible();

      // The first question creates the thread of the game, and asks the stream in it.
      expect(backend.bodiesOf('POST', '/api/v1/chat-threads')).toEqual([
        expect.objectContaining({ gameId: MOCK_GAME.id }),
      ]);
      expect(backend.bodiesOf('POST', '/api/v1/agents/qa/stream')).toEqual([
        expect.objectContaining({ gameId: MOCK_GAME.id, query: question, chatId: THREAD_ID }),
      ]);
    });

    console.log('✅ Journey 1 (AI Chat): Setup question answered successfully');
  });

  test('should complete full pre-game workflow (chat → rules)', async ({ page }) => {
    await new FakeGameChatBackend().install(page);

    await test.step('Access the page of the game', async () => {
      // A game in the library has its page at /library/{id} (#5315).
      await page.goto(`/library/${MOCK_GAME.id}`);
      await expect(page.getByRole('heading', { level: 1, name: MOCK_GAME.title })).toBeVisible({
        timeout: 30000,
      });
    });

    await test.step('Access AI chat from game context', async () => {
      await page.getByRole('button', { name: 'Chiedi alle regole' }).click();
      await expect(page).toHaveURL(new RegExp(`/library/${MOCK_GAME.id}/agent$`));
    });

    await test.step('Ask quick setup question', async () => {
      await askTheChat(page, 'What components do I need to set up?');
    });

    await test.step('Return to game and find the rulebook', async () => {
      await page.getByRole('link', { name: `Torna a ${MOCK_GAME.title}` }).click();
      await expect(page).toHaveURL(new RegExp(`/library/${MOCK_GAME.id}$`));
      await expect(page.getByText(MOCK_PDF.fileName)).toBeVisible();
    });

    await test.step('Verify complete pre-game assistance accessed', async () => {
      // User has completed the pre-game journey:
      // ✅ Asked AI for setup guidance
      // ✅ Found the rulebook PDF for reference
      // ✅ (Checklist placeholder - future feature)

      console.log('✅ Journey 1 (Complete): Pre-game workflow finished successfully');
      console.log('   - AI Chat: Setup question answered');
      console.log('   - Rules: Rulebook PDF accessible');
      console.log('   - Checklist: Placeholder (future feature)');
    });
  });

  test.describe('Checklist Feature (Placeholder)', () => {
    test.skip('should complete setup checklist (NOT IMPLEMENTED)', async ({ page }) => {
      // This test is a placeholder for future checklist feature
      // When implemented, it should:
      // 1. Display setup checklist items
      // 2. Allow marking items as completed
      // 3. Track progress (X/Y items complete)
      // 4. Save checklist state

      console.log('⚠️  Checklist feature not yet implemented - skipping test');
    });
  });
});
