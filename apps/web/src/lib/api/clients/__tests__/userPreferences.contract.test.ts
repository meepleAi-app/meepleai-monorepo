/**
 * #5447 — the preferences, against what the backend really answers.
 *
 * tests/fixtures/contracts/user-preferences.json is the response of `GET /api/v1/users/preferences`, as the backend
 * test (UserSearchFindabilityEndpointTests) compares it with `JsonNode.DeepEquals`, and its fields are those of the C#
 * record `UserPreferencesDto`. Here it goes through the schema the client itself hands to `http.get`, not through a
 * mock that skips it: `findableByName` is required, and a response without it fails here instead of reading as «off».
 */
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { ZodType } from 'zod';

import type { HttpClient } from '../../core/httpClient';
import { createAuthClient } from '../authClient';

const contract = (): Record<string, unknown> =>
  JSON.parse(
    readFileSync(
      resolve(process.cwd(), '../../tests/fixtures/contracts', 'user-preferences.json'),
      'utf8'
    )
  ) as Record<string, unknown>;

const get = vi.fn();
const httpClient = { get } as unknown as HttpClient;

async function getPreferencesWith(body: unknown): Promise<{ path: string; result: unknown }> {
  get.mockImplementation(async (_path: string, schema: ZodType) => schema.parse(body));
  const result = await createAuthClient({ httpClient }).getPreferences();
  return { path: get.mock.calls[0][0] as string, result };
}

describe('user preferences — contract with the backend (#5447)', () => {
  beforeEach(() => {
    get.mockReset();
  });

  it('the backend response passes the schema the client uses, findableByName included', async () => {
    const { path, result } = await getPreferencesWith(contract());

    expect(path).toBe('/api/v1/users/preferences');
    expect(result).toEqual(contract());
    expect(result).toMatchObject({ findableByName: true });
  });

  it('a response without findableByName is refused, not read as «off»', async () => {
    const { findableByName: _dropped, ...withoutTheSetting } = contract();

    await expect(getPreferencesWith(withoutTheSetting)).rejects.toThrow();
  });
});
