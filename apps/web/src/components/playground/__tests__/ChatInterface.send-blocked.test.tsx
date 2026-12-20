/**
 * #5423 — the chat checks before it sends. It used to clear the field and add the user's message, and only then the
 * page refused an override over the limit: the text was gone and a question without an answer stayed in the chat (and
 * in the export).
 */
import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { toast } from 'sonner';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import { usePlaygroundStore } from '@/stores/playground-store';

import { ChatInterface } from '../ChatInterface';

vi.mock('sonner', () => ({ toast: { success: vi.fn(), error: vi.fn() } }));

const REASON = 'The system message is 10001 characters, over the 10000 an agent prompt can have.';

function field(): HTMLTextAreaElement {
  return screen.getByPlaceholderText(/type your message/i) as HTMLTextAreaElement;
}

beforeEach(() => {
  localStorage.clear();
  act(() => {
    usePlaygroundStore.setState({ messages: [], isStreaming: false, followUpQuestions: [] });
  });
  vi.mocked(toast.error).mockClear();
});

describe('ChatInterface with a reason not to send', () => {
  it('keeps the text, adds no message, and says why', async () => {
    const onSendMessage = vi.fn().mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(
      <ChatInterface
        agentId="agent-referee"
        onSendMessage={onSendMessage}
        sendBlockedReason={REASON}
      />
    );

    await user.type(field(), 'Who goes first?{Enter}');

    expect(onSendMessage).not.toHaveBeenCalled();
    expect(field().value).toBe('Who goes first?');
    expect(usePlaygroundStore.getState().messages).toEqual([]);
    expect(toast.error).toHaveBeenCalledWith(REASON);
  });

  it('does not send a follow-up either', async () => {
    act(() => usePlaygroundStore.setState({ followUpQuestions: ['Who wins a tie?'] }));
    const onSendMessage = vi.fn().mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(
      <ChatInterface
        agentId="agent-referee"
        onSendMessage={onSendMessage}
        sendBlockedReason={REASON}
      />
    );

    await user.click(screen.getByRole('button', { name: 'Who wins a tie?' }));

    expect(onSendMessage).not.toHaveBeenCalled();
    expect(usePlaygroundStore.getState().messages).toEqual([]);
    expect(toast.error).toHaveBeenCalledWith(REASON);
  });

  it('without one, sends and clears the field', async () => {
    const onSendMessage = vi.fn().mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(
      <ChatInterface
        agentId="agent-referee"
        onSendMessage={onSendMessage}
        sendBlockedReason={null}
      />
    );

    await user.type(field(), 'Who goes first?{Enter}');

    expect(onSendMessage).toHaveBeenCalledWith('Who goes first?');
    expect(field().value).toBe('');
    expect(usePlaygroundStore.getState().messages).toHaveLength(1);
    expect(toast.error).not.toHaveBeenCalled();
  });
});
