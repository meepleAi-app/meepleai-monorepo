/**
 * Accessibility tests — la chat del gioco e «Le tue conversazioni» (#5367, tappa 3 di #5297, compito D16).
 *
 * Una scansione axe WCAG 2.1 AA per ogni stato che la tappa ha disegnato (mockup approvato
 * `admin-mockups/design_files/page-game-chat.html`), contro il finto backend del percorso sul telefono
 * (`FakeGameChatBackend`, `_helpers/fakeGameChatBackend.ts`):
 *   - la chat con una risposta e i suoi riferimenti, in chiaro e in scuro;
 *   - la pagina del manuale aperta accanto alla risposta (riquadro non modale, da 1024 px), in chiaro e in scuro;
 *   - «Le tue conversazioni» con due conversazioni, in chiaro e in scuro;
 *   - la conversazione nuova con le domande suggerite;
 *   - le regole non pronte: in preparazione e da caricare;
 *   - la quota esaurita;
 *   - «Le tue conversazioni» vuota;
 *   - le finestre «Rinomina la conversazione» e «Cancellare «…»?», aperte dal menu della testata;
 *   - a 390×844, la resa del telefono, che il progetto desktop-chrome altrimenti non vede: la pagina del manuale a tutto
 *     schermo (un `Dialog` sotto i 1024 px, C14) e i fogli di rinomina e cancellazione, che salgono dal basso (C2), in
 *     chiaro e in scuro.
 *
 * Un fallimento axe è una regressione vera del componente: si corregge lì, non qui. Nessuna esclusione, nessun test
 * saltato per farlo passare.
 *
 * Il tema: `localStorage.theme` si scrive prima della navigazione, così la pagina nasce già nel tema giusto; `defaultTheme`
 * è "light" con `enableSystem`, e il solo `colorScheme` del browser non lo cambierebbe. Axe parte quando `<html>` ha
 * `data-theme` del tema voluto, mai su una pagina a metà fra i due (D-14, `session-summary.spec.ts`).
 *
 * Il finto backend ha le trappole di ogni spec con un backend finto (testata di `fakeGameChatBackend.ts`): il service
 * worker si blocca (`serviceWorkers: 'block'`), e il controllo che ogni richiesta abbia avuto una risposta sta nello
 * smontaggio del fixture, non in un `afterEach`.
 *
 * Gira con `pnpm test:a11y:e2e` (progetto `desktop-chrome`, `scripts/run-a11y-e2e.mjs`).
 */
import AxeBuilder from '@axe-core/playwright';
import { test as base, expect, type Page } from '@playwright/test';

import {
  FAKE_ANSWER,
  FAKE_CATALOG_GAME,
  FAKE_FOLLOW_UPS,
  FakeGameChatBackend,
  type FakeGameChatOptions,
} from '../_helpers/fakeGameChatBackend';

const WCAG_TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'];

/** La misura del telefono (progetto `mobile-chrome`, e il disegno della tappa). */
const PHONE = { width: 390, height: 844 } as const;

const THEMES = ['light', 'dark'] as const;

type Theme = (typeof THEMES)[number];

const CATALOG = FAKE_CATALOG_GAME;
const QUESTION = 'Quante carte si pescano a inizio turno?';
const OTHER_QUESTION = 'Si può giocare in due?';

/**
 * `chatBackend(...)` costruisce e installa il finto di un test. Il controllo finale sta nello smontaggio del fixture: la
 * pagina è ancora aperta e può chiedere ancora, e il controllo aspetta che smetta prima di leggere le richieste.
 */
const test = base.extend<{
  chatBackend: (options?: FakeGameChatOptions) => Promise<FakeGameChatBackend>;
}>({
  chatBackend: async ({ page }, use) => {
    const created: FakeGameChatBackend[] = [];
    await use(async options => {
      const backend = new FakeGameChatBackend(page, options);
      await backend.install();
      created.push(backend);
      return backend;
    });
    for (const backend of created) {
      expect(await backend.settled(), 'the page stops asking the fake backend').toBe(true);
      backend.assertEveryRequestServed();
    }
  },
});

test.use({ serviceWorkers: 'block' });

/** Il tema della pagina, scritto prima della navigazione: le pagine che si aprono dopo nascono già in quel tema. */
async function useTheme(page: Page, theme: Theme): Promise<void> {
  await page.addInitScript(value => {
    try {
      window.localStorage.setItem('theme', value);
    } catch {
      // Storage not available: the page keeps its default theme, and the check below says so.
    }
  }, theme);
}

/** Il campo della domanda. */
function questionField(page: Page) {
  return page.getByRole('textbox', { name: 'La tua domanda' });
}

/** Scrive `question` nel campo e la invia. */
async function ask(page: Page, question: string): Promise<void> {
  const field = questionField(page);
  await expect(field).toBeEnabled();
  await field.fill(question);
  await page.getByRole('button', { name: 'Invia la domanda' }).click();
}

/** Il riferimento al manuale sotto la risposta: «Regolamento (IT) · p. 2». */
function manualReference(page: Page) {
  return page.getByRole('button', {
    name: `${CATALOG.rulebook.fileName} · p. ${CATALOG.rulebook.page}`,
  });
}

/** Le domande di «Puoi anche chiedere», sotto l'ultima risposta. */
function followUps(page: Page) {
  return page.getByRole('group', { name: 'Puoi anche chiedere' }).getByRole('button');
}

/** Fa la domanda e aspetta la risposta intera, col suo riferimento e il seguito, che arriva per ultimo, a stream chiuso. */
async function askAndWait(page: Page, question: string): Promise<void> {
  await ask(page, question);
  await expect(page.getByRole('article', { name: 'Domanda' }).last()).toHaveText(question);
  await expect(page.getByRole('article', { name: 'Risposta' }).last()).toContainText(FAKE_ANSWER);
  await expect(page.getByRole('button', { name: 'Ferma la risposta' })).toHaveCount(0);
  await expect(followUps(page)).toHaveCount(FAKE_FOLLOW_UPS.length);
}

/** La pagina del manuale aperta dal riferimento, resa dal PDF e senza più «Apro la pagina…». */
async function expectManualPageRendered(page: Page): Promise<void> {
  await expect(
    page.getByRole('img', {
      name: `Pagina ${CATALOG.rulebook.page} di «${CATALOG.rulebook.fileName}», resa dal PDF`,
    })
  ).toBeVisible();
  await expect(page.locator('[aria-busy="true"]')).toHaveCount(0);
}

/** Il menu «⋯» della testata della chat, aperto. */
async function openThreadMenu(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Menu della conversazione' }).click();
}

/**
 * Axe sulla pagina com'è ora, nel `theme` che deve avere. Prima aspetta che `<html>` abbia `data-theme` di quel tema, e
 * che nessun elemento sia ancora occupato (`aria-busy`) né un menu stia ancora uscendo: una pagina che si carica o si apre
 * non è lo stato da misurare, e un menu Radix chiuso resta nel DOM per la dissolvenza, con le voci a metà opacità (axe
 * ci misurerebbe un contrasto che nessuno vede).
 */
async function expectNoViolations(page: Page, theme: Theme, label: string): Promise<void> {
  await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
  await expect(page.locator('[aria-busy="true"]')).toHaveCount(0);
  await expect(page.locator('[role="menu"][data-state="closed"]')).toHaveCount(0);

  const results = await new AxeBuilder({ page })
    .withTags(WCAG_TAGS)
    .exclude('#webpack-dev-server-client-overlay')
    .analyze();

  if (results.violations.length > 0) {
    const summary = results.violations
      .map(v => `[${v.impact}] ${v.id}: ${v.help} (${v.nodes.length} nodes)`)
      .join('\n');
    console.log(`axe violations (${label}, ${theme}):\n${summary}`);
  }
  expect(results.violations).toEqual([]);
}

/**
 * Le due finestre della conversazione, una dopo l'altra, dal menu della testata: «Rinomina la conversazione» e «Cancellare
 * «…»?». Ognuna si apre, si misura, si chiude con «Annulla» (niente si salva né si cancella: il finto non ha quelle
 * rotte, e `assertEveryRequestServed` fallirebbe se la pagina le chiedesse). Su telefono sono fogli dal basso, da `lg`
 * finestre al centro: lo stesso DOM, cambia la misura della pagina.
 */
async function expectConversationDialogsClean(page: Page, theme: Theme): Promise<void> {
  await askAndWait(page, QUESTION);

  await openThreadMenu(page);
  await page.getByRole('menuitem', { name: 'Rinomina' }).click();
  const rename = page.getByRole('dialog', { name: 'Rinomina la conversazione' });
  await expect(rename).toBeVisible();
  await expectNoViolations(page, theme, 'finestra di rinomina');
  await rename.getByRole('button', { name: 'Annulla' }).click();
  await expect(rename).toHaveCount(0);

  await openThreadMenu(page);
  await page.getByRole('menuitem', { name: 'Cancella' }).click();
  const remove = page.getByRole('dialog', { name: `Cancellare «${QUESTION}»?` });
  await expect(remove).toBeVisible();
  await expectNoViolations(page, theme, 'finestra di cancellazione');
  await remove.getByRole('button', { name: 'Annulla' }).click();
  await expect(remove).toHaveCount(0);
}

test.describe('La chat del gioco — accessibility @a11y', () => {
  for (const theme of THEMES) {
    test(`chat con risposta e riferimenti, ${theme}: nessuna violazione AA`, async ({
      page,
      chatBackend,
    }) => {
      await chatBackend();
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);
      await askAndWait(page, QUESTION);
      await expect(manualReference(page)).toBeVisible();

      await expectNoViolations(page, theme, 'chat con risposta e riferimenti');
    });

    test(`pagina del manuale aperta accanto alla risposta, ${theme}`, async ({
      page,
      chatBackend,
    }) => {
      await chatBackend();
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);
      await askAndWait(page, QUESTION);

      await manualReference(page).click();
      // Da 1024 px la pagina sta in un riquadro accanto alla risposta, non in una finestra.
      await expect(
        page.getByRole('complementary', { name: CATALOG.rulebook.fileName })
      ).toBeVisible();
      await expectManualPageRendered(page);

      await expectNoViolations(page, theme, 'pagina del manuale accanto');
    });

    test(`«Le tue conversazioni» piena, ${theme}`, async ({ page, chatBackend }) => {
      await chatBackend();
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);
      await askAndWait(page, QUESTION);
      // Una seconda conversazione, nello stesso gioco: «Nuova conversazione» apre un thread pulito.
      await openThreadMenu(page);
      await page.getByRole('menuitem', { name: 'Nuova conversazione' }).click();
      await askAndWait(page, OTHER_QUESTION);

      await page.goto('/chat');
      await expect(
        page.getByRole('heading', { level: 1, name: 'Le tue conversazioni' })
      ).toBeVisible();
      await expect(page.getByRole('heading', { level: 2, name: 'Oggi' })).toBeVisible();
      await expect(page.getByRole('link').filter({ hasText: `${CATALOG.title} ·` })).toHaveCount(2);

      await expectNoViolations(page, theme, '«Le tue conversazioni» piena');
    });
  }

  test('conversazione nuova con le domande suggerite', async ({ page, chatBackend }) => {
    await chatBackend();
    await useTheme(page, 'light');
    await page.goto(`/library/${CATALOG.id}/agent`);
    await expect(
      page.getByRole('heading', { name: `Cosa vuoi sapere su ${CATALOG.title}?` })
    ).toBeVisible();
    await expect(
      page.getByRole('group', { name: 'Prova a chiedere' }).getByRole('button').first()
    ).toBeVisible();

    await expectNoViolations(page, 'light', 'conversazione nuova');
  });

  test('regole non pronte (in lavorazione e da caricare)', async ({ page, chatBackend }) => {
    await useTheme(page, 'light');

    // In lavorazione: il PDF c'è e si sta leggendo. Lo stato si rilegge da solo, finché non è pronto.
    await chatBackend({ rules: 'processing' });
    await page.goto(`/library/${CATALOG.id}/agent`);
    await expect(
      page.getByRole('heading', { name: 'Le regole sono in preparazione' })
    ).toBeVisible();
    await expect(questionField(page)).toHaveCount(0);
    await expectNoViolations(page, 'light', 'regole in preparazione');

    // Da caricare: nessun PDF. Il finto più recente risponde per primo, e il precedente non riceve più niente.
    await chatBackend({ rules: 'missing' });
    await page.goto(`/library/${CATALOG.id}/agent`);
    await expect(
      page.getByRole('heading', { name: 'Per fare domande servono le regole' })
    ).toBeVisible();
    await expect(questionField(page)).toHaveCount(0);
    await expectNoViolations(page, 'light', 'regole da caricare');
  });

  test('quota esaurita', async ({ page, chatBackend }) => {
    await chatBackend({ stream: 'quota' });
    await useTheme(page, 'light');
    await page.goto(`/library/${CATALOG.id}/agent`);
    await ask(page, QUESTION);
    await expect(page.getByTestId('tier-limit-exceeded')).toContainText(
      'Per oggi le domande sono finite'
    );
    await expect(questionField(page)).toBeDisabled();

    await expectNoViolations(page, 'light', 'quota esaurita');
  });

  test('«Le tue conversazioni» vuota', async ({ page, chatBackend }) => {
    await chatBackend();
    await useTheme(page, 'light');
    await page.goto('/chat');
    await expect(
      page.getByRole('heading', { level: 1, name: 'Le tue conversazioni' })
    ).toBeVisible();
    await expect(
      page.getByRole('heading', { name: 'Nessuna conversazione, per ora' })
    ).toBeVisible();

    await expectNoViolations(page, 'light', '«Le tue conversazioni» vuota');
  });

  test('finestre di rinomina e cancellazione aperte', async ({ page, chatBackend }) => {
    await chatBackend();
    await useTheme(page, 'light');
    await page.goto(`/library/${CATALOG.id}/agent`);

    await expectConversationDialogsClean(page, 'light');
  });

  // A 390×844, la resa del telefono, che il progetto desktop-chrome (1920×1080) altrimenti non vede. La misura si fissa
  // prima di navigare: la pagina nasce già in quella misura, e il visore del manuale non si rimonta passando da un
  // contenitore all'altro.
  for (const theme of THEMES) {
    test(`telefono: pagina del manuale a tutto schermo, ${theme}`, async ({
      page,
      chatBackend,
    }) => {
      await page.setViewportSize(PHONE);
      await chatBackend();
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);
      await askAndWait(page, QUESTION);

      await manualReference(page).click();
      // Sotto 1024 px la pagina è una finestra a tutto schermo (C14), non un riquadro accanto.
      await expect(page.getByRole('dialog', { name: CATALOG.rulebook.fileName })).toBeVisible();
      await expect(page.getByRole('complementary')).toHaveCount(0);
      await expectManualPageRendered(page);

      await expectNoViolations(page, theme, 'telefono, pagina del manuale');
    });

    test(`telefono: fogli di rinomina e cancellazione, ${theme}`, async ({ page, chatBackend }) => {
      await page.setViewportSize(PHONE);
      await chatBackend();
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);

      await expectConversationDialogsClean(page, theme);
    });
  }
});
