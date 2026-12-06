/**
 * Adapter: ChatMessageItem → ChatMessageProps.
 *
 * Bridges the ChatMessageList state shape (ChatMessageItem) with the
 * <ChatMessage> atom's prop shape. See
 * docs/development/chat-message-api-compatibility.md for the field-by-field
 * mapping rationale (Phase A.0 spike report for Issue #292).
 *
 * Mapping strategy: Option ε — partial composition.
 * - Pass role, content, timestamp, feedback state via adapter
 * - Do NOT pass citations (kept in orchestrator as RuleSourceCard to
 *   preserve RAG copyright tier handling — citation types are incompatible)
 * - Do NOT pass confidence (not available in ChatMessageItem)
 * - avatar.fallback hardcoded to 'U' for user messages
 * - #4202: an assistant answer gets a `body` that renders its Markdown (AssistantMarkdown); a user
 *   message gets none, so its content stays literal text
 */

import { createElement } from 'react';

import { AssistantMarkdown } from '@/components/chat/shared/AssistantMarkdown';
import type { ChatMessageProps } from '@/components/ui/meeple/chat-message';
import type { FeedbackValue } from '@/components/ui/meeple/feedback-buttons';

import type { ChatMessageItem } from '../ChatMessageList';

export interface ToChatMessagePropsContext {
  /** Current feedback value for this message (from feedbackMap) */
  feedback: FeedbackValue;
  /** Whether feedback submission is in-flight for this message */
  isFeedbackLoading: boolean;
  /** Whether feedback buttons should be visible (gameId && threadId truthy) */
  showFeedback: boolean;
  /** Curried feedback handler with messageId already bound */
  onFeedbackChange: (value: FeedbackValue, comment?: string) => Promise<void>;
  /**
   * Render the typing indicator instead of the message body. Used for the
   * assistant placeholder bubble between optimistic append and the first
   * token arrival on the qaStream path (which doesn't drive
   * `streamState.currentAnswer`).
   */
  isTyping?: boolean;
}

export function toChatMessageProps(
  item: ChatMessageItem,
  ctx: ToChatMessagePropsContext
): ChatMessageProps {
  const base: ChatMessageProps = {
    role: item.role,
    content: item.content,
    timestamp: item.timestamp,
    feedback: ctx.feedback,
    isFeedbackLoading: ctx.isFeedbackLoading,
    showFeedback: ctx.showFeedback,
    onFeedbackChange: ctx.onFeedbackChange,
    isTyping: ctx.isTyping ?? false,
  };

  if (item.role === 'user') {
    base.avatar = { fallback: 'U' };
  } else {
    base.body = createElement(AssistantMarkdown, { content: item.content });
  }

  // NOTE: citations deliberately NOT passed — kept outside as <RuleSourceCard>
  // NOTE: confidence not yet available from ChatMessageItem

  return base;
}
