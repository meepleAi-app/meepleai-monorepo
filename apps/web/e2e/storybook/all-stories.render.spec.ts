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
 * file, and opens it in a fresh context. A story fails when Storybook shows
 * its error display, when its root stays empty, or when it gives no outcome
 * within STORY_TIMEOUT_MS (measured on the Node side: a story can block the
 * page's main thread, and then no in-page wait ever returns).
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
  'authenticated-sp4-kb-hub--default': '#5446: the page blocks, no outcome in 30 s',
  'authenticated-sp4-toolkit-play--default': '#5446: Session ID is required',
  'pages-landingpage--default': '#5446: React #482, an async component rendered as a client one',
  'public-sp3-shared-games--default': '#5446: React #482, the page is an async server component',
  'pdf-progressmodal--default': "#5446: reading 'customEqualityTesters'",
  'pdf-progresstoast--uploading': "#5446: reading 'customEqualityTesters'",
  'ui-data-display-entitylistview--default': '#5446: React #31, a forwardRef object as a child',
  'ui-data-display-gamecarousel--default': '#5446: React #31, a forwardRef object as a child',
};

const STORY_TIMEOUT_MS = 30_000;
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
   * No verdict on the story: no error display and an empty root when time ran out,
   * or a navigation that failed in the network stack (`page.goto: net::…`).
   */
  readonly stalled?: boolean;
}

async function renderStory(browser: Browser, baseURL: string, id: string): Promise<Outcome> {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  const pageErrors: string[] = [];
  page.on('pageerror', error => pageErrors.push(error.message));

  const attempt = (async (): Promise<Outcome> => {
    await page.goto(`${baseURL}/iframe.html?id=${encodeURIComponent(id)}&viewMode=story`);
    await page.waitForFunction(
      () =>
        document.body.classList.contains('sb-show-errordisplay') ||
        document.querySelector('#storybook-root > *') !== null,
      undefined,
      { timeout: STORY_TIMEOUT_MS }
    );
    // An effect or a lazy chunk can still throw right after the first paint.
    await page.waitForTimeout(500);
    const state = await page.evaluate(() => ({
      error: document.body.classList.contains('sb-show-errordisplay'),
      message: document.querySelector('#error-message')?.textContent?.trim() ?? '',
      children: document.querySelectorAll('#storybook-root > *').length,
    }));
    if (state.error) return { id, ok: false, detail: state.message || 'error display' };
    if (state.children === 0) return { id, ok: false, detail: 'empty #storybook-root' };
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

test('every story file renders its first story (#5413)', async ({ browser, baseURL, request }) => {
  test.setTimeout(30 * 60_000);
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
