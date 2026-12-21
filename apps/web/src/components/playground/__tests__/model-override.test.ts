/**
 * #5460 — the models the playground offers as an override.
 *
 * The request carries no provider: the backend picks the client from the model id (`SupportsModel` of
 * `OpenRouterLlmClient`, `DeepSeekLlmClient` and `OllamaLlmClient`). A model with «/» goes to OpenRouter, one starting
 * with «deepseek-» to DeepSeek, any other to Ollama, unless it is a bare cloud id no client serves
 * (`LlmModelRouting.IsUnroutableBareCloudId`). So the fallback lists each model under the provider that serves it, and
 * a bare cloud id is not offered at all.
 */
import { describe, expect, it } from 'vitest';

import { isRoutableModelId } from '@/lib/llm-model-routing';

import { FALLBACK_PROVIDER_MODELS, routableModelGroups } from '../model-override';

/** The client the backend picks for a model id. */
function servedBy(modelId: string): string {
  if (modelId.includes('/')) return 'OpenRouter';
  if (modelId.toLowerCase().startsWith('deepseek-')) return 'DeepSeek';
  return 'Ollama';
}

describe('FALLBACK_PROVIDER_MODELS', () => {
  it('lists every model under the provider that serves it, and only routable ones', () => {
    for (const [provider, models] of Object.entries(FALLBACK_PROVIDER_MODELS)) {
      for (const model of models) {
        expect({ model: model.value, provider }).toEqual({
          model: model.value,
          provider: servedBy(model.value),
        });
        expect(isRoutableModelId(model.value)).toBe(true);
      }
    }
  });

  it('has no Anthropic group: its bare ids reach no client', () => {
    expect(Object.keys(FALLBACK_PROVIDER_MODELS)).not.toContain('Anthropic');
  });
});

describe('routableModelGroups', () => {
  it('drops the bare cloud ids of a list from the configuration, and the groups left empty', () => {
    const fromConfiguration = {
      OpenRouter: [{ value: 'openai/gpt-4o', label: 'GPT-4o' }],
      Anthropic: [{ value: 'claude-3-opus-20240229', label: 'Claude 3 Opus' }],
      Ollama: [
        { value: 'llama3:8b', label: 'Llama 3 8B' },
        { value: 'claude-3-haiku-20240307', label: 'Claude 3 Haiku' },
      ],
    };

    expect(routableModelGroups(fromConfiguration)).toEqual({
      OpenRouter: [{ value: 'openai/gpt-4o', label: 'GPT-4o' }],
      Ollama: [{ value: 'llama3:8b', label: 'Llama 3 8B' }],
    });
  });

  it.each([
    ['an array of models', [{ value: 'openai/gpt-4o', label: 'GPT-4o' }]],
    ['a string', 'openai/gpt-4o'],
    ['null', null],
  ])('gives no groups, without throwing, for a configuration that is %s', (_shape, value) => {
    expect(routableModelGroups(value)).toEqual({});
  });

  it('skips a group that is not a list, and an entry with no id or one that is not text', () => {
    const fromConfiguration = {
      OpenRouter: [
        null,
        { label: 'No id' },
        { value: 42, label: 'A number' },
        { value: 'openai/gpt-4o', label: 'GPT-4o' },
      ],
      Ollama: 'llama3:8b',
    };

    expect(routableModelGroups(fromConfiguration)).toEqual({
      OpenRouter: [{ value: 'openai/gpt-4o', label: 'GPT-4o' }],
    });
  });
});
