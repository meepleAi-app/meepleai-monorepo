/**
 * Accessibility tests — la chat del gioco e «Le tue conversazioni» (#5367, tappa 3 di #5297, compito D16).
 *
 * Una scansione axe WCAG 2.1 AA per ogni stato che la tappa ha disegnato (mockup approvato
 * `admin-mockups/design_files/page-game-chat.html`), contro il finto backend del percorso sul telefono
 * (`FakeGameChatBackend`, `_helpers/fakeGameChatBackend.ts`), ognuno in chiaro e in scuro:
 *   - a 1280×860, la misura del disegno da desktop:
 *     - la chat con una risposta e i suoi riferimenti;
 *     - la pagina del manuale aperta accanto alla risposta (riquadro non modale, da 1024 px);
 *     - «Le tue conversazioni» con due conversazioni;
 *     - la conversazione nuova con le domande suggerite;
 *     - le regole non pronte: in preparazione e da caricare;
 *     - la quota esaurita;
 *     - «Le tue conversazioni» vuota;
 *     - le finestre «Rinomina la conversazione» e «Cancellare «…»?», aperte dal menu della testata;
 *   - a 390×844, la resa del telefono: la pagina del manuale a tutto schermo (un `Dialog` sotto i 1024 px, C14) e i
 *     fogli di rinomina e cancellazione, che salgono dal basso (C2).
 *
 * Ogni prova fissa la sua misura prima di navigare, come gli altri spec axe (`game-night-create.spec.ts`,
 * `session-live.spec.ts`): così non dipende dal progetto che la esegue, e regge anche sui progetti telefono.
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
 * smontaggio del fixture, non in un `afterEach`. Il fixture e gli aiutanti della chat (`ask`, `askAndWait`, …) li
 * condivide col percorso sul telefono, in `_helpers/gameChatSpecKit.ts`.
 *
 * Gira con `pnpm test:a11y:e2e` (progetto `desktop-chrome`, `scripts/run-a11y-e2e.mjs`).
 */
import AxeBuilder from '@axe-core/playwright';
import { expect, type Page } from '@playwright/test';

import { FAKE_CATALOG_GAME } from '../_helpers/fakeGameChatBackend';
import {
  ask,
  askAndWait,
  chatBackendTest as test,
  OTHER_QUESTION,
  openThreadMenu,
  QUESTION,
  questionField,
} from '../_helpers/gameChatSpecKit';
import { hideNextDevIndicator } from '../_helpers/hideNextDevIndicator';

const WCAG_TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'];

/** La misura del disegno da desktop: da 1024 px la pagina del manuale sta accanto alla risposta. */
const DESKTOP = { width: 1280, height: 860 } as const;

/** La misura del telefono (progetto `mobile-chrome`, e il disegno della tappa). */
const PHONE = { width: 390, height: 844 } as const;

const THEMES = ['light', 'dark'] as const;

type Theme = (typeof THEMES)[number];

const CATALOG = FAKE_CATALOG_GAME;

test.use({ serviceWorkers: 'block' });

// Sotto `next dev` il portale dell'indicatore di sviluppo copre l'angolo in basso a sinistra e intercetta i clic:
// «Annulla» dei fogli di rinomina e cancellazione, sul telefono, andava in timeout. Sotto `next start` (la CI)
// non esiste.
test.beforeEach(async ({ page }) => {
  await hideNextDevIndicator(page);
});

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

/** Il riferimento al manuale sotto la risposta: «Regolamento (IT) · p. 2». */
function manualReference(page: Page) {
  return page.getByRole('button', {
    name: `${CATALOG.rulebook.fileName} · p. ${CATALOG.rulebook.page}`,
  });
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

/**
 * Axe sulla pagina com'è ora, nel `theme` che deve avere. Prima aspetta che `<html>` abbia `data-theme` di quel tema, e
 * che nessun elemento sia ancora occupato (`aria-busy`) né un menu stia ancora uscendo: una pagina che si carica o si apre
 * non è lo stato da misurare, e un menu Radix chiuso resta nel DOM per la dissolvenza, con le voci a metà opacità (axe
 * ci misurerebbe un contrasto che nessuno vede).
 *
 * `disabledRules` spegne una regola per una sola scansione: solo con il perché accanto, e con la prova che la sostituisce
 * (oggi solo `aria-hidden-focus` col menu «Stile» aperto, vedi `expectStyleMenuHighlightClean`).
 */
async function expectNoViolations(
  page: Page,
  theme: Theme,
  label: string,
  disabledRules: readonly string[] = []
): Promise<void> {
  await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
  await expect(page.locator('[aria-busy="true"]')).toHaveCount(0);
  await expect(page.locator('[role="menu"][data-state="closed"]')).toHaveCount(0);

  const builder = new AxeBuilder({ page })
    .withTags(WCAG_TAGS)
    .exclude('#webpack-dev-server-client-overlay');
  if (disabledRules.length > 0) builder.disableRules([...disabledRules]);
  const results = await builder.analyze();

  if (results.violations.length > 0) {
    const summary = results.violations
      .map(v => `[${v.impact}] ${v.id}: ${v.help} (${v.nodes.length} nodes)`)
      .join('\n');
    console.log(`axe violations (${label}, ${theme}):\n${summary}`);
  }
  expect(results.violations).toEqual([]);
}

/**
 * Il menu «Stile» aperto, con una voce evidenziata: prima dal mouse, poi dalle frecce (#5441). Radix dà il fuoco alla voce
 * sotto il puntatore e a quella raggiunta con le frecce, e la voce col fuoco prende `bg-accent`: la descrizione, che ha un
 * colore suo, restava `muted-foreground` sull'accento (1,22:1 nel chiaro, 1,54:1 nello scuro). Axe parte solo quando
 * nessuna animazione o transizione gira più: la dissolvenza del menu e il `transition-colors` della voce, a metà, danno
 * colori che nessuno vede.
 *
 * Il menu di Radix è modale: aperto, mette `aria-hidden` sul resto della pagina e tiene il fuoco dentro di sé. Axe non vede
 * la trappola e segnala `aria-hidden-focus` sui pulsanti della pagina dietro: quella regola tollera il contenuto nascosto
 * solo con una finestra modale aperta (`role="dialog"`), non con un menu. Qui si spegne per queste due scansioni, e la
 * sostituisce la prova di ciò che la regola protegge: col menu aperto, Tab e Maiusc+Tab non portano il fuoco dentro ciò
 * che è nascosto.
 */
async function expectStyleMenuHighlightClean(page: Page, theme: Theme): Promise<void> {
  await askAndWait(page, QUESTION);

  await page.getByRole('button', { name: /^Stile: / }).click();
  const group = page.getByRole('group', { name: 'Stile delle risposte' });
  await expect(group).toBeVisible();
  const items = group.getByRole('menuitemradio');

  await items.nth(1).hover();
  await expect(items.nth(1)).toBeFocused();
  await expectAnimationsSettled(page);
  await expectNoViolations(page, theme, 'menu «Stile», voce sotto il mouse', MODAL_MENU_RULES);

  await page.keyboard.press('ArrowDown');
  await expect(items.nth(2)).toBeFocused();
  await expectAnimationsSettled(page);
  await expectNoViolations(
    page,
    theme,
    'menu «Stile», voce raggiunta con le frecce',
    MODAL_MENU_RULES
  );

  await page.keyboard.press('Tab');
  await expectFocusNotHidden(page);
  await page.keyboard.press('Shift+Tab');
  await expectFocusNotHidden(page);

  await page.keyboard.press('Escape');
  await expect(group).toHaveCount(0);
}

/** Le regole spente con un menu modale aperto, e solo lì: il perché sta in `expectStyleMenuHighlightClean`. */
const MODAL_MENU_RULES = ['aria-hidden-focus'] as const;

/** Il fuoco non sta dentro un contenitore nascosto ai lettori di schermo (`aria-hidden`). */
async function expectFocusNotHidden(page: Page): Promise<void> {
  const where = await page.evaluate(() => {
    const active = document.activeElement;
    if (!active || active === document.body) return 'body';
    return active.closest('[aria-hidden="true"]') ? 'hidden' : 'visible';
  });
  expect(where).not.toBe('hidden');
}

/** Nessuna animazione né transizione CSS in corso: i colori sono quelli finali. */
async function expectAnimationsSettled(page: Page): Promise<void> {
  await page.waitForFunction(() =>
    document.getAnimations().every(animation => animation.playState !== 'running')
  );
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
  // A 1280×860, la misura del disegno da desktop. Si fissa prima di navigare, come quella del telefono qui sotto: senza,
  // la prova prenderebbe la misura del progetto, e su un progetto telefono la pagina del manuale non starebbe accanto.
  for (const theme of THEMES) {
    test(`chat con risposta e riferimenti, ${theme}: nessuna violazione AA`, async ({
      page,
      chatBackend,
    }) => {
      await page.setViewportSize(DESKTOP);
      await chatBackend();
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);
      await askAndWait(page, QUESTION);
      await expect(manualReference(page)).toBeVisible();

      await expectNoViolations(page, theme, 'chat con risposta e riferimenti');
    });

    test(`menu «Stile» con una voce evidenziata, ${theme}: nessuna violazione AA`, async ({
      page,
      chatBackend,
    }) => {
      await page.setViewportSize(DESKTOP);
      await chatBackend();
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);

      await expectStyleMenuHighlightClean(page, theme);
    });

    test(`pagina del manuale aperta accanto alla risposta, ${theme}`, async ({
      page,
      chatBackend,
    }) => {
      await page.setViewportSize(DESKTOP);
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
      await page.setViewportSize(DESKTOP);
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

    test(`conversazione nuova con le domande suggerite, ${theme}`, async ({
      page,
      chatBackend,
    }) => {
      await page.setViewportSize(DESKTOP);
      await chatBackend();
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);
      await expect(
        page.getByRole('heading', { name: `Cosa vuoi sapere su ${CATALOG.title}?` })
      ).toBeVisible();
      await expect(
        page.getByRole('group', { name: 'Prova a chiedere' }).getByRole('button').first()
      ).toBeVisible();

      await expectNoViolations(page, theme, 'conversazione nuova');
    });

    test(`regole non pronte (in lavorazione e da caricare), ${theme}`, async ({
      page,
      chatBackend,
    }) => {
      await page.setViewportSize(DESKTOP);
      await useTheme(page, theme);

      // In lavorazione: il PDF c'è e si sta leggendo. Lo stato si rilegge da solo, finché non è pronto.
      await chatBackend({ rules: 'processing' });
      await page.goto(`/library/${CATALOG.id}/agent`);
      await expect(
        page.getByRole('heading', { name: 'Le regole sono in preparazione' })
      ).toBeVisible();
      await expect(questionField(page)).toHaveCount(0);
      await expectNoViolations(page, theme, 'regole in preparazione');

      // Da caricare: nessun PDF. Il finto più recente risponde per primo, e il precedente non riceve più niente.
      await chatBackend({ rules: 'missing' });
      await page.goto(`/library/${CATALOG.id}/agent`);
      await expect(
        page.getByRole('heading', { name: 'Per fare domande servono le regole' })
      ).toBeVisible();
      await expect(questionField(page)).toHaveCount(0);
      await expectNoViolations(page, theme, 'regole da caricare');
    });

    test(`quota esaurita, ${theme}`, async ({ page, chatBackend }) => {
      await page.setViewportSize(DESKTOP);
      await chatBackend({ stream: 'quota' });
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);
      await ask(page, QUESTION);
      await expect(page.getByTestId('tier-limit-exceeded')).toContainText(
        'Per oggi le domande sono finite'
      );
      await expect(questionField(page)).toBeDisabled();

      await expectNoViolations(page, theme, 'quota esaurita');
    });

    test(`«Le tue conversazioni» vuota, ${theme}`, async ({ page, chatBackend }) => {
      await page.setViewportSize(DESKTOP);
      await chatBackend();
      await useTheme(page, theme);
      await page.goto('/chat');
      await expect(
        page.getByRole('heading', { level: 1, name: 'Le tue conversazioni' })
      ).toBeVisible();
      await expect(
        page.getByRole('heading', { name: 'Nessuna conversazione, per ora' })
      ).toBeVisible();

      await expectNoViolations(page, theme, '«Le tue conversazioni» vuota');
    });

    test(`finestre di rinomina e cancellazione aperte, ${theme}`, async ({ page, chatBackend }) => {
      await page.setViewportSize(DESKTOP);
      await chatBackend();
      await useTheme(page, theme);
      await page.goto(`/library/${CATALOG.id}/agent`);

      await expectConversationDialogsClean(page, theme);
    });
  }

  // A 390×844, la resa del telefono, che un progetto desktop altrimenti non vede. La misura si fissa prima di navigare:
  // la pagina nasce già in quella misura, e il visore del manuale non si rimonta passando da un contenitore all'altro.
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
