/**
 * #5423 — Compare sends the panel's system message, with the chat's body and limit.
 * #5460 — and the model override, never the provider filter, which the API would refuse.
 */
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { toast } from 'sonner';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { usePlaygroundStore } from '@/stores/playground-store';

import { ComparisonView } from '../ComparisonView';

vi.mock('sonner', () => ({ toast: { success: vi.fn(), error: vi.fn() } }));

const fetchMock = vi.fn();

function compare(question: string) {
  fireEvent.change(screen.getByPlaceholderText(/enter a question to compare/i), {
    target: { value: question },
  });
  fireEvent.click(screen.getByRole('button', { name: /compare/i }));
}

beforeEach(() => {
  localStorage.clear();
  act(() => {
    usePlaygroundStore.setState({
      systemMessage: '',
      currentGameId: null,
      modelOverride: null,
      providerFilter: null,
    });
  });
  fetchMock.mockReset();
  fetchMock.mockResolvedValue({ ok: true, body: null });
  vi.stubGlobal('fetch', fetchMock);
  vi.mocked(toast.error).mockClear();
});

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('ComparisonView and the system message', () => {
  it('sends the panel’s system message with every strategy', async () => {
    act(() => usePlaygroundStore.setState({ systemMessage: 'Answer in one sentence.' }));
    render(<ComparisonView agentId="agent-referee" />);

    compare('Who goes first?');

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
    const bodies = fetchMock.mock.calls.map(([, init]) =>
      JSON.parse((init as RequestInit).body as string)
    );
    expect(bodies.map(body => body.strategy)).toEqual([
      'RetrievalOnly',
      'SingleModel',
      'MultiModelConsensus',
    ]);
    expect(bodies.map(body => body.systemMessage)).toEqual([
      'Answer in one sentence.',
      'Answer in one sentence.',
      'Answer in one sentence.',
    ]);
  });

  it('sends the model override, not the provider, with every strategy', async () => {
    act(() =>
      usePlaygroundStore.setState({
        modelOverride: 'openai/gpt-4o-mini',
        providerFilter: 'OpenRouter',
      })
    );
    render(<ComparisonView agentId="agent-referee" />);

    compare('Who goes first?');

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(3));
    const bodies = fetchMock.mock.calls.map(([, init]) =>
      JSON.parse((init as RequestInit).body as string)
    );
    expect(bodies.map(body => body.modelOverride)).toEqual([
      'openai/gpt-4o-mini',
      'openai/gpt-4o-mini',
      'openai/gpt-4o-mini',
    ]);
    for (const body of bodies) expect(body).not.toHaveProperty('providerOverride');
  });

  it('over an agent prompt’s limit, sends nothing and says why', async () => {
    act(() => usePlaygroundStore.setState({ systemMessage: 'x'.repeat(10_001) }));
    render(<ComparisonView agentId="agent-referee" />);

    compare('Who goes first?');

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('10000')));
    expect(fetchMock).not.toHaveBeenCalled();
  });
});
