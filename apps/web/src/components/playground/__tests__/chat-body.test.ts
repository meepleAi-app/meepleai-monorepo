/**
 * #5423 — the body of the playground chat.
 *
 * The body is compared with tests/fixtures/contracts/playground-chat.json, the file the backend test sends to the real
 * endpoint (PlaygroundChatSystemMessageEndpointTests): the API refuses a field it does not know, so the two sides
 * cannot part again unseen.
 *
 * #5460: the body had a provider the API accepted and never read. The model id alone picks the provider, so the body
 * carries none, whatever the panel's provider filter says.
 */
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { describe, expect, it } from 'vitest';

import {
  buildChatBody,
  chatSettingsOf,
  SYSTEM_MESSAGE_MAX,
  systemMessageProblem,
} from '../chat-body';

const contract = JSON.parse(
  readFileSync(
    resolve(process.cwd(), '../../tests/fixtures/contracts/playground-chat.json'),
    'utf8'
  )
) as { message: string; systemMessage: string; strategy: string };

const panel = {
  systemMessage: contract.systemMessage,
  gameId: null,
  strategy: contract.strategy,
  modelOverride: null,
};

describe('buildChatBody', () => {
  it('is the contract’s body for a message with the panel’s system message', () => {
    expect(buildChatBody(contract.message, panel)).toEqual(contract);
  });

  it('sends the system message it is given in place of the panel’s', () => {
    expect(buildChatBody('Hi', panel, 'Answer in one sentence.').systemMessage).toBe(
      'Answer in one sentence.'
    );
  });

  it('sends no system message when told none, even with the panel’s set', () => {
    expect(buildChatBody('Hi', panel, null)).not.toHaveProperty('systemMessage');
  });

  it.each(['', '   '])(
    'sends no system message for a blank one (%j), which the API reads as none',
    blank => {
      expect(buildChatBody('Hi', { ...panel, systemMessage: blank })).not.toHaveProperty(
        'systemMessage'
      );
      expect(buildChatBody('Hi', panel, blank)).not.toHaveProperty('systemMessage');
    }
  );

  it('sends only the fields the API has, and the optional ones only when set', () => {
    const body = buildChatBody('Hi', {
      systemMessage: '',
      gameId: 'game-1',
      strategy: 'SingleModel',
      modelOverride: 'gpt-4o',
    });

    expect(body).toEqual({
      message: 'Hi',
      gameId: 'game-1',
      strategy: 'SingleModel',
      modelOverride: 'gpt-4o',
    });
  });

  it('never sends a provider, with the panel’s provider filter set', () => {
    const state = {
      systemMessage: '',
      currentGameId: null,
      strategy: 'SingleModel',
      modelOverride: 'openai/gpt-4o-mini',
      providerFilter: 'OpenRouter',
    };

    expect(buildChatBody('Hi', chatSettingsOf(state))).toEqual({
      message: 'Hi',
      strategy: 'SingleModel',
      modelOverride: 'openai/gpt-4o-mini',
    });
  });
});

describe('systemMessageProblem', () => {
  it('is the backend’s limit, an agent prompt’s (PlaygroundLimits.AgentPromptMaxLength)', () => {
    expect(SYSTEM_MESSAGE_MAX).toBe(10_000);
  });

  it('accepts a system message at the limit', () => {
    expect(systemMessageProblem('x'.repeat(SYSTEM_MESSAGE_MAX))).toBeNull();
  });

  it('refuses one over the limit, and says by how much', () => {
    expect(systemMessageProblem('x'.repeat(SYSTEM_MESSAGE_MAX + 1))).toMatch(/10001.*10000/);
  });
});
