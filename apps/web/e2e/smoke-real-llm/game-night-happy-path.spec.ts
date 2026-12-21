/**
 * Smoke E2E — happy path real LLM (weekly free-tier variant), on the chat of the game (#5367).
 *
 * Coverage:
 *   - the question gets an answer from the real LLM, in the chat of the game (`/library/{id}/agent`);
 *   - the answer says where in the manual it comes from: a reference «<PDF> · p. N», and a tap opens
 *     that page, rendered from the PDF;
 *   - question and answer are saved by the server: after a reload the conversation reopens with them.
 *
 * Auth model: smoke-aaron (free user) seedato via SQL fixture su snapshot DB.
 * Stack: `make dev-from-snapshot` (Catan + rulebook indicizzati).
 * LLM: free-tier OpenRouter con fallback chain (Llama 3.3 70b → DeepSeek → Gemini Flash).
 *
 * Free tier mitigations (Crispin/Nygard):
 *   - retries: 3
 *   - timeout: 180s (free LLM può raggiungere 60s/risposta)
 *   - tag @flaky-by-design (legitimate flake da rate-limit free tier)
 *
 * Spec: docs/superpowers/specs/2026-05-10-e2e-smoke-game-night-integration-design.md §4.2
 */
import { test, expect } from '@playwright/test';

import { smokeLogin, applySessionToPage } from '../smoke-real-backend/_helpers/auth';

const SEED_GAME_ID = process.env.SMOKE_GAME_ID ?? '3d54901d-fe9d-4d00-a7ae-e9865bb764f7';
const QUESTION = 'quanti giocatori servono per giocare a Catan?';

test.describe.configure({ retries: 3 });

test.describe('SMOKE-REAL-LLM — game-night happy path (free tier)', () => {
  test('@flaky-by-design end-to-end serata di gioco flow with real LLM', async ({
    page,
    request,
  }) => {
    test.setTimeout(180_000);

    const { cookieHeader } = await smokeLogin(request);
    await applySessionToPage(page, cookieHeader);

    await page.goto(`/library/${SEED_GAME_ID}/agent?new=1`, { waitUntil: 'domcontentloaded' });
    const input = page.getByPlaceholder('Chiedi una regola…');
    await expect(input).toBeVisible({ timeout: 30_000 });

    await input.fill(QUESTION);
    await page.getByRole('button', { name: 'Invia la domanda' }).click();

    const answer = page.getByRole('article', { name: 'Risposta' }).last();
    await expect(answer).toBeVisible({ timeout: 120_000 });
    // The answer is complete when «Ferma la risposta» goes back to «Invia la domanda».
    await expect(page.getByRole('button', { name: 'Ferma la risposta' })).toHaveCount(0, {
      timeout: 120_000,
    });

    // The references come with the complete answer: the name of the PDF and the page (K8).
    const reference = answer.getByRole('button', { name: /· p\. \d+$/ }).first();
    await expect(reference).toBeVisible({ timeout: 10_000 });

    await reference.click();
    const manualPage = page.getByRole('img', { name: /^Pagina \d+ di «.+», resa dal PDF$/ });
    await expect(manualPage).toBeVisible({ timeout: 30_000 });

    await page.getByRole('button', { name: 'Chiudi la pagina' }).click();
    await expect(manualPage).toBeHidden();

    // Question and answer are the server's: reopening the chat shows the conversation again.
    await page.goto(`/library/${SEED_GAME_ID}/agent`, { waitUntil: 'domcontentloaded' });
    const savedQuestion = page
      .getByRole('article', { name: 'Domanda' })
      .filter({ hasText: QUESTION });
    await expect(savedQuestion).toBeVisible({ timeout: 30_000 });
    await expect(page.getByRole('article', { name: 'Risposta' }).first()).toBeVisible();
  });
});
