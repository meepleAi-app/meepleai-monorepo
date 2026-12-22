/**
 * #5548: the gate on requests that no MSW handler takes.
 *
 * `vitest.setup.tsx` starts MSW with `onUnhandledRequest: refuseUnhandledRequest`, and its hooks fail the test that
 * made such a request. Before, the setup said `'bypass'`: the request left the test process, and the test depended on
 * whatever was listening on that port (the API of another stack, a dev server, nothing).
 *
 * These tests pin the contract against a real server on a free port, in both directions: a request without a handler
 * never reaches it, and a request with one gets the double's answer. Most of them take the requests they make
 * themselves, so the setup's check does not fail them; the `it.fails` tests count on that check to fail them.
 *
 * In MSW 2.15 `print.error()`, called from a callback, only prints: the request still goes out
 * (`lib/core/experimental/on-unhandled-frame.mjs`). If an upgrade of MSW changes how a refused request ends, the fetch
 * and XMLHttpRequest tests turn red.
 */
import { createServer, type Server } from 'node:http';
import type { AddressInfo } from 'node:net';

import { render } from '@testing-library/react';
import { http, HttpResponse, passthrough } from 'msw';
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';

import { server } from '../server';
import { failOnUnhandledRequests, takeUnhandledRequests } from '../unhandled-requests';

let network: Server;
let origin = '';
/** Every request that reached the network, as `METHOD path`. */
let hits: string[] = [];

beforeAll(async () => {
  network = createServer((request, response) => {
    hits.push(`${request.method} ${request.url}`);
    response.setHeader('content-type', 'application/json');
    response.end(JSON.stringify({ from: 'the network' }));
  });
  await new Promise<void>(resolve => network.listen(0, '127.0.0.1', resolve));
  origin = `http://127.0.0.1:${(network.address() as AddressInfo).port}`;
});

afterAll(async () => {
  await new Promise<void>(resolve => network.close(() => resolve()));
});

beforeEach(() => {
  hits = [];
});

describe('requests without an MSW handler (#5548)', () => {
  it('the server on the port does answer a request that is let through', async () => {
    // The control: without it, «no hits» below could mean a server that never answers.
    server.use(http.get(`${origin}/api/v1/gamebooks`, () => passthrough()));

    const response = await fetch(`${origin}/api/v1/gamebooks`);

    await expect(response.json()).resolves.toEqual({ from: 'the network' });
    expect(hits).toEqual(['GET /api/v1/gamebooks']);
    expect(takeUnhandledRequests()).toEqual([]);
  });

  it('a fetch without a handler does not reach the network, and fails as on a closed port', async () => {
    await expect(fetch(`${origin}/api/v1/gamebooks`)).rejects.toThrow(TypeError);

    expect(hits).toEqual([]);
    expect(takeUnhandledRequests()).toEqual([
      {
        method: 'GET',
        url: `${origin}/api/v1/gamebooks`,
        test: expect.stringContaining('a fetch without a handler does not reach the network'),
        betweenTests: false,
      },
    ]);
  });

  it('an XMLHttpRequest without a handler does not reach the network, and ends in an error', async () => {
    const outcome = await new Promise<string>(resolve => {
      const xhr = new XMLHttpRequest();
      xhr.addEventListener('load', () => resolve(`load ${xhr.status}`));
      xhr.addEventListener('error', () => resolve('error'));
      xhr.open('POST', `${origin}/api/v1/logs`);
      xhr.send('{}');
    });

    expect(outcome).toBe('error');
    expect(hits).toEqual([]);
    expect(takeUnhandledRequests()).toEqual([
      {
        method: 'POST',
        url: `${origin}/api/v1/logs`,
        test: expect.any(String),
        betweenTests: false,
      },
    ]);
  });

  it('a request with its handler gets the answer of the double, and is not counted', async () => {
    server.use(
      http.get(`${origin}/api/v1/gamebooks`, () => HttpResponse.json({ from: 'the double' }))
    );

    const response = await fetch(`${origin}/api/v1/gamebooks`);

    await expect(response.json()).resolves.toEqual({ from: 'the double' });
    expect(hits).toEqual([]);
    expect(takeUnhandledRequests()).toEqual([]);
  });

  it('the hook fails once on a refused request, naming the request and the test', async () => {
    await fetch(`${origin}/api/v1/notifications/unread-count`).catch(() => undefined);

    expect(() => failOnUnhandledRequests()).toThrow(
      /GET http:\/\/127\.0\.0\.1:\d+\/api\/v1\/notifications\/unread-count.*the hook fails once/s
    );
    // Taken: the tests after this one do not fail for it.
    expect(() => failOnUnhandledRequests()).not.toThrow();
  });

  it('the hook does not fail when every request had a handler', async () => {
    server.use(http.get(`${origin}/api/v1/gamebooks`, () => HttpResponse.json([])));

    await fetch(`${origin}/api/v1/gamebooks`);

    expect(() => failOnUnhandledRequests()).not.toThrow();
  });

  // `fails` flips the result: this test is green only if it fails. Its body cannot fail, since the rejection is
  // swallowed as `useLibraryGameDetail` does; what fails it is the setup's check, when the test has finished. Without
  // that check wired, the test turns red.
  it.fails(
    'a test that made a refused request fails, even when its code swallowed the error',
    async () => {
      await fetch(`${origin}/api/v1/gamebooks`).catch(() => undefined);
    }
  );

  it('the setup checks a refused request after every afterEach hook, not in one', async ({
    onTestFinished,
  }) => {
    render(<p>still mounted?</p>);
    await fetch(`${origin}/api/v1/gamebooks`).catch(() => undefined);

    // Registered after the setup's, so it runs before it (stack order), and after every afterEach hook. A check thrown
    // from an afterEach would have taken the request already, and skipped Testing Library's cleanup.
    onTestFinished(() => {
      expect(document.body.textContent).not.toContain('still mounted?');
      expect(takeUnhandledRequests()).toEqual([
        {
          method: 'GET',
          url: `${origin}/api/v1/gamebooks`,
          test: expect.any(String),
          betweenTests: false,
        },
      ]);
    });
  });
});

describe('requests the test does not wait for (#5548)', () => {
  // MSW refuses a request only after going through every handler, hundreds of microtasks after the request started.
  // The vitest hooks from the end of a test to its check take fewer, so the check has to wait one turn of the event
  // loop: without it, the refusal lands after the check and fails the next test, or no test if it was the last one.
  it.fails('a request the test fires without waiting for it still fails the test', () => {
    void fetch(`${origin}/api/v1/gamebooks`).catch(() => undefined);
  });

  describe('a request fired by an afterEach hook', () => {
    afterEach(() => {
      void fetch(`${origin}/api/v1/gamebooks`).catch(() => undefined);
    });

    it.fails('fails the test the hook ran after', () => {});
  });
});

describe('a test that leaves fake timers on (#5548)', () => {
  // Restored only after the setup's check of the test below has run: the describe's afterAll comes after it.
  afterAll(() => {
    vi.useRealTimers();
  });

  it('is checked on the real clock: the check does not wait for a fake one that nobody advances', () => {
    // The setup's check waits one turn of the event loop. On the fake clock that turn would never come, and the check
    // would fail the test on the hook timeout.
    vi.useFakeTimers();
  });
});

describe('a request refused between tests (#5548)', () => {
  let message = '';

  // No test runs during a beforeAll. Vitest's `currentTestName` still holds the last test that ran, so the request
  // would be reported as made by that test.
  beforeAll(async () => {
    await fetch(`${origin}/api/v1/gamebooks`).catch(() => undefined);
    try {
      failOnUnhandledRequests();
      message = 'the check did not throw';
    } catch (error) {
      message = (error as Error).message;
    }
  });

  it('is reported after the test that ran last, not as made by it', () => {
    expect(message).toMatch(
      /GET http:\/\/127\.0\.0\.1:\d+\/api\/v1\/gamebooks {2}\(between tests, after «a test that leaves fake timers on \(#5548\) > is checked on the real clock[^»]*»\)/
    );
  });
});
