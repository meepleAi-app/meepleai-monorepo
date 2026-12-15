/**
 * Cosa mostra la chat di un thread (#5367, tappa 3 di #5297, compito C11, K11).
 *
 * Un messaggio cancellato resta nel thread con `isDeleted` vero (#5315): la chat non lo mostra, e non conta né come
 * prima domanda né come ultima risposta. Il titolo della testata segue la regola di `conversationTitle` (C2): qui si
 * prova solo quale domanda le arriva.
 */

import { describe, expect, it } from 'vitest';

import type { ChatThreadDto, ChatThreadMessageDto } from '@/lib/api/schemas/chat.schemas';
import type { PdfDocumentDto } from '@/lib/api/schemas/pdf.schemas';

import {
  lastAssistantMessage,
  questionBefore,
  referenceNames,
  threadHeaderTitle,
  visibleMessages,
} from '../thread-view';

function message(
  role: 'user' | 'assistant',
  content: string,
  extra: Partial<ChatThreadMessageDto> = {}
): ChatThreadMessageDto {
  return {
    role,
    content,
    timestamp: '2026-12-14T10:00:00Z',
    backendMessageId: undefined,
    references: [],
    ...extra,
  };
}

function thread(
  messages: ChatThreadMessageDto[],
  extra: Partial<ChatThreadDto> = {}
): ChatThreadDto {
  return {
    id: 't1',
    gameId: 'g1',
    privateGameId: null,
    title: null,
    createdAt: '2026-12-14T09:00:00Z',
    lastMessageAt: '2026-12-14T10:00:00Z',
    messageCount: messages.length,
    messages,
    ...extra,
  };
}

describe('visibleMessages', () => {
  it('i messaggi del thread senza i cancellati, nel loro ordine; senza thread nessuno', () => {
    const first = message('user', 'Quante carte?');
    const answer = message('assistant', 'Cinque.');
    const deleted = message('user', 'Cancellata', { isDeleted: true });

    expect(visibleMessages(thread([first, deleted, answer]))).toEqual([first, answer]);
    expect(visibleMessages(null)).toEqual([]);
  });
});

describe('threadHeaderTitle', () => {
  it('threadHeaderTitle: la prima domanda visibile, e senza messaggi la domanda in attesa', () => {
    const messages = [
      message('user', 'Cancellata', { isDeleted: true }),
      message('assistant', 'Risposta'),
      message('user', 'Quante carte si pescano?'),
      message('user', 'E dopo?'),
    ];

    // La prima domanda visibile, anche con una domanda in attesa.
    expect(threadHeaderTitle(thread(messages), 'In attesa')).toBe('Quante carte si pescano?');
    // Il titolo dato con «Rinomina» vince: è la regola di conversationTitle.
    expect(threadHeaderTitle(thread(messages, { title: 'Il faro' }), null)).toBe('Il faro');
    // Senza messaggi visibili, la domanda appena inviata.
    expect(threadHeaderTitle(null, 'Quante carte?')).toBe('Quante carte?');
    expect(
      threadHeaderTitle(thread([message('user', 'Via', { isDeleted: true })]), 'Quante carte?')
    ).toBe('Quante carte?');
    // Né domanda né titolo.
    expect(threadHeaderTitle(null, null)).toBe('Nuova conversazione');
  });
});

describe('lastAssistantMessage', () => {
  it("l'ultima risposta visibile; null senza risposte", () => {
    const kept = message('assistant', 'Cinque.');
    const deletedAnswer = message('assistant', 'Tolta', { isDeleted: true });

    expect(
      lastAssistantMessage(thread([message('user', 'q'), kept, message('user', 'E dopo?')]))
    ).toBe(kept);
    expect(lastAssistantMessage(thread([message('user', 'q'), kept, deletedAnswer]))).toBe(kept);
    expect(lastAssistantMessage(thread([message('user', 'q')]))).toBeNull();
    expect(lastAssistantMessage(null)).toBeNull();
  });
});

describe('questionBefore', () => {
  it('la domanda visibile più vicina prima della risposta; null se la risposta non c’è o nessuna domanda la precede', () => {
    const messages = [
      message('user', 'Prima domanda', { backendMessageId: 'm1' }),
      message('assistant', 'Prima risposta', { backendMessageId: 'm2' }),
      message('user', 'Seconda domanda', { backendMessageId: 'm3' }),
      message('user', 'Cancellata', { backendMessageId: 'm4', isDeleted: true }),
      message('assistant', 'Seconda risposta', { backendMessageId: 'm5' }),
    ];

    expect(questionBefore(thread(messages), 'm5')).toBe('Seconda domanda');
    expect(questionBefore(thread(messages), 'm2')).toBe('Prima domanda');
    expect(questionBefore(thread(messages), 'm9')).toBeNull();
    expect(questionBefore(thread(messages), null)).toBeNull();
    expect(questionBefore(thread(messages.slice(1)), 'm2')).toBeNull();
    expect(questionBefore(null, 'm5')).toBeNull();
  });
});

describe('referenceNames', () => {
  it('referenceNames: dall’id del PDF al suo fileName', () => {
    const documents = [
      { id: 'p1', fileName: 'Regolamento (IT).pdf' },
      { id: 'p2', fileName: 'Appendice carte.pdf' },
    ] as PdfDocumentDto[];

    const names = referenceNames(documents);

    expect(names.get('p1')).toBe('Regolamento (IT).pdf');
    expect(names.get('p2')).toBe('Appendice carte.pdf');
    expect(names.size).toBe(2);
    // I PDF non ancora letti: nessun nome.
    expect(referenceNames(undefined).size).toBe(0);
  });
});
