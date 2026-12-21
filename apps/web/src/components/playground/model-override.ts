/**
 * #5460 — the models the playground offers as an override, grouped by the provider that serves them.
 *
 * The request carries no provider: the backend picks the LLM client from the model id (a «/» goes to OpenRouter,
 * «deepseek-» to DeepSeek, the rest to Ollama). The provider of the panel only filters this list. A bare cloud id
 * (`claude-…`, `gpt-4…`) reaches no client, so it is never offered, whether the list is this one or the
 * configuration's.
 */
import { isRoutableModelId } from '@/lib/llm-model-routing';

export interface ModelOption {
  value: string;
  label: string;
  description?: string;
}

export type ModelGroups = Record<string, ModelOption[]>;

/** The list used when the configuration has none. Each model sits under the provider its id routes to. */
export const FALLBACK_PROVIDER_MODELS: ModelGroups = {
  OpenRouter: [
    {
      value: 'anthropic/claude-3.5-sonnet',
      label: 'Claude 3.5 Sonnet',
      description: 'Best quality',
    },
    { value: 'anthropic/claude-3-opus', label: 'Claude 3 Opus', description: 'Most capable' },
    { value: 'anthropic/claude-3-haiku', label: 'Claude 3 Haiku', description: 'Fastest' },
    { value: 'openai/gpt-4o', label: 'GPT-4o', description: 'Latest OpenAI' },
    { value: 'openai/gpt-4o-mini', label: 'GPT-4o Mini', description: 'Fast & cheap' },
    {
      value: 'meta-llama/llama-3.3-70b-instruct',
      label: 'Llama 3.3 70B',
      description: 'Paid tier',
    },
    {
      value: 'meta-llama/llama-3.3-70b-instruct:free',
      label: 'Llama 3.3 70B Free',
      description: 'Rate limited',
    },
    { value: 'google/gemini-2.0-flash-exp:free', label: 'Gemini 2.0 Flash Free' },
    { value: 'deepseek/deepseek-chat', label: 'DeepSeek Chat', description: 'Good value' },
  ],
  Ollama: [
    { value: 'llama3.1:8b', label: 'Llama 3.1 8B', description: '4.9GB' },
    { value: 'llama3.1:70b', label: 'Llama 3.1 70B', description: '40GB' },
    { value: 'llama3:8b', label: 'Llama 3 8B', description: '4.7GB' },
    { value: 'llama3:70b', label: 'Llama 3 70B', description: '39GB' },
    { value: 'mistral:7b', label: 'Mistral 7B', description: '4.1GB' },
    { value: 'mixtral:8x7b', label: 'Mixtral 8x7B', description: '26GB' },
    { value: 'qwen2.5:7b', label: 'Qwen 2.5 7B', description: '4.7GB' },
    { value: 'phi3:mini', label: 'Phi-3 Mini', description: '2.3GB' },
    { value: 'gemma2:9b', label: 'Gemma 2 9B', description: '5.4GB' },
  ],
};

/** The groups with only the models a client can serve; a group left with none is dropped. */
export function routableModelGroups(groups: ModelGroups): ModelGroups {
  const routable: ModelGroups = {};
  for (const [provider, models] of Object.entries(groups)) {
    const served = models.filter(model => isRoutableModelId(model.value));
    if (served.length > 0) routable[provider] = served;
  }
  return routable;
}
