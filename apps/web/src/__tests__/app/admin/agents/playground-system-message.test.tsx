/**
 * #5423 — the playground's system message, as the page sends it.
 *
 * The API had no field for the system message, and the page had a second defect: a scenario run wrote the scenario's
 * system message into the panel and sent the request from the same closure, so it sent the previous render's value
 * (none on the first run, the last scenario's on the next). The user chose that a run sends the scenario's own system
 * message, or none, and leaves the panel alone. These read the body the page hands to fetch.
 *
 * #5460 — the request had a provider the API accepted and never read, and the badge said «Override active» for it. The
 * provider is now a filter of the list of models, the badge is the model's, and the body carries no provider.
 */
import { QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { toast } from 'sonner';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import AgentPlaygroundPage from '@/app/admin/(dashboard)/agents/definitions/playground/page';
import type { PlaygroundTestScenarioDto } from '@/lib/api/schemas/playground-scenarios.schemas';
import { makeQueryClient } from '@/lib/queryClient';
import { usePlaygroundStore } from '@/stores/playground-store';

vi.mock('sonner', () => ({ toast: { success: vi.fn(), error: vi.fn() } }));

vi.mock('@/lib/api/agent-definitions.api', () => ({
  agentDefinitionsApi: {
    getAll: vi.fn().mockResolvedValue([
      {
        id: 'agent-referee',
        name: 'Referee',
        description: 'Rules referee',
        config: { model: 'gpt-4' },
      },
      { id: 'agent-tutor', name: 'Tutor', description: 'Game tutor', config: { model: 'gpt-4' } },
    ]),
  },
}));

vi.mock('@/lib/api/context', () => ({
  useApiClient: () => ({ sharedGames: { search: vi.fn().mockResolvedValue({ items: [] }) } }),
}));

// The configuration is absent unless a test gives the page a list of models (#5460).
const adminConfig = vi.hoisted(() => ({ providerModels: null as unknown }));

vi.mock('@/hooks/useAdminConfig', () => ({
  useAdminConfig: () => ({ data: undefined }),
  parseConfigValue: (_config: unknown, key: string) =>
    key === 'provider_models' ? adminConfig.providerModels : null,
}));

// The chat, the panels and the scenario list stand in as buttons: what is under test is the body the page sends.
// The chat's stand-in also keeps the reason not to send it was given, which the real chat checks before it sends.
const chat = vi.hoisted(() => ({ sendBlockedReason: undefined as string | null | undefined }));

vi.mock('@/components/playground/ChatInterface', () => ({
  ChatInterface: ({
    onSendMessage,
    sendBlockedReason,
  }: {
    onSendMessage: (message: string) => Promise<void>;
    sendBlockedReason?: string | null;
  }) => {
    chat.sendBlockedReason = sendBlockedReason;
    return (
      <button type="button" onClick={() => void onSendMessage('How many cards?')}>
        send from the chat
      </button>
    );
  },
}));

const withSystemMessage = scenario('Referee in one sentence', [
  { role: 'system', content: 'Answer in one sentence.' },
  { role: 'user', content: 'How do I set up the board?' },
]);
const withoutSystemMessage = scenario('Plain question', [
  { role: 'user', content: 'Who goes first?' },
]);

vi.mock('@/components/playground/ScenarioManager', () => ({
  ScenarioManager: ({
    onRunScenario,
  }: {
    onRunScenario: (scenario: PlaygroundTestScenarioDto) => Promise<void>;
  }) => (
    <>
      <button type="button" onClick={() => void onRunScenario(withSystemMessage)}>
        run with a system message
      </button>
      <button type="button" onClick={() => void onRunScenario(withoutSystemMessage)}>
        run without a system message
      </button>
    </>
  ),
}));

vi.mock('@/components/playground/ComparisonView', () => ({ ComparisonView: () => null }));
vi.mock('@/components/playground/DebugPanel', () => ({ DebugPanel: () => null }));
vi.mock('@/components/playground/RagContextViewer', () => ({ RagContextViewer: () => null }));

function scenario(
  name: string,
  messages: { role: string; content: string }[]
): PlaygroundTestScenarioDto {
  return {
    id: `scenario-${name}`,
    name,
    description: '',
    category: 'Custom',
    messages,
    expectedOutcome: null,
    agentDefinitionId: 'agent-referee',
    tags: [],
    createdBy: 'admin',
    createdAt: '2026-12-20T10:00:00Z',
    isActive: true,
  };
}

const fetchMock = vi.fn();

function sentBodies(): Record<string, unknown>[] {
  return fetchMock.mock.calls.map(([, init]) => JSON.parse((init as RequestInit).body as string));
}

function renderPage() {
  render(
    <QueryClientProvider client={makeQueryClient()}>
      <AgentPlaygroundPage />
    </QueryClientProvider>
  );
}

async function renderWithAgent(name = 'Referee') {
  const user = userEvent.setup();
  renderPage();
  await chooseAgent(user, name);
  return user;
}

async function openScenarios(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('tab', { name: 'Scenarios' }));
}

async function chooseAgent(user: ReturnType<typeof userEvent.setup>, name: string) {
  await user.click(screen.getAllByRole('combobox')[0]);
  await user.click(await screen.findByRole('option', { name: new RegExp(`^${name}`) }));
}

function systemMessageField(): HTMLTextAreaElement {
  return screen.getByLabelText(/system message/i) as HTMLTextAreaElement;
}

beforeEach(() => {
  localStorage.clear();
  act(() => {
    usePlaygroundStore.setState({
      messages: [],
      systemMessage: '',
      currentGameId: null,
      strategy: 'SingleModel',
      modelOverride: null,
      providerFilter: null,
    });
  });
  adminConfig.providerModels = null;
  fetchMock.mockReset();
  fetchMock.mockResolvedValue({ ok: true, body: null });
  vi.stubGlobal('fetch', fetchMock);
  vi.mocked(toast.error).mockClear();
});

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('a scenario run', () => {
  it('sends the scenario’s system message on the first run, from an empty panel', async () => {
    const user = await renderWithAgent();
    await openScenarios(user);

    await user.click(screen.getByRole('button', { name: 'run with a system message' }));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    expect(sentBodies()[0]).toMatchObject({
      message: 'How do I set up the board?',
      systemMessage: 'Answer in one sentence.',
    });
  });

  it('sends no system message for a scenario without one, after one that had it and with the panel’s set', async () => {
    const user = await renderWithAgent();
    fireEvent.change(systemMessageField(), { target: { value: 'The panel’s prompt.' } });
    await openScenarios(user);

    await user.click(screen.getByRole('button', { name: 'run with a system message' }));
    await user.click(screen.getByRole('button', { name: 'run without a system message' }));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
    expect(sentBodies()[1]).toEqual({ message: 'Who goes first?', strategy: 'SingleModel' });
  });

  it('leaves the panel’s system message as it was', async () => {
    const user = await renderWithAgent();
    await openScenarios(user);

    await user.click(screen.getByRole('button', { name: 'run with a system message' }));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    expect(systemMessageField().value).toBe('');
  });
});

describe('the panel’s system message', () => {
  it('goes with a message from the chat', async () => {
    const user = await renderWithAgent();
    fireEvent.change(systemMessageField(), { target: { value: 'The panel’s prompt.' } });

    await user.click(screen.getByRole('button', { name: 'send from the chat' }));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    expect(sentBodies()[0]).toMatchObject({
      message: 'How many cards?',
      systemMessage: 'The panel’s prompt.',
    });
  });

  it('over an agent prompt’s limit, sends nothing and says why', async () => {
    const user = await renderWithAgent();
    fireEvent.change(systemMessageField(), { target: { value: 'x'.repeat(10_001) } });

    await user.click(screen.getByRole('button', { name: 'send from the chat' }));

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('10000')));
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('over the limit, tells the chat why it cannot send, before the chat clears its field', async () => {
    await renderWithAgent();

    fireEvent.change(systemMessageField(), { target: { value: 'x'.repeat(10_001) } });
    expect(chat.sendBlockedReason).toEqual(expect.stringContaining('10000'));

    fireEvent.change(systemMessageField(), { target: { value: 'x'.repeat(10_000) } });
    expect(chat.sendBlockedReason).toBeNull();
  });

  it('is cleared when another agent is chosen, since it replaces that agent’s prompt', async () => {
    const user = await renderWithAgent('Referee');
    fireEvent.change(systemMessageField(), { target: { value: 'The panel’s prompt.' } });

    await chooseAgent(user, 'Tutor');

    expect(systemMessageField().value).toBe('');
  });

  it('is kept when the first agent is chosen, if it was written before', async () => {
    const user = userEvent.setup();
    renderPage();
    fireEvent.change(systemMessageField(), { target: { value: 'The panel’s prompt.' } });

    await chooseAgent(user, 'Referee');

    expect(systemMessageField().value).toBe('The panel’s prompt.');
  });

  it('does not outlive the page, so it cannot reach another agent after coming back', async () => {
    await renderWithAgent('Referee');
    fireEvent.change(systemMessageField(), { target: { value: 'The panel’s prompt.' } });

    cleanup();
    const user = await renderWithAgent('Tutor');
    expect(systemMessageField().value).toBe('');

    await user.click(screen.getByRole('button', { name: 'send from the chat' }));
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    expect(sentBodies()[0]).not.toHaveProperty('systemMessage');
  });
});

describe('the model override (#5460)', () => {
  it('a provider without a model shows no «Override active»', () => {
    act(() => usePlaygroundStore.setState({ providerFilter: 'OpenRouter', modelOverride: null }));
    renderPage();

    expect(screen.queryByText('Override active')).not.toBeInTheDocument();
  });

  it('a model override shows «Override active»', () => {
    act(() => usePlaygroundStore.setState({ modelOverride: 'openai/gpt-4o-mini' }));
    renderPage();

    expect(screen.getByText('Override active')).toBeInTheDocument();
  });

  it('the chat sends the model override, and no provider', async () => {
    const user = await renderWithAgent();
    act(() =>
      usePlaygroundStore.setState({
        providerFilter: 'OpenRouter',
        modelOverride: 'openai/gpt-4o-mini',
      })
    );

    await user.click(screen.getByRole('button', { name: 'send from the chat' }));

    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
    expect(sentBodies()[0]).toMatchObject({ modelOverride: 'openai/gpt-4o-mini' });
    expect(sentBodies()[0]).not.toHaveProperty('providerOverride');
  });

  it('with the fallback list, offers only the providers its models route to', async () => {
    const user = userEvent.setup();
    renderPage();

    await user.click(screen.getByRole('button', { name: /advanced options/i }));
    await user.click(screen.getByRole('combobox', { name: 'Provider' }));

    const options = await screen.findAllByRole('option');
    expect(options.map(option => option.textContent)).toEqual([
      'Agent default',
      'OpenRouter',
      'Ollama',
    ]);
  });

  it('choosing «Agent default» clears the model, so the agent’s own model answers', async () => {
    act(() =>
      usePlaygroundStore.setState({
        providerFilter: 'OpenRouter',
        modelOverride: 'openai/gpt-4o-mini',
      })
    );
    const user = userEvent.setup();
    renderPage();

    await user.click(screen.getByRole('button', { name: /advanced options/i }));
    await user.click(screen.getByRole('combobox', { name: 'Provider' }));
    await user.click(await screen.findByRole('option', { name: 'Agent default' }));

    expect(usePlaygroundStore.getState()).toMatchObject({
      providerFilter: null,
      modelOverride: null,
    });
    expect(screen.queryByText('Override active')).not.toBeInTheDocument();
  });

  it('choosing a provider that does not list the model clears it', async () => {
    act(() =>
      usePlaygroundStore.setState({
        providerFilter: 'OpenRouter',
        modelOverride: 'openai/gpt-4o-mini',
      })
    );
    const user = userEvent.setup();
    renderPage();

    await user.click(screen.getByRole('button', { name: /advanced options/i }));
    await user.click(screen.getByRole('combobox', { name: 'Provider' }));
    await user.click(await screen.findByRole('option', { name: 'Ollama' }));

    expect(usePlaygroundStore.getState()).toMatchObject({
      providerFilter: 'Ollama',
      modelOverride: null,
    });
  });

  it('drops from the configuration’s list the models no client serves, and their empty group', async () => {
    adminConfig.providerModels = {
      OpenRouter: [{ value: 'openai/gpt-4o', label: 'GPT-4o' }],
      Anthropic: [{ value: 'claude-3-opus-20240229', label: 'Claude 3 Opus' }],
    };
    const user = userEvent.setup();
    renderPage();

    await user.click(screen.getByRole('button', { name: /advanced options/i }));
    await user.click(screen.getByRole('combobox', { name: 'Provider' }));

    const options = await screen.findAllByRole('option');
    expect(options.map(option => option.textContent)).toEqual(['Agent default', 'OpenRouter']);
  });
});
