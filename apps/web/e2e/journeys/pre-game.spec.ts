/**
 * Journey 1: Pre-Game Assistance E2E Tests
 *
 * Tests the complete pre-game workflow for users preparing to play:
 * 1. AI Chat - Ask setup questions
 * 2. Checklist - Mark setup items completed (future feature)
 * 3. Regolamento (Rules) - Find the rulebook on the page of the game, in «should complete full pre-game workflow
 *    (chat → rules)». Its page opens from a reference of the chat: `flows/library-to-rules-question.spec.ts`.
 *    The test that opened it from the «Rules» tab of `/games/{id}` is gone (#5404): that tab shows the rule specs
 *    and no longer lists or opens the PDFs, and its mocks were routes on the absolute API host, while the browser
 *    has asked relative paths since February 2026.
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
  // The service worker of the PWA would send the requests past `page.route`. Reduced motion, as the removed
  // `beforeEach` asked with `emulateMedia`.
  test.use({ serviceWorkers: 'block', reducedMotion: 'reduce' });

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
