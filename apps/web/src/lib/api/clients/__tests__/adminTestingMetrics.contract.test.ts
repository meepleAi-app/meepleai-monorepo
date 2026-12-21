/**
 * #3954 — the admin testing dashboard, against what the backend really answers.
 *
 * The three routes were registered under `/testing` while the client called `/admin/testing`: the dashboard got a 404
 * from all three, swallowed by `TestingTab`, and nothing ever parsed a real response. The files in
 * tests/fixtures/contracts/admin-testing-*.json are the responses of the real endpoints, as the backend test
 * (TestingMetricsContractEndpointTests) compares them; here they go through the schema the client itself hands to
 * `http.get`, not through a mock that skips it.
 */
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { ZodType } from 'zod';

import type { HttpClient } from '../../core/httpClient';
import { createAdminClient } from '../adminClient';

const contract = (name: string): unknown =>
  JSON.parse(
    readFileSync(resolve(process.cwd(), '../../tests/fixtures/contracts', name), 'utf8')
  ) as unknown;

const get = vi.fn();
const httpClient = { get } as unknown as HttpClient;

/** The path and the schema the client passes to `http.get`, with the contract file as the response. */
async function callWith(
  file: string,
  call: (client: ReturnType<typeof createAdminClient>) => Promise<unknown>
): Promise<{ path: string; result: unknown }> {
  const body = contract(file);
  get.mockImplementation(async (_path: string, schema: ZodType) => schema.parse(body));
  const result = await call(createAdminClient({ httpClient }));
  return { path: get.mock.calls[0][0] as string, result };
}

describe('admin testing metrics — contract with the backend', () => {
  beforeEach(() => {
    get.mockReset();
  });

  it.each([
    [
      'accessibility',
      'admin-testing-accessibility.json',
      (c: ReturnType<typeof createAdminClient>) => c.getAccessibilityMetrics(),
    ],
    [
      'performance',
      'admin-testing-performance.json',
      (c: ReturnType<typeof createAdminClient>) => c.getPerformanceMetrics(),
    ],
    [
      'e2e',
      'admin-testing-e2e.json',
      (c: ReturnType<typeof createAdminClient>) => c.getE2EMetrics(),
    ],
  ])('%s: the backend response passes the schema the client uses', async (metric, file, call) => {
    const { path, result } = await callWith(file, call);

    expect(path).toBe(`/api/v1/admin/testing/${metric}`);
    // z.object strips unknown keys: equality also says the client keeps every field the backend sends.
    expect(result).toEqual(contract(file));
  });

  it('a renamed field is refused, so the test does not pass for any body', async () => {
    const renamed = { ...(contract('admin-testing-e2e.json') as Record<string, unknown>) };
    renamed.journeys = renamed.criticalJourneys;
    delete renamed.criticalJourneys;
    get.mockImplementation(async (_path: string, schema: ZodType) => schema.parse(renamed));

    await expect(createAdminClient({ httpClient }).getE2EMetrics()).rejects.toThrow();
  });
});
