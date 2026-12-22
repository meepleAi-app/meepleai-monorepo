/**
 * #5462 — the debug panel shows the text as the playground composed it. On its way to any provider other than the local
 * Ollama (#5466: DeepSeek too, not only OpenRouter) the gateway replaces emails, phone numbers, tax codes and card-like
 * numbers, so where the panel shows text that goes to the model, it says that the model may receive something else.
 *
 * #5471 — the note names what `PiiDetector` replaces, IBANs and VAT numbers included, and says that names and
 * addresses pass: redacted does not mean anonymous.
 */
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';

import type { ApiTrace } from '@/lib/agent/playground-sse-parser';

import { DebugPanelAgentConfig } from '../DebugPanelAgentConfig';
import { DebugPanelDataFlow } from '../DebugPanelDataFlow';
import { DebugPanelNetwork } from '../DebugPanelNetwork';
import { PreRedactionNote } from '../PreRedactionNote';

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

describe('the note says what is replaced and what is not (#5471)', () => {
  it('names every category the gateway replaces', () => {
    render(<PreRedactionNote />);
    const note = screen.getByText(NOTE).textContent ?? '';

    for (const category of [
      /emails/,
      /phone numbers/,
      /tax codes/,
      /VAT numbers/,
      /IBANs/,
      /card numbers/,
    ]) {
      expect(note).toMatch(category);
    }
  });

  it('says that names and addresses pass unchanged, and numbers in other formats can, in whole or in part', () => {
    render(<PreRedactionNote />);

    expect(screen.getByText(NOTE).textContent).toMatch(
      /names and addresses pass unchanged, and so can numbers written in other formats, in whole or in part/i
    );
  });

  it('limits the cards to those of the major networks, which is what the first-digit check keeps', () => {
    render(<PreRedactionNote />);

    expect(screen.getByText(NOTE).textContent).toMatch(
      /card numbers of the major networks that pass their check digit/
    );
  });

  it('says the redaction applies to every provider but the local Ollama, not only to OpenRouter (#5466)', () => {
    render(<PreRedactionNote />);
    const note = screen.getByText(NOTE).textContent ?? '';

    expect(note).toMatch(/on its way to any provider other than the local Ollama/);
    expect(note).not.toMatch(/OpenRouter/);
  });

  it('no longer limits the phones to those starting with + or 0, now that mobiles need no prefix', () => {
    render(<PreRedactionNote />);

    expect(screen.getByText(NOTE).textContent).not.toMatch(/starting with \+ or 0/);
  });
});
