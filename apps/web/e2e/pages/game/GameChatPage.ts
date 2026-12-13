import { type Page, expect } from '@playwright/test';

import { BasePage } from '../base/BasePage';

/**
 * Chat scoped to a GAME — issue #4138.
 *
 * Was `pages/agent/AgentChatPage`, which navigated to `/agents` and
 * `/agents/{agentId}`: both deleted with the user-facing agents section (#4141).
 * There is one system agent now, configured by the admin, so a chat is never
 * addressed to an agent — it is addressed to a game, and the retrieval scope is
 * a parameter of the question.
 *
 * Two surfaces, one per kind of game (#5315):
 * - a catalog game in the library: its chat page (until #5315 the AI chat tab of
 *   the game page, `?tab=aiChat`, which now redirects there):
 *   `/library/{gameId}/agent` → `GameChatTab` →
 *   `components/features/game-chat/ChatInputBar`
 *   which is the component carrying the `message-input` / `send-btn` test ids. The
 *   page opens the chat only when the rules of the game are ready.
 * - a private game (`kind: 'private'`): its page, `/library/private/{id}`, has no
 *   chat page until stage 3 of #5297. «Chiedi alle regole» opens today's chat panel
 *   (`components/chat/panel/ChatSlideOverPanel`), with the rules ready. For a private
 *   id `/library/{id}/agent` leads to the page of the game, where there is no chat.
 */
export class GameChatPage extends BasePage {
  private readonly gameId: string;
  private readonly kind: 'library' | 'private';

  constructor(page: Page, gameId: string, kind: 'library' | 'private' = 'library') {
    super(page);
    this.gameId = gameId;
    this.kind = kind;
  }

  /** The chat panel a private game asks in. */
  private get panel() {
    return this.page.getByTestId('chat-slide-over-panel');
  }

  async goto(): Promise<void> {
    if (this.kind === 'private') {
      await this.page.goto(`/library/private/${this.gameId}`);
      await this.waitForLoad();
      await this.click(this.page.getByRole('button', { name: /Chiedi alle regole/ }));
      await expect(this.panel).toBeVisible({ timeout: 10_000 });
      return;
    }

    await this.page.goto(`/library/${this.gameId}/agent`);
    await this.waitForLoad();

    // If we see "Inizia Conversazione" button, click it
    const startChat = this.page.getByRole('button', { name: /inizia conversazione|start chat/i });
    if (await startChat.isVisible({ timeout: 5_000 })) {
      await startChat.click();
      await this.waitForLoad();
    }
  }

  async sendMessage(message: string): Promise<void> {
    if (this.kind === 'private') {
      await this.fill(this.panel.getByTestId('gamebook-chat-input'), message);
      await this.click(this.panel.getByRole('button', { name: 'Invia messaggio' }));
      return;
    }

    const chatInput = this.page
      .locator('[data-testid="message-input"]')
      .or(this.page.getByPlaceholder(/scrivi un messaggio|write a message/i));

    await this.fill(chatInput, message);

    await this.click(
      this.page
        .locator('[data-testid="send-btn"]')
        .or(this.page.locator('[aria-label="Invia messaggio"]'))
    );
  }

  async waitForAgentResponse(timeout: number = 60_000): Promise<string> {
    // Wait for assistant message to appear
    const responseLocator =
      this.kind === 'private'
        ? this.panel.locator('[data-testid="chat-message-bubble"][data-role="assistant"]').last()
        : this.page.locator('[data-testid="message-assistant"]').last();

    await expect(responseLocator).toBeVisible({ timeout });

    // Wait for streaming to finish
    const streamingMsg = this.page.locator('[data-testid="message-streaming"]');
    try {
      // Wait for streaming indicator to disappear
      await streamingMsg.waitFor({ state: 'detached', timeout });
    } catch {
      // May already be gone
    }

    // Wait for response text to be non-empty
    await expect(responseLocator).not.toBeEmpty({ timeout: 5_000 });

    const responseText = (await responseLocator.textContent()) ?? '';
    return responseText.trim();
  }

  async verifyResponseIsValid(responseText: string): Promise<void> {
    expect(responseText.length).toBeGreaterThan(10);
    expect(responseText).not.toMatch(/error|errore|failed|something went wrong/i);
  }
}
