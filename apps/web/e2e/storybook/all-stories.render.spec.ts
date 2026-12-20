/**
 * #5413 — every story file of Storybook renders its first story.
 *
 * From 2026-10-28 to 2026-12 no story rendered at all: next 16.4 reads
 * `parentRenderTree` from the layout-router context, and the context mock of
 * `@storybook/nextjs` 10.5.7 did not provide it, so every story died on
 * `Cannot read properties of undefined (reading 'data')`. Nothing saw it,
 * because no CI built Storybook. This sweep is that guard.
 *
 * It reads the built index (`/index.json`), takes the first story of each
 * file, and opens it in a fresh context. The verdict is Storybook's own: a
 * listener installed before any page script hears the preview channel, and
 * the sweep waits for `storyFinished`, which the preview emits after the
 * render, the play function and afterEach, on its error path too. A story
 * fails when Storybook shows its error display, when the channel reports an
 * exception (`storyThrewException`, `storyErrored`,
 * `playFunctionThrewException`, `unhandledErrorsWhilePlaying`,
 * `storyMissing`), when `storyFinished` says `error`, when `#storybook-root`
 * still has no child after the story finished, or when no outcome comes
 * within STORY_TIMEOUT_MS (measured on the Node side: a story can block the
 * page's main thread, and then no in-page wait ever returns).
 *
 * The empty root is a verdict of its own because Storybook does not give one:
 * `storyFinished` says `success` once React's render call returns, even when
 * the whole tree suspended and nothing ever committed. The global decorators
 * always commit something (next-themes puts its `<script>` there), so a root
 * with no child at all means the tree above them never rendered. A story that
 * draws only into a portal, or renders `null` inside the providers, is not
 * caught, and neither is one that draws its error as ordinary UI: the sweep
 * guards that stories run, not what they show.
 *
 * KNOWN_BROKEN lists the stories that are broken for reasons of their own.
 * It can only get shorter, and the test enforces all three directions:
 *   - a story outside the list that fails is a regression;
 *   - a story in the list that renders must leave the list;
 *   - a story in the list that is no longer in the index must leave the list.
 *
 * Run locally: `pnpm test:storybook:snapshots -- e2e/storybook/all-stories.render.spec.ts`
 * (the config builds Storybook and serves it on 6007).
 */

import { expect, test, type Browser } from '@playwright/test';

/** Story id → why it is broken and where that is tracked (#5446). */
const KNOWN_BROKEN: Readonly<Record<string, string>> = {
  'authenticated-sp4-kb-detail--default': '#5446: React #438, use() receives undefined',
  'authenticated-sp4-kb-hub--default': '#5446: nothing commits, empty #storybook-root',
  'authenticated-sp4-toolkit-play--default': '#5446: Session ID is required',
  'pages-landingpage--default': '#5446: React #482, an async component rendered as a client one',
  'public-sp3-shared-games--default': '#5446: React #482, the page is an async server component',
  'pdf-progressmodal--default': "#5446: reading 'customEqualityTesters'",
  'pdf-progresstoast--uploading': "#5446: reading 'customEqualityTesters'",
  'ui-data-display-entitylistview--default': '#5446: React #31, a forwardRef object as a child',
  'ui-data-display-gamecarousel--default': '#5446: React #31, a forwardRef object as a child',
};

const STORY_TIMEOUT_MS = 30_000;
/** After `storyFinished`, how long a root with no child may take to commit one. */
const COMMIT_GRACE_MS = 5_000;
const CONCURRENCY = 4;

interface IndexEntry {
  readonly id: string;
  readonly type: 'story' | 'docs';
  readonly importPath: string;
}

interface Outcome {
  readonly id: string;
  readonly ok: boolean;
  readonly detail: string;
  /**
   * No verdict on the story: no outcome from Storybook when time ran out, or a
   * navigation that failed in the network stack (`page.goto: net::…`).
   */
  readonly stalled?: boolean;
}

/**
 * Runs in the page before any of its scripts (Playwright serialises it: no
 * closure over this module). The preview assigns `__STORYBOOK_ADDONS_CHANNEL__`
 * once while it boots; the setter attaches the listeners at that moment, so no
 * event of the first render can go by unheard.
 */
function listenToStorybook(): void {
  interface Sweep {
    finished: string | null;
    errors: string[];
  }
  interface Channel {
    on(event: string, listener: (payload: unknown) => void): void;
  }
  const sweep: Sweep = { finished: null, errors: [] };
  (window as unknown as { __storybookSweep: Sweep }).__storybookSweep = sweep;
  const describe = (payload: unknown): string => {
    if (Array.isArray(payload)) return payload.map(describe).join('; ');
    if (payload !== null && typeof payload === 'object') {
      const o = payload as { message?: unknown; description?: unknown; title?: unknown };
      return String(o.message ?? o.description ?? o.title ?? JSON.stringify(payload)).split(
        '\n'
      )[0];
    }
    return String(payload);
  };
  let channel: Channel | undefined;
  Object.defineProperty(window, '__STORYBOOK_ADDONS_CHANNEL__', {
    configurable: true,
    get: () => channel,
    set: (value: Channel) => {
      channel = value;
      value.on('storyFinished', payload => {
        sweep.finished = String((payload as { status?: unknown } | null)?.status ?? 'unknown');
      });
      for (const event of [
        'storyErrored',
        'storyThrewException',
        'playFunctionThrewException',
        'unhandledErrorsWhilePlaying',
        'storyMissing',
      ]) {
        value.on(event, payload => sweep.errors.push(`${event}: ${describe(payload)}`));
      }
    },
  });
}

async function renderStory(browser: Browser, baseURL: string, id: string): Promise<Outcome> {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  await context.addInitScript(listenToStorybook);
  const page = await context.newPage();
  const pageErrors: string[] = [];
  page.on('pageerror', error => pageErrors.push(error.message));

  const attempt = (async (): Promise<Outcome> => {
    await page.goto(`${baseURL}/iframe.html?id=${encodeURIComponent(id)}&viewMode=story`);
    await page.waitForFunction(
      () => {
        const sweep = (
          window as unknown as {
            __storybookSweep?: { finished: string | null; errors: string[] };
          }
        ).__storybookSweep;
        return (
          document.body.classList.contains('sb-show-errordisplay') ||
          (sweep !== undefined &&
            (sweep.finished !== null || sweep.errors.some(e => e.startsWith('storyMissing'))))
        );
      },
      undefined,
      { timeout: STORY_TIMEOUT_MS }
    );
    // A lazy chunk may still be on its way: give the root time to commit a child.
    await page
      .waitForFunction(
        () =>
          document.body.classList.contains('sb-show-errordisplay') ||
          document.querySelector('#storybook-root > *') !== null,
        undefined,
        { timeout: COMMIT_GRACE_MS }
      )
      .catch(() => undefined);
    // An effect can still throw right after the story finished.
    await page.waitForTimeout(500);
    const state = await page.evaluate(() => {
      const sweep = (
        window as unknown as { __storybookSweep: { finished: string | null; errors: string[] } }
      ).__storybookSweep;
      return {
        errorDisplay: document.body.classList.contains('sb-show-errordisplay'),
        message: document.querySelector('#error-message')?.textContent?.trim() ?? '',
        finished: sweep.finished,
        errors: [...sweep.errors],
        children: document.querySelectorAll('#storybook-root > *').length,
      };
    });
    if (state.errorDisplay) return { id, ok: false, detail: state.message || 'error display' };
    if (state.errors.length > 0) return { id, ok: false, detail: state.errors[0] };
    if (state.finished === 'error') return { id, ok: false, detail: 'storyFinished: error' };
    if (state.children === 0) {
      return { id, ok: false, detail: 'empty #storybook-root: nothing committed' };
    }
    return { id, ok: true, detail: '' };
  })().catch((error: unknown) => ({
    id,
    ok: false,
    stalled:
      error instanceof Error &&
      (error.name === 'TimeoutError' || error.message.startsWith('page.goto: net::')),
    detail: `${error instanceof Error ? error.message.split('\n')[0] : String(error)}${
      pageErrors.length > 0 ? ` | page error: ${pageErrors[0]}` : ''
    }`,
  }));

  let timer: ReturnType<typeof setTimeout> | undefined;
  const timeout = new Promise<Outcome>(resolve => {
    timer = setTimeout(
      () =>
        resolve({ id, ok: false, stalled: true, detail: `no outcome in ${STORY_TIMEOUT_MS} ms` }),
      STORY_TIMEOUT_MS + 5_000
    );
  });
  const outcome = await Promise.race([attempt, timeout]);
  clearTimeout(timer);
  // A page whose main thread is blocked may never answer `close`: do not wait for it.
  void context.close().catch(() => undefined);
  return outcome;
}

// The sweep has its own retry, for stalls only. The config's CI retries would
// rerun the whole sweep: a story that breaks one time in three would pass as
// flaky, and a real red would cost three sweeps of the step's budget.
test.describe.configure({ retries: 0 });
// Playwright traces every context a test opens, the hand-made ones too: with the
// config's `retain-on-failure`, one broken story would keep the trace of all the
// ~190 navigations. The `[storybook-sweep] FAIL` lines already say which story
// broke and why.
test.use({ trace: 'off' });

test('every story file renders its first story (#5413)', async ({ browser, baseURL, request }) => {
  // Inside the 25 minutes of the CI step, which also builds Storybook (up to 10).
  test.setTimeout(8 * 60_000);
  if (!baseURL) throw new Error('baseURL is required');

  const response = await request.get(`${baseURL}/index.json`);
  expect(response.ok(), 'the built Storybook serves /index.json').toBe(true);
  const index = (await response.json()) as { entries: Record<string, IndexEntry> };

  const firstPerFile = new Map<string, string>();
  for (const entry of Object.values(index.entries)) {
    if (entry.type !== 'story') continue;
    if (!firstPerFile.has(entry.importPath)) firstPerFile.set(entry.importPath, entry.id);
  }
  const ids = [...firstPerFile.values()];
  // An index with no stories would make every assertion below pass for nothing.
  expect(ids.length, 'the index lists story files').toBeGreaterThan(0);

  const allStoryIds = new Set(
    Object.values(index.entries)
      .filter(entry => entry.type === 'story')
      .map(entry => entry.id)
  );

  const outcomes: Outcome[] = [];
  const queue = [...ids];
  await Promise.all(
    Array.from({ length: CONCURRENCY }, async () => {
      for (let id = queue.shift(); id !== undefined; id = queue.shift()) {
        let outcome = await renderStory(browser, baseURL, id);
        // A stall is not a diagnosis: once in eight local sweeps a story that renders in
        // 0.3 s gave no outcome in 30 s, and never again alone; once a navigation failed
        // with net::ERR_NO_BUFFER_SPACE (Windows out of local sockets after many sweeps).
        // One more attempt in a new context tells a stall from a broken story; an error
        // display is not retried. The retry is printed, so a recurring stall stays visible.
        if (outcome.stalled) {
          console.log(`[storybook-sweep] RETRY ${id}: ${outcome.detail}`);
          outcome = await renderStory(browser, baseURL, id);
        }
        outcomes.push(outcome);
      }
    })
  );

  const failed = outcomes.filter(o => !o.ok);
  const regressions = failed.filter(o => !(o.id in KNOWN_BROKEN));
  const healed = outcomes.filter(o => o.ok && o.id in KNOWN_BROKEN).map(o => o.id);
  const stale = Object.keys(KNOWN_BROKEN).filter(id => !allStoryIds.has(id));
  // The sweep opens only the first story of each file: an entry it never opens guards nothing.
  const unsampled = Object.keys(KNOWN_BROKEN).filter(
    id => allStoryIds.has(id) && !ids.includes(id)
  );

  console.log(
    `[storybook-sweep] files=${ids.length} rendered=${outcomes.length - failed.length} ` +
      `failed=${failed.length} known=${Object.keys(KNOWN_BROKEN).length}`
  );
  for (const o of failed) console.log(`[storybook-sweep] FAIL ${o.id}: ${o.detail}`);

  expect(
    regressions.map(o => `${o.id}: ${o.detail}`),
    'stories that do not render and are not in KNOWN_BROKEN'
  ).toEqual([]);
  expect(healed, 'stories in KNOWN_BROKEN that now render: remove them from the list').toEqual([]);
  expect(stale, 'stories in KNOWN_BROKEN that are no longer in the index').toEqual([]);
  expect(unsampled, 'stories in KNOWN_BROKEN that are not the first story of their file').toEqual(
    []
  );
});
