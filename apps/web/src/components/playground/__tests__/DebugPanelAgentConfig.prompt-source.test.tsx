/**
 * #5423 — the debug panel says where the system prompt came from. With an override it used to read like the agent's
 * template ("1 prompt"), and nothing told the two apart.
 */
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import type { PromptTemplateInfo } from '@/lib/agent/playground-sse-parser';

import { DebugPanelAgentConfig } from '../DebugPanelAgentConfig';

function renderWith(source: PromptTemplateInfo['source']) {
  render(
    <DebugPanelAgentConfig
      agentConfig={null}
      activeStrategy="SingleModel"
      strategyInfo={null}
      resolvedSystemPrompt={null}
      promptTemplateInfo={{ role: 'system', promptCount: 1, lastModified: null, source }}
      tierInfo={null}
    />
  );
}

describe('DebugPanelAgentConfig — the system prompt’s source', () => {
  it.each([
    ['override', 'System message override'],
    ['agent', "Agent's template"],
    ['fallback', 'Fallback (name and description)'],
  ] as const)('names the source %s', (source, label) => {
    renderWith(source);

    expect(screen.getByText('Source')).toBeInTheDocument();
    expect(screen.getByText(label)).toBeInTheDocument();
  });

  it('shows no source when the API sends none', () => {
    renderWith(undefined);

    expect(screen.queryByText('Source')).not.toBeInTheDocument();
  });
});
