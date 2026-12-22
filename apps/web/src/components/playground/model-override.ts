/**
 * #5460 — the models the playground offers as an override.
 *
 * The request carries no provider: the backend picks the LLM client from the model id (a «/» goes to OpenRouter,
 * «deepseek-» to DeepSeek, the rest to Ollama). The provider of the panel only filters the list. The fallback list
 * files each model under the provider that serves it; a list from the configuration keeps its own groups. A bare
 * cloud id (`claude-…`, `gpt-4…`) reaches no client, so it is never offered, whichever list it comes from.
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

/**
 * The groups with only the models a client can serve; a group left with none is dropped.
 *
 * The configuration's value is parsed JSON nobody checks, and the page reads it on every render: a value of another
 * shape (an array of models, a group that is not a list, an entry with no id) is skipped, not thrown.
 */
export function routableModelGroups(groups: unknown): ModelGroups {
  const routable: ModelGroups = {};
  if (typeof groups !== 'object' || groups === null || Array.isArray(groups)) return routable;
  for (const [provider, models] of Object.entries(groups)) {
    if (!Array.isArray(models)) continue;
    const served = models.filter(
      (model): model is ModelOption =>
        typeof model === 'object' &&
        model !== null &&
        typeof (model as ModelOption).value === 'string' &&
        typeof (model as ModelOption).label === 'string' &&
        isRoutableModelId((model as ModelOption).value)
    );
    if (served.length > 0) routable[provider] = served;
  }
  return routable;
}
