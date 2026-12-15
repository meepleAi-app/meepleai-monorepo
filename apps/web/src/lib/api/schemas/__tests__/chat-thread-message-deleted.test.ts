/**
 * #5315 — un messaggio di chat cancellato.
 *
 * Il backend tiene il messaggio cancellato nel thread, con il suo testo, e lo dice con `isDeleted`
 * (`ChatMessageDto.IsDeleted`). Lo schema non lo leggeva: il campo dà il tipo a `ChatThreadMessageDto`
 * e tiene il flag nelle letture che passano dallo schema (`getThreadById`, `addMessage`…), dove il
 * parsing lo toglieva.
 *
 * Da #5367 anche `getThreadsByGame` passa dallo schema, quindi il flag arriva a `toGameQuestions` da qui
 * (prima la lista non era validata e il JSON del server passava così com'era). Il filtro di «Le tue
 * domande» sui messaggi cancellati è provato in `hooks/queries/__tests__/useGameQuestions.test.tsx`.
 */

import { describe, expect, it } from 'vitest';

import { ChatThreadDtoSchema } from '../chat.schemas';

function thread(message: Record<string, unknown>) {
  return {
    id: '1a2b3c4d-5e6f-4a1b-9c2d-3e4f5a6b7c8d',
    gameId: '2b3c4d5e-6f7a-4b2c-8d3e-4f5a6b7c8d9e',
    title: 'Catan',
    createdAt: '2026-10-12T08:00:00Z',
    lastMessageAt: '2026-10-12T08:01:00Z',
    messageCount: 1,
    messages: [
      { content: 'Chi inizia?', role: 'user', timestamp: '2026-10-12T08:01:00Z', ...message },
    ],
  };
}

describe('ChatThreadDtoSchema — deleted message (#5315)', () => {
  it('keeps the flag of a deleted message', () => {
    const parsed = ChatThreadDtoSchema.parse(thread({ isDeleted: true }));

    expect(parsed.messages[0].isDeleted).toBe(true);
  });

  it('keeps the flag of a message not deleted', () => {
    const parsed = ChatThreadDtoSchema.parse(thread({ isDeleted: false }));

    expect(parsed.messages[0].isDeleted).toBe(false);
  });

  it('reads a message without the flag', () => {
    const parsed = ChatThreadDtoSchema.parse(thread({}));

    expect(parsed.messages[0].isDeleted).toBeUndefined();
  });
});
