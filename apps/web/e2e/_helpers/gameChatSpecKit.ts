/**
 * Il kit comune degli spec che guidano la chat del gioco contro il finto backend (#5367, tappa 3 di #5297): il fixture
 * che lo installa e controlla, e gli aiutanti con cui si fa una domanda. Lo usano il percorso sul telefono
 * (`flows/library-to-rules-question.spec.ts`) e l'axe della chat (`a11y/game-chat.spec.ts`); stanno qui perché un nome
 * accessibile della chat («La tua domanda», «Menu della conversazione», «Puoi anche chiedere») cambia in un posto solo.
 *
 * Il finto (`FakeGameChatBackend`, `fakeGameChatBackend.ts`) non cambia: qui c'è solo ciò che gli spec ci mettono sopra.
 *
 * Lo spec che usa `chatBackendTest` deve ancora dire `test.use({ serviceWorkers: 'block' })`: è un'opzione del contesto,
 * e non si può fissare da un fixture. Senza, il service worker della PWA scavalca le rotte e le sue richieste sfuggono al
 * controllo «nessuna richiesta senza risposta»: per questo il controllo finale (`assertEveryRequestServed`) fallisce
 * se trova un service worker attivo.
 */

import { test as base, expect, type Page } from '@playwright/test';

import {
  FAKE_ANSWER,
  FAKE_FOLLOW_UPS,
  FakeGameChatBackend,
  type FakeGameChatOptions,
} from './fakeGameChatBackend';

export const QUESTION = 'Quante carte si pescano a inizio turno?';
export const OTHER_QUESTION = 'Si può giocare in due?';

/**
 * `chatBackend(...)` costruisce e installa il finto di un test. Il controllo che ogni richiesta abbia avuto una
 * risposta sta nello smontaggio del fixture, che un test saltato non crea: un `afterEach` girerebbe anche sui progetti
 * saltati, e leggerebbe un finto che non c'è.
 */
export const chatBackendTest = base.extend<{
  chatBackend: (options?: FakeGameChatOptions) => Promise<FakeGameChatBackend>;
}>({
  // `page`: smontata dopo questo fixture, quindi la pagina è ancora aperta, e chiede ancora, mentre il controllo aspetta.
  // `settled()` viene prima di `assertEveryRequestServed()`: letta troppo presto, la lista perderebbe una richiesta che
  // arriva dopo, su alcuni giri soltanto.
  chatBackend: async ({ page }, use) => {
    const created: FakeGameChatBackend[] = [];
    await use(async options => {
      const backend = new FakeGameChatBackend(page, options);
      await backend.install();
      created.push(backend);
      return backend;
    });
    for (const backend of created) {
      await expectSettled(backend);
      backend.assertEveryRequestServed();
    }
  },
});

/**
 * Aspetta che la pagina smetta di chiedere al finto. Va prima di un'asserzione su una richiesta che non deve partire,
 * per esempio «aprire la chat non crea thread»: letta subito, una `POST` ancora in volo la lascerebbe verde.
 */
export async function expectSettled(backend: FakeGameChatBackend): Promise<void> {
  expect(await backend.settled(), 'the page stops asking the fake backend').toBe(true);
}

/** Il campo della domanda. */
export function questionField(page: Page) {
  return page.getByRole('textbox', { name: 'La tua domanda' });
}

/** Scrive `question` nel campo e la invia. */
export async function ask(page: Page, question: string): Promise<void> {
  const field = questionField(page);
  await expect(field).toBeEnabled();
  await field.fill(question);
  await page.getByRole('button', { name: 'Invia la domanda' }).click();
}

/** Aspetta la risposta `answer` alla domanda `question`, finita: niente più «Ferma la risposta». */
export async function waitForAnswer(
  page: Page,
  question: string,
  answer = FAKE_ANSWER
): Promise<void> {
  await expect(page.getByRole('article', { name: 'Domanda' }).last()).toHaveText(question);
  await expect(page.getByRole('article', { name: 'Risposta' }).last()).toContainText(answer);
  await expect(page.getByRole('button', { name: 'Ferma la risposta' })).toHaveCount(0);
}

/** Le domande di «Puoi anche chiedere», sotto l'ultima risposta. */
export function followUps(page: Page) {
  return page.getByRole('group', { name: 'Puoi anche chiedere' }).getByRole('button');
}

/** Fa la domanda e aspetta la risposta e il seguito, che arriva per ultimo, a stream chiuso. */
export async function askAndWait(page: Page, question: string): Promise<void> {
  await ask(page, question);
  await waitForAnswer(page, question);
  await expect(followUps(page)).toHaveCount(FAKE_FOLLOW_UPS.length);
}

/** Il menu «⋯» della testata della chat, aperto. */
export async function openThreadMenu(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Menu della conversazione' }).click();
}
