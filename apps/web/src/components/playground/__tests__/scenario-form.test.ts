/**
 * #5387 — the scenario form speaks the API's contract.
 *
 * The bodies are compared with tests/fixtures/contracts/playground-scenario-*.json, the same files the backend
 * test (PlaygroundScenarioContractEndpointTests) sends to the real endpoints: the two sides cannot part again
 * without one of the two tests going red. They had parted since February: the form sent userMessage and
 * systemMessage, the API wanted a list of messages, and no test looked at the body.
 */
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { describe, expect, it } from 'vitest';

import type { PlaygroundTestScenarioDto } from '@/lib/api/schemas/playground-scenarios.schemas';

import {
  emptyScenarioForm,
  formProblem,
  formToCreate,
  formToMessages,
  formToUpdate,
  runMessages,
  scenarioToForm,
  SCENARIO_LIMITS,
} from '../scenario-form';

function contract(name: string): unknown {
  return JSON.parse(
    readFileSync(resolve(process.cwd(), '../../tests/fixtures/contracts', name), 'utf8')
  );
}

const AGENT_ID = '00000000-0000-0000-0000-0000000005a1';

function stored(overrides: Partial<PlaygroundTestScenarioDto> = {}): PlaygroundTestScenarioDto {
  return {
    id: '00000000-0000-0000-0000-0000000005b1',
    name: 'Catan setup',
    description: 'How the board is set up before the first turn',
    category: 'RulesQuery',
    messages: [
      { role: 'system', content: 'Answer in two sentences.', delayMs: null },
      { role: 'user', content: 'How do I set up the board in Catan?', delayMs: null },
      { role: 'assistant', content: 'Lay out the hexes, then the number tokens.', delayMs: 500 },
      { role: 'user', content: 'And the robber?', delayMs: null },
    ],
    expectedOutcome: 'Mentions the robber',
    agentDefinitionId: AGENT_ID,
    tags: ['rules'],
    createdBy: '00000000-0000-0000-0000-0000000005c1',
    createdAt: '2026-12-16T10:00:00Z',
    updatedAt: null,
    isActive: true,
    ...overrides,
  };
}

describe('the scenario form and the API contract (#5387)', () => {
  it('creates with the body the backend contract test sends', () => {
    const body = formToCreate(
      {
        name: ' Catan setup ',
        description: 'How the board is set up before the first turn',
        userMessage: 'How do I set up the board in Catan?',
        systemMessage: 'Answer in two sentences.',
        expectedOutcome: 'Mentions the hexes, the number tokens and the robber',
        tags: 'rules, catan',
      },
      AGENT_ID
    );

    expect(body).toEqual(contract('playground-scenario-create.json'));
    expect(body).not.toHaveProperty('userMessage');
    expect(body).not.toHaveProperty('systemMessage');
  });

  it('updates with the body the backend contract test sends, keeping the other messages and the category', () => {
    const scenario = stored();
    const form = {
      ...scenarioToForm(scenario),
      name: 'Catan setup, shorter',
      systemMessage: 'Answer in one sentence.',
      expectedOutcome: '',
      tags: '',
    };

    expect(formToUpdate(form, scenario)).toEqual(contract('playground-scenario-update.json'));
  });

  it('reads the first user and system message back into the form, whatever their case', () => {
    const scenario = stored({
      messages: [
        { role: 'User', content: 'Che succede al ladro?' },
        { role: 'SYSTEM', content: 'Rispondi in italiano.' },
      ],
    });

    expect(scenarioToForm(scenario)).toMatchObject({
      userMessage: 'Che succede al ladro?',
      systemMessage: 'Rispondi in italiano.',
    });
    expect(runMessages(scenario)).toEqual({
      userMessage: 'Che succede al ladro?',
      systemMessage: 'Rispondi in italiano.',
    });
  });

  it('removes a cleared system message, and puts a new one first', () => {
    const withSystem = stored().messages;
    const withoutSystem = withSystem.filter(m => m.role !== 'system');

    const cleared = formToMessages(
      { ...emptyScenarioForm, userMessage: 'Q?', systemMessage: '' },
      withSystem
    );
    const added = formToMessages(
      { ...emptyScenarioForm, userMessage: 'Q?', systemMessage: 'Be brief.' },
      withoutSystem
    );

    expect(cleared.map(m => m.role)).toEqual(['user', 'assistant', 'user']);
    expect(added[0]).toEqual({ role: 'system', content: 'Be brief.' });
  });

  it('says what the API would refuse, before sending', () => {
    const valid = { ...emptyScenarioForm, name: 'Abc', description: 'D', userMessage: 'Q?' };

    expect(formProblem(valid)).toBeNull();
    expect(formProblem({ ...valid, name: 'Ab' })).toMatch(/at least 3/);
    expect(formProblem({ ...valid, description: ' ' })).toMatch(/Description is required/);
    expect(formProblem({ ...valid, userMessage: '' })).toMatch(/User message is required/);
    expect(
      formProblem({ ...valid, userMessage: 'x'.repeat(SCENARIO_LIMITS.userMessageMax + 1) })
    ).toMatch(/4000/);
    expect(
      formProblem({ ...valid, userMessage: 'x'.repeat(SCENARIO_LIMITS.userMessageMax) })
    ).toBeNull();
  });

  it('counts the messages an edit would save, a new system message included', () => {
    const full = Array.from({ length: SCENARIO_LIMITS.messagesMax }, (_, i) => ({
      role: i === 0 ? 'user' : 'assistant',
      content: `m${i}`,
    }));
    const form = { ...scenarioToForm(stored({ messages: full })) };

    expect(formProblem(form, full)).toBeNull();
    expect(formProblem({ ...form, systemMessage: 'Be brief.' }, full)).toMatch(
      /more than 50 messages/
    );
  });
});
