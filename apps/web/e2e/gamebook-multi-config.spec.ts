import { test, expect } from '@playwright/test';

/**
 * Gamebook multi-book generalization (2026-05-19) — Phase F4 multi-config E2E.
 *
 * Validates the four canonical seed profiles from `GameBookSeeder`:
 *
 *   - Nanolith        → N>1 narrative books  → BookPicker visible
 *   - Maracaibo       → N=1 narrative book   → BookPicker hidden
 *   - Fighting Fantasy → 1 multi-role book   → Q&A works without picker
 *   - 7th Continent   → 0 books               → companion mode disabled (FM-19)
 *
 * IMPORTANT: This suite requires seeded data + a running stack (api + web +
 * postgres). It is NOT part of CI smoke — tagged `@gamebook-multi-config`
 * and run on demand:
 *
 *   pnpm test:e2e --grep "@gamebook-multi-config"
 *
 * Issue #1390: flag split now matches actual seed coverage —
 *   - `requiresNanolithSeed` is `false` because PR #1389 wired Nanolith into
 *     CatalogSeedLayer via GameBookSeeder.SeedNanolithIfReadyAsync.
 *   - `requiresExpandedSeed` is still `true` because Fighting Fantasy +
 *     Maracaibo + 7th Continent are NOT in the catalog manifest and their
 *     GameBookSeeder paths are not yet invoked by the orchestrator (deferred
 *     follow-up — manifest entries needed before flipping).
 *
 * Spec: docs/for-developers/specs/2026-05-19-gamebook-multi-book-generalization-design.md
 * Plan: docs/superpowers/plans/2026-05-19-gamebook-multi-book-generalization.md §F4
 */

const requiresNanolithSeed = false; // PR #1389 wired SeedNanolithIfReadyAsync into CatalogSeedLayer
const requiresExpandedSeed = true; // flip when Maracaibo + FF + 7th Continent land in manifest

test.describe('Gamebook multi-config @gamebook-multi-config', () => {
  test('BookPicker visible only when N>1 narrative books (Nanolith)', async ({ page }) => {
    test.skip(requiresNanolithSeed, 'requires seeded Nanolith with 4 GameBooks');

    await page.goto('/library/games/nanolith/play');
    await page.getByTestId('photo-translate-cta').click();

    const picker = page.getByRole('radiogroup', { name: 'Seleziona libro' });
    await expect(picker).toBeVisible();
    await expect(page.getByRole('radio', { name: 'Storybook' })).toBeVisible();
    await expect(page.getByRole('radio', { name: 'Encounter Book' })).toBeVisible();
  });

  test('BookPicker hidden when 1 narrative book (Maracaibo)', async ({ page }) => {
    test.skip(
      requiresExpandedSeed,
      'requires seeded Maracaibo with 2 GameBooks (rulebook+story); orchestrator wiring deferred'
    );

    await page.goto('/library/games/maracaibo/play');
    await page.getByTestId('photo-translate-cta').click();

    await expect(page.getByRole('radiogroup', { name: 'Seleziona libro' })).not.toBeVisible();
  });

  test('Case A: Fighting Fantasy all-in-one Q&A works on single multi-role book', async ({
    page,
  }) => {
    test.skip(
      requiresExpandedSeed,
      'requires seeded Fighting Fantasy + manifest entry (FF not yet in catalog manifests)'
    );

    await page.goto('/library/games/fighting-fantasy/play');
    // #5367: the link opens the one chat of the game.
    await page.getByTestId('gamebook-open-chat').click();

    const chatInput = page.getByPlaceholder('Chiedi una regola…');
    await expect(chatInput).toBeVisible();
    await chatInput.fill('come si crea il personaggio?');
    await chatInput.press('Enter');

    const assistantBubble = page.getByRole('article', { name: 'Risposta' }).last();
    await expect(assistantBubble).toBeVisible({ timeout: 30_000 });
    await expect(assistantBubble).toContainText(/.{20,}/);

    // No "Press Start vs Rules" dropdown — single book
    await expect(page.getByText(/Press Start/i)).not.toBeVisible();
  });

  test('Case B: Maracaibo 2-libri — Setup query routes via Tutorial role on Rulebook', async ({
    page,
  }) => {
    test.skip(
      requiresExpandedSeed,
      'requires seeded Maracaibo + role-aware query routing (D7 wiring)'
    );

    await page.goto('/library/games/maracaibo/play');
    await page.getByTestId('gamebook-open-chat').click();

    const chatInput = page.getByPlaceholder('Chiedi una regola…');
    await expect(chatInput).toBeVisible();
    await chatInput.fill('setup per 3 giocatori');
    await chatInput.press('Enter');

    const assistantBubble = page.getByRole('article', { name: 'Risposta' }).last();
    await expect(assistantBubble).toBeVisible({ timeout: 30_000 });
  });

  test('Case C: 7th Continent — companion disabled when no GameBook (FM-19)', async ({ page }) => {
    test.skip(
      requiresExpandedSeed,
      'requires seeded 7th Continent SharedGame WITHOUT a GameBook (manifest only, no GameBookSeeder call)'
    );

    await page.goto('/library/games/7th-continent/play');

    // The chat of the game does not depend on a GameBook (#5367): `gamebook-open-chat` is a link to
    // it, and a link is never disabled, so the chat is not part of the companion mode checked here.
    await expect(page.getByText(/Modalità companion non disponibile/i)).toBeVisible();
  });
});
