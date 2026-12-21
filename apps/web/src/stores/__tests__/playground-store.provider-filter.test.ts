/**
 * #5460 — the provider of the playground is a filter of the list of models, not part of the request.
 *
 * The model id alone picks the provider, so a provider with no model chosen would leave a model override that the
 * list no longer shows: choosing «Agent default» clears the model too, and the agent's own model answers.
 */
import { act } from '@testing-library/react';
import { beforeEach, describe, expect, it } from 'vitest';

import { usePlaygroundStore } from '../playground-store';

beforeEach(() => {
  act(() =>
    usePlaygroundStore.setState({
      providerFilter: 'OpenRouter',
      modelOverride: 'openai/gpt-4o-mini',
    })
  );
});

describe('chooseProviderFilter', () => {
  it('with no provider, clears the model too, even from a list that has it', () => {
    act(() => usePlaygroundStore.getState().chooseProviderFilter(null, ['openai/gpt-4o-mini']));

    expect(usePlaygroundStore.getState()).toMatchObject({
      providerFilter: null,
      modelOverride: null,
    });
  });

  it('keeps the model when the provider chosen lists it', () => {
    act(() =>
      usePlaygroundStore.getState().chooseProviderFilter('OpenRouter', ['openai/gpt-4o-mini'])
    );

    expect(usePlaygroundStore.getState()).toMatchObject({
      providerFilter: 'OpenRouter',
      modelOverride: 'openai/gpt-4o-mini',
    });
  });

  it('clears the model when the provider chosen does not list it', () => {
    act(() => usePlaygroundStore.getState().chooseProviderFilter('Ollama', ['llama3:8b']));

    expect(usePlaygroundStore.getState()).toMatchObject({
      providerFilter: 'Ollama',
      modelOverride: null,
    });
  });
});
