/**
 * #5462 — the debug panel shows the text as the playground composed it. On its way to OpenRouter the gateway replaces
 * emails, phone numbers, tax codes and card-like numbers, so where the panel shows text that goes to the model, it says
 * that the model may receive something else.
 */
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import type { ApiTrace } from '@/lib/agent/playground-sse-parser';

import { DebugPanelAgentConfig } from '../DebugPanelAgentConfig';
import { DebugPanelDataFlow } from '../DebugPanelDataFlow';
import { DebugPanelNetwork } from '../DebugPanelNetwork';

const NOTE = /before personal-data redaction/i;

function trace(service: ApiTrace['service']): ApiTrace {
  return {
    service,
    method: 'POST',
    url: '/x',
    requestSizeBytes: 10,
    responseSizeBytes: 10,
    statusCode: 200,
    latencyMs: 5,
    detail: null,
    requestPreview: 'Scrivimi a mario.rossi@example.com',
    responsePreview: null,
  };
}

describe('the debug panel says its text is shown before personal-data redaction', () => {
  it('under the system prompt', () => {
    render(
      <DebugPanelAgentConfig
        agentConfig={null}
        activeStrategy="SingleModel"
        strategyInfo={null}
        resolvedSystemPrompt="I reclami vanno a mario.rossi@example.com."
        promptTemplateInfo={null}
        tierInfo={null}
      />
    );

    expect(screen.getByText(NOTE)).toBeInTheDocument();
  });

  it('under the request preview of a call to the model', async () => {
    render(<DebugPanelNetwork apiTraces={[trace('llm')]} />);

    await userEvent.click(screen.getByRole('button'));

    expect(screen.getByText('Request preview:')).toBeInTheDocument();
    expect(screen.getByText(NOTE)).toBeInTheDocument();
  });

  it('not under the request preview of a vector search, which stays local', async () => {
    render(<DebugPanelNetwork apiTraces={[trace('vector_search')]} />);

    await userEvent.click(screen.getByRole('button'));

    expect(screen.getByText('Request preview:')).toBeInTheDocument();
    expect(screen.queryByText(NOTE)).not.toBeInTheDocument();
  });

  it('above the data flow, whose steps carry previews of the prompt', () => {
    render(
      <DebugPanelDataFlow
        dataFlowSteps={[
          {
            stepName: 'LLM Request',
            stepType: 'llm',
            summary: 's',
            details: { contextPreview: 'x' },
          },
        ]}
        tomacLayers={[]}
      />
    );

    expect(screen.getByText(NOTE)).toBeInTheDocument();
  });
});
