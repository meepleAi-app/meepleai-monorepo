/**
 * #5387 — a list that failed is not an empty list.
 *
 * The tab said "No scenarios yet" whenever the list query failed: one stored scenario the schema refused hid all of
 * the agent's scenarios, and the admin was invited to create them again.
 */
import { QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { makeQueryClient } from '@/lib/queryClient';

const getAll = vi.fn();

vi.mock('@/lib/api/playground-scenarios.api', () => ({
  playgroundScenariosApi: {
    getAll: (...args: unknown[]) => getAll(...args),
    create: vi.fn(),
    update: vi.fn(),
    delete: vi.fn(),
  },
}));

const { ScenarioManager } = await import('../ScenarioManager');

function renderManager() {
  return render(
    <QueryClientProvider client={makeQueryClient()}>
      <ScenarioManager
        agentDefinitionId="00000000-0000-0000-0000-0000000005a1"
        onRunScenario={vi.fn()}
      />
    </QueryClientProvider>
  );
}

describe('ScenarioManager (#5387)', () => {
  beforeEach(() => {
    getAll.mockReset();
  });

  it('says the list failed, and why, instead of "No scenarios yet"', async () => {
    getAll.mockRejectedValue(new Error('Invalid response from the API'));

    renderManager();

    expect(await screen.findByRole('alert', {}, { timeout: 4000 })).toHaveTextContent(
      'Could not load the scenarios: Invalid response from the API'
    );
    expect(screen.queryByText(/No scenarios yet/)).not.toBeInTheDocument();
  });

  it('still says "No scenarios yet" for an agent that has none', async () => {
    getAll.mockResolvedValue([]);

    renderManager();

    expect(await screen.findByText(/No scenarios yet/)).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});
