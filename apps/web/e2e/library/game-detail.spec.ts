/**
 * La pagina del gioco della libreria — `/library/[gameId]` (#5315, tappa 2 di #5297).
 *
 * #5315 ha tolto la pagina a schede (`Info · Agente · Toolkit · House Rules · Partite`, due impaginazioni montate
 * insieme e alternate dal CSS) e ha messo al suo posto la pagina del gioco: la fascia con il titolo e i due pulsanti
 * («Gioca adesso», «Chiedi alle regole»), poi le sezioni. Una sola impaginazione a ogni larghezza.
 *
 * Gli indirizzi vecchi restano validi:
 *   `?tab=aiChat` (le notifiche già mandate) → la chat del gioco, `/library/[gameId]/agent`;
 *   `/library/[gameId]/toolbox`              → la pagina del gioco;
 *   un gioco del catalogo non nella libreria → la sua pagina del catalogo, `/games/[id]`.
 * `?play=1` apre il foglio «Chi gioca?» e poi esce dall'indirizzo.
 *
 * Le spec prima di questa (#4106) avevano tre difetti: non autenticavano, puntavano a `/library/games/<id>` (che
 * risponde 404) e usavano un id inventato. Qui si fa login con l'amministratore vero e il gioco si semina col pattern
 * di casa (`seedEntities`); `afterEach` lo rimuove. Senza credenziali la spec si salta (`PREVISTO`).
 *
 * @see docs/for-developers/testing/e2e-entity-seeding.md
 */

import { test, expect, type Page } from '@playwright/test';

import {
  hasRealAdminCredentials,
  loginAsRealAdmin,
  MISSING_CREDENTIALS_REASON,
  REAL_ADMIN_EMAIL,
} from '../_helpers/realAdminAuth';
import { cleanupTestEntities, newTestRunId, seedLibraryGame } from '../_helpers/seedEntities';

/** Un id valido per forma ma assente ovunque: esercita il ramo «non trovato». */
const ABSENT_GAME_ID = '00000000-0000-4000-8000-0000000040ff';

interface SeededGame {
  gameId: string;
  title: string;
  testRunId: string;
}

/**
 * Semina un gioco del catalogo nella libreria di `ownerEmail`.
 *
 * `ownerEmail` è **lookup-or-create**: passando l'admin reale, l'handler riusa quella riga invece di crearne una nuova,
 * e stampa il `TestRunId` solo se l'utente va creato. Per questo `cleanupTestEntities`, che cancella gli utenti
 * filtrando su `TestRunId`, non tocca l'account con cui guidiamo il browser; un altro indirizzo crea un utente usa e
 * getta, che la pulizia toglie.
 */
async function seedGame(page: Page, testId: string, ownerEmail: string): Promise<SeededGame> {
  const testRunId = newTestRunId(testId);
  const title = `E2E Library Detail ${testRunId.slice(-8)}`;
  const seeded = await seedLibraryGame(page, {
    testRunId,
    ownerEmail,
    title,
    minPlayers: 2,
    maxPlayers: 4,
  });
  return { gameId: seeded.gameId, title, testRunId };
}

test.describe('La pagina del gioco della libreria', () => {
  const seededRuns: string[] = [];

  test.beforeEach(async ({ page }) => {
    test.skip(!hasRealAdminCredentials, MISSING_CREDENTIALS_REASON);
    await loginAsRealAdmin(page);
  });

  test.afterEach(async ({ page }) => {
    // Senza questo, ogni esecuzione lascia un SharedGame e una voce di libreria: la pulizia è parte del contratto di
    // `seedEntities`, non un'accortezza.
    for (const testRunId of seededRuns.splice(0)) {
      await cleanupTestEntities(page, { testRunId });
    }
  });

  test('mostra la fascia del gioco: il titolo e i due pulsanti', async ({ page }, testInfo) => {
    const game = await seedGame(page, testInfo.testId, REAL_ADMIN_EMAIL as string);
    seededRuns.push(game.testRunId);

    await page.goto(`/library/${game.gameId}`);

    await expect(page.getByRole('heading', { level: 1, name: game.title })).toBeVisible({
      timeout: 30_000,
    });
    await expect(page.getByRole('button', { name: /Gioca adesso/ })).toBeVisible();
    await expect(page.getByRole('button', { name: /Chiedi alle regole/ })).toBeVisible();
  });

  test('a larghezza di telefono è la stessa pagina, montata una volta sola', async ({
    page,
  }, testInfo) => {
    const game = await seedGame(page, testInfo.testId, REAL_ADMIN_EMAIL as string);
    seededRuns.push(game.testRunId);

    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(`/library/${game.gameId}`);

    await expect(page.getByRole('heading', { level: 1, name: game.title })).toBeVisible({
      timeout: 30_000,
    });
    // `toHaveCount` conta anche gli elementi nascosti: una seconda impaginazione nascosta dal CSS la farebbe salire.
    await expect(
      page.getByRole('button', { name: /Gioca adesso/, includeHidden: true })
    ).toHaveCount(1);
  });

  test('?play=1 apre il foglio «Chi gioca?», poi esce dall’indirizzo', async ({
    page,
  }, testInfo) => {
    const game = await seedGame(page, testInfo.testId, REAL_ADMIN_EMAIL as string);
    seededRuns.push(game.testRunId);

    await page.goto(`/library/${game.gameId}?play=1`);

    const sheet = page.getByRole('dialog', { name: `Chi gioca a ${game.title}?` });
    await expect(sheet).toBeVisible({ timeout: 30_000 });
    await expect(page).toHaveURL(new RegExp(`/library/${game.gameId}$`));
    // Taking `play` out of the address does not remount the page: the sheet is still open after it.
    await expect(sheet).toBeVisible();
  });

  test('?tab=aiChat, il link delle notifiche, porta alla chat del gioco', async ({
    page,
  }, testInfo) => {
    const game = await seedGame(page, testInfo.testId, REAL_ADMIN_EMAIL as string);
    seededRuns.push(game.testRunId);

    await page.goto(`/library/${game.gameId}?tab=aiChat`);

    await expect(page).toHaveURL(new RegExp(`/library/${game.gameId}/agent$`), {
      timeout: 30_000,
    });
    // La testata della chat (#5367): l'`h1` è il titolo del gioco, come nella pagina del gioco.
    await expect(page.getByRole('heading', { level: 1, name: game.title })).toBeVisible();
    await expect(page.getByRole('link', { name: `Torna a ${game.title}` })).toHaveAttribute(
      'href',
      `/library/${game.gameId}`
    );
  });

  test('/toolbox, la vecchia scheda Toolkit, porta alla pagina del gioco', async ({
    page,
  }, testInfo) => {
    const game = await seedGame(page, testInfo.testId, REAL_ADMIN_EMAIL as string);
    seededRuns.push(game.testRunId);

    await page.goto(`/library/${game.gameId}/toolbox`);

    await expect(page).toHaveURL(new RegExp(`/library/${game.gameId}$`), { timeout: 30_000 });
    await expect(page.getByRole('heading', { level: 1, name: game.title })).toBeVisible();
  });

  test('un gioco del catalogo che non è nella libreria porta alla sua pagina del catalogo', async ({
    page,
  }, testInfo) => {
    // Il gioco è nella libreria di un altro utente, non in quella dell'amministratore.
    const other = `e2e-other-${newTestRunId(testInfo.testId).slice(-8)}@meepleai.test`;
    const game = await seedGame(page, testInfo.testId, other);
    seededRuns.push(game.testRunId);

    await page.goto(`/library/${game.gameId}`);

    await expect(page).toHaveURL(new RegExp(`/games/${game.gameId}$`), { timeout: 30_000 });
  });

  test('un id che non c’è dice «non trovato», e riporta alla libreria', async ({ page }) => {
    await page.goto(`/library/${ABSENT_GAME_ID}`);

    await expect(page.getByTestId('not-found-state')).toBeVisible({ timeout: 30_000 });
    await expect(page.getByText('Gioco non trovato')).toBeVisible();
    // Nessun rimbalzo verso `/games/[id]`, che risponderebbe a sua volta 404.
    await expect(page).toHaveURL(new RegExp(`/library/${ABSENT_GAME_ID}$`));

    await page.getByRole('link', { name: /Torna alla libreria/ }).click();
    await expect(page).toHaveURL(/\/library$/, { timeout: 30_000 });
  });
});
