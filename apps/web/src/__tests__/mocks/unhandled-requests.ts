/**
 * #5548: a request that no MSW handler takes does not leave the test process.
 *
 * `vitest.setup.tsx` passes `refuseUnhandledRequest` to `server.listen`. Its `beforeEach` calls `startTest`, and
 * registers `finishTest` to run when the test has finished (`onTestFinished`, after every `afterEach` hook); its
 * `afterAll` calls `finishFile`. An HTTP request without a handler (fetch, XMLHttpRequest) fails as on a closed port,
 * so the code under test sees what CI used to see; and the test that made it fails, even when that code swallows the
 * error (`fetchUserGamebooks().catch(() => [])` in `useLibraryGameDetail`, which is why `onUnhandledRequest: 'error'`
 * would not be enough).
 *
 * MSW refuses a request only after going through every handler, hundreds of microtasks after the request started:
 * more than the vitest hooks take from the end of a test to its check. So the check first waits one turn of the event
 * loop, and a request the test did not wait for, or that an `afterEach` hook fired, is charged to that test. A request
 * that starts later, from a timer, is charged to the test running when MSW refuses it, usually a later one (HttpClient's
 * retries end up there). If no test is running then (a `beforeAll` or `afterAll` hook), it is reported as made between
 * tests, after the last one that ran.
 *
 * The attribution assumes that tests run one at a time: a `.concurrent` test would need the refusals charged through
 * the test's own context, not one variable. No test in `apps/web` is concurrent.
 *
 * A WebSocket without a handler is recorded too, so the test fails, but the socket does not fail as on a closed port:
 * the legacy callback receives only a `Request`, and MSW opens the socket to a server that never answers. No code in
 * `apps/web` opens a raw WebSocket: SignalR negotiates over HTTP first, and that request is refused.
 *
 * The gate is the `onUnhandledRequest` callback, not a `server.events` listener: a test that calls
 * `server.events.removeAllListeners()` would remove it.
 */
import { setImmediate as realSetImmediate } from 'node:timers';

import { HttpResponse } from 'msw';
import { expect } from 'vitest';

export interface UnhandledRequest {
  readonly method: string;
  readonly url: string;
  /** The test running when MSW refused the request or, between tests, the last one that ran (null before the first). */
  readonly test: string | null;
  /** True when no test was running: in a `beforeAll` or `afterAll` hook, or after a test's check. */
  readonly betweenTests: boolean;
}

const refused: UnhandledRequest[] = [];

/** The test that the requests refused now are charged to, and the last one that ran. */
let running: string | null = null;
let lastRun: string | null = null;

/** Called by the setup's `beforeEach`: the requests refused from now on are charged to the test that is starting. */
export function startTest(): void {
  running = expect.getState().currentTestName ?? '(unnamed test)';
}

/**
 * The `onUnhandledRequest` callback. In MSW 2.15 `print.error()` only prints and lets the request go out, so the
 * request is refused here: a `Response.error()` thrown from the callback ends it as a network error (a rejected
 * `fetch`, an `error` event on an `XMLHttpRequest`).
 */
export function refuseUnhandledRequest(request: Request): never {
  refused.push({
    method: request.method,
    url: request.url,
    test: running ?? lastRun,
    betweenTests: running === null,
  });
  throw HttpResponse.error();
}

/** The requests refused since the last call, which are then forgotten. */
export function takeUnhandledRequests(): UnhandledRequest[] {
  return refused.splice(0);
}

function where(request: UnhandledRequest): string {
  if (!request.betweenTests) return `in «${request.test}»`;
  return request.test === null ? 'before the first test' : `between tests, after «${request.test}»`;
}

/** Throws if a request was refused since the last call: the hook that calls it fails, once. */
export function failOnUnhandledRequests(): void {
  const requests = takeUnhandledRequests();
  if (requests.length === 0) return;

  const lines = requests.map(r => `  ${r.method} ${r.url}  (${where(r)})`).join('\n');
  throw new Error(
    `MSW refused requests that no handler takes (#5548):\n${lines}\n` +
      'Declare each one: a handler with its method (`server.use(http.post(...))`), or a mock of the module that ' +
      'makes it. A test about the failure answers with `HttpResponse.error()`. A client that retries (HttpClient) ' +
      'repeats a refused request in the tests that follow: start from the first one listed.'
  );
}

/**
 * One turn of the event loop: a lookup MSW has already started ends in microtasks, so its refusal is recorded by
 * then. The timer comes from `node:timers`, which `vi.useFakeTimers()` does not replace.
 */
function settle(): Promise<void> {
  return new Promise(resolve => realSetImmediate(resolve));
}

/** The setup's `onTestFinished`: fails the test on the requests it made, then ends it. */
export async function finishTest(): Promise<void> {
  try {
    await settle();
    failOnUnhandledRequests();
  } finally {
    lastRun = running;
    running = null;
  }
}

/** The setup's `afterAll`: fails the file on the requests refused after its last test's check. */
export async function finishFile(): Promise<void> {
  await settle();
  failOnUnhandledRequests();
}
