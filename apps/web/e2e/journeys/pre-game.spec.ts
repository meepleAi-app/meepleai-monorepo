/**
 * Journey 1: Pre-Game Assistance E2E Tests
 *
 * Tests the complete pre-game workflow for users preparing to play:
 * 1. AI Chat - Ask setup questions
 * 2. Checklist - Mark setup items completed (future feature)
 * 3. Regolamento (Rules) - View/access rulebook PDF
 *
 * The chat of the game (#5367) runs on the fake backend of the chat, held in memory (`FakeGameChatBackend`, in
 * `_helpers/fakeGameChatBackend.ts`, the one of `flows/library-to-rules-question.spec.ts`): the game page and its chat
 * read the game from the library, the state of its rules and its conversations; the first question creates the thread,
 * the stream answers, and the chat reads the saved exchange again when the stream closes, as the server saves it (D1).
 * The answer of a real model is the subject of `smoke-real-llm/game-night-happy-path.spec.ts`.
 *
 * Related Issue: #2843 - E2E User Journey Tests
 * Epic: #2823
 */

import {
  FAKE_ANSWER,
  FAKE_CATALOG_GAME,
  FakeGameChatBackend,
  fakeThreadId,
} from '../_helpers/fakeGameChatBackend';
import { expect, test, type Page } from '../fixtures';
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

/** The game of the chat tests: a catalog game of the fake backend, in the library, with its rules ready. */
const CHAT_GAME = FAKE_CATALOG_GAME;

/** Asks `question` in the chat of the game and waits for the whole answer, once the stream has closed. */
async function askTheChat(page: Page, question: string): Promise<void> {
  const messageInput = page.getByPlaceholder('Chiedi una regola…');
  await expect(messageInput).toBeEnabled({ timeout: 10000 });
  await messageInput.fill(question);
  await page.getByRole('button', { name: 'Invia la domanda' }).click();

  await expect(page.getByRole('article', { name: 'Domanda' })).toContainText(question);
  await expect(page.getByRole('article', { name: 'Risposta' })).toContainText(FAKE_ANSWER, {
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
    const backend = new FakeGameChatBackend(page);
    await backend.install();
    const question = 'How do I set up the game for the first time?';

    await test.step('Navigate to the chat of the game', async () => {
      // One chat per game (#5367): it is already scoped to the game, there is nothing to select.
      await page.goto(`/library/${CHAT_GAME.id}/agent`);
      await expect(page.getByRole('heading', { level: 1, name: CHAT_GAME.title })).toBeVisible({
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
        answer.getByRole('button', {
          name: `${CHAT_GAME.rulebook.fileName} · p. ${CHAT_GAME.rulebook.page}`,
        })
      ).toBeVisible();

      // The first question creates the thread of the game, and asks the stream in it.
      expect(backend.requests('POST', /^\/api\/v1\/chat-threads$/).map(r => r.body)).toEqual([
        expect.objectContaining({ gameId: CHAT_GAME.id }),
      ]);
      expect(backend.requests('POST', /^\/api\/v1\/agents\/qa\/stream$/).map(r => r.body)).toEqual([
        expect.objectContaining({ gameId: CHAT_GAME.id, query: question, chatId: fakeThreadId(0) }),
      ]);
    });

    console.log('✅ Journey 1 (AI Chat): Setup question answered successfully');
  });

  test('should complete full pre-game workflow (chat → rules)', async ({ page }) => {
    await new FakeGameChatBackend(page).install();

    await test.step('Access the page of the game', async () => {
      // A game in the library has its page at /library/{id} (#5315).
      await page.goto(`/library/${CHAT_GAME.id}`);
      await expect(page.getByRole('heading', { level: 1, name: CHAT_GAME.title })).toBeVisible({
        timeout: 30000,
      });
    });

    await test.step('Access AI chat from game context', async () => {
      await page.getByRole('button', { name: 'Chiedi alle regole' }).click();
      await expect(page).toHaveURL(new RegExp(`/library/${CHAT_GAME.id}/agent$`));
    });

    await test.step('Ask quick setup question', async () => {
      await askTheChat(page, 'What components do I need to set up?');
    });

    await test.step('Return to game and find the rulebook', async () => {
      await page.getByRole('link', { name: `Torna a ${CHAT_GAME.title}` }).click();
      await expect(page).toHaveURL(new RegExp(`/library/${CHAT_GAME.id}$`));
      await expect(page.getByText(CHAT_GAME.rulebook.fileName)).toBeVisible();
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
