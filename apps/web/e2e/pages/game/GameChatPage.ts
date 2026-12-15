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
 * One chat per game, the same page for both kinds of game (#5367, stage 3 of #5297):
 * - a catalog game in the library: `/library/{gameId}/agent`;
 * - a private game (`kind: 'private'`): `/library/private/{id}/agent`.
 * Both mount `components/features/game-chat/GameChatPage`, which opens the chat only
 * when the rules of the game are ready, and otherwise says why.
 *
 * `goto()` opens a new conversation (`?new=1`), not the last one of the game: a game
 * with history would show its old answers, and `waitForAgentResponse` would take one
 * of them for the answer still to come.
 *
 * The parts of the chat are found by role and accessible name, as its unit tests
 * find them: the question field by its placeholder, the answers as `article`s named
 * «Risposta».
 */
export class GameChatPage extends BasePage {
  private readonly gameId: string;
  private readonly kind: 'library' | 'private';

  constructor(page: Page, gameId: string, kind: 'library' | 'private' = 'library') {
    super(page);
    this.gameId = gameId;
    this.kind = kind;
  }

  async goto(): Promise<void> {
    const game =
      this.kind === 'private' ? `/library/private/${this.gameId}` : `/library/${this.gameId}`;
    await this.page.goto(`${game}/agent?new=1`);
    await this.waitForLoad();
  }

  async sendMessage(message: string): Promise<void> {
    await this.fill(this.page.getByPlaceholder('Chiedi una regola…'), message);
    await this.click(this.page.getByRole('button', { name: 'Invia la domanda' }));
  }

  /** The answer to the question just sent, complete: the conversation is new (`goto()`), so it is its only answer. */
  async waitForAgentResponse(timeout: number = 60_000): Promise<string> {
    const answer = this.page.getByRole('article', { name: 'Risposta' }).last();
    await expect(answer).toBeVisible({ timeout });

    // While the answer is being written the send button is «Ferma la risposta»: when it goes,
    // the answer is complete.
    await expect(this.page.getByRole('button', { name: 'Ferma la risposta' })).toHaveCount(0, {
      timeout,
    });
    await expect(answer).not.toBeEmpty({ timeout: 5_000 });

    return (await answer.innerText()).trim();
  }

  async verifyResponseIsValid(responseText: string): Promise<void> {
    expect(responseText.length).toBeGreaterThan(10);
    expect(responseText).not.toMatch(/error|errore|failed|something went wrong/i);
  }
}
