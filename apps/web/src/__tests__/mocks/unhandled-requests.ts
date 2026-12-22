/**
 * #5548: a request that no MSW handler takes does not leave the test process.
 *
 * `vitest.setup.tsx` passes `refuseUnhandledRequest` to `server.listen`, and calls `failOnUnhandledRequests` when
 * each test has finished (`onTestFinished`, after every `afterEach` hook) and from its `afterAll`. A refused request
 * fails as on a closed port, so the code under test sees what CI used to see; and the test that made it fails, even
 * when that code swallows the error (`fetchUserGamebooks().catch(() => [])` in `useLibraryGameDetail`, which is why
 * `onUnhandledRequest: 'error'` would not be enough).
 *
 * The gate is the `onUnhandledRequest` callback, not a `server.events` listener: a test that calls
 * `server.events.removeAllListeners()` would remove it.
 */
import { HttpResponse } from 'msw';
import { expect } from 'vitest';

export interface UnhandledRequest {
  readonly method: string;
  readonly url: string;
  /** The test running when MSW refused the request. */
  readonly test: string;
}

const refused: UnhandledRequest[] = [];

function currentTest(): string {
  return expect.getState().currentTestName ?? '(outside a test)';
}

/**
 * The `onUnhandledRequest` callback. In MSW 2.15 `print.error()` only prints and lets the request go out, so the
 * request is refused here: a `Response.error()` thrown from the callback ends it as a network error (a rejected
 * `fetch`, an `error` event on an `XMLHttpRequest`).
 */
export function refuseUnhandledRequest(request: Request): never {
  refused.push({ method: request.method, url: request.url, test: currentTest() });
  throw HttpResponse.error();
}

/** The requests refused since the last call, which are then forgotten. */
export function takeUnhandledRequests(): UnhandledRequest[] {
  return refused.splice(0);
}

/** Throws if a request was refused since the last call: the hook that calls it fails, once. */
export function failOnUnhandledRequests(): void {
  const requests = takeUnhandledRequests();
  if (requests.length === 0) return;

  const lines = requests.map(r => `  ${r.method} ${r.url}  (in «${r.test}»)`).join('\n');
  throw new Error(
    `MSW refused requests that no handler takes (#5548):\n${lines}\n` +
      'Add a handler for them (`server.use(http.get(...))`) or mock the module that makes them.'
  );
}
