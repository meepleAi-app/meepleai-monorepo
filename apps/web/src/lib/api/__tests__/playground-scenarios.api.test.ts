/**
 * #5387 — the scenarios client against what the API really answers.
 *
 * The list comes in an envelope, and a scenario carries nulls (updatedAt before the first edit, a message
 * without a delay): the schema must take them, or every list fails. An update answers 204 with no body, which
 * the client reported as a failure.
 */
import { describe, expect, it, vi, beforeEach } from 'vitest';

import {
  PlaygroundTestScenarioListSchema,
  PlaygroundTestScenarioSchema,
} from '../schemas/playground-scenarios.schemas';

const mockGet = vi.fn();
const mockPut = vi.fn();

class MockHttpClient {
  get = mockGet;
  put = mockPut;
}

vi.mock('../core/httpClient', () => ({
  HttpClient: MockHttpClient,
}));

const { playgroundScenariosApi } = await import('../playground-scenarios.api');

/** As GET /api/v1/admin/playground/scenarios writes it (PlaygroundTestScenarioDto, camelCase). */
const listAsTheApiSendsIt = {
  success: true,
  scenarios: [
    {
      id: '00000000-0000-0000-0000-0000000005b1',
      name: 'Catan setup',
      description: 'How the board is set up',
      category: 'Custom',
      messages: [
        { role: 'system', content: 'Answer in two sentences.', delayMs: null },
        { role: 'user', content: 'How do I set up the board?', delayMs: null },
      ],
      createdBy: '00000000-0000-0000-0000-0000000005c1',
      createdAt: '2026-12-16T10:00:00Z',
      updatedAt: null,
      isActive: true,
      expectedOutcome: null,
      agentDefinitionId: null,
      tags: [],
    },
  ],
  count: 1,
};

describe('playgroundScenariosApi (#5387)', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('takes a scenario with the nulls the API sends', () => {
    expect(PlaygroundTestScenarioListSchema.safeParse(listAsTheApiSendsIt).success).toBe(true);
    expect(PlaygroundTestScenarioSchema.safeParse(listAsTheApiSendsIt.scenarios[0]).success).toBe(
      true
    );
  });

  it('reads a row saved before the API checked it, instead of failing the whole list', () => {
    const oldRow = {
      ...listAsTheApiSendsIt.scenarios[0],
      messages: [{ role: 'user', content: null, delayMs: null }],
      tags: ['rules', null],
    };

    const parsed = PlaygroundTestScenarioListSchema.parse({ scenarios: [oldRow] });

    expect(parsed.scenarios[0].messages[0].content).toBe('');
    expect(parsed.scenarios[0].tags).toEqual(['rules']);
  });

  it('reads the scenarios out of the envelope, through the list schema', async () => {
    mockGet.mockResolvedValueOnce(PlaygroundTestScenarioListSchema.parse(listAsTheApiSendsIt));

    const scenarios = await playgroundScenariosApi.getAll({ agentDefinitionId: 'a1' });

    expect(mockGet).toHaveBeenCalledWith(
      '/api/v1/admin/playground/scenarios?agentDefinitionId=a1',
      PlaygroundTestScenarioListSchema
    );
    expect(scenarios).toHaveLength(1);
    expect(scenarios[0].name).toBe('Catan setup');
  });

  it('treats the 204 of an update as the success it is', async () => {
    mockPut.mockResolvedValueOnce(undefined);

    await expect(
      playgroundScenariosApi.update('00000000-0000-0000-0000-0000000005b1', {
        name: 'Catan setup',
        description: 'How the board is set up',
        category: 'Custom',
        messages: [{ role: 'user', content: 'How do I set up the board?' }],
        expectedOutcome: null,
        tags: [],
      })
    ).resolves.toBeUndefined();
  });
});
