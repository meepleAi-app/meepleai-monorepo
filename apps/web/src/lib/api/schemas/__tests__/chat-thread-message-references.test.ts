/**
 * #5367 (D2) — dove, nel manuale, nasce una risposta.
 *
 * Il backend manda su ogni messaggio del thread `references: [{ pdfId, page|null }]`: solo un puntatore, mai il testo
 * del manuale. Un messaggio che non ne ha non porta la chiave, o la porta nulla. Lo schema la legge sempre come una
 * lista, e un riferimento rotto non fa fallire il thread: cade da solo, e gli altri restano.
 */

import { describe, expect, it } from 'vitest';

import { ChatThreadDtoSchema } from '../chat.schemas';

const UUID_A = '6f1c2a3b-4d5e-4f60-8a71-b2c3d4e5f607';
const UUID_B = '7a2d3b4c-5e6f-4a71-9b82-c3d4e5f6a718';

function thread(message: Record<string, unknown>) {
  return {
    id: '1a2b3c4d-5e6f-4a1b-9c2d-3e4f5a6b7c8d',
    gameId: '2b3c4d5e-6f7a-4b2c-8d3e-4f5a6b7c8d9e',
    title: 'Catan',
    createdAt: '2026-10-12T08:00:00Z',
    lastMessageAt: '2026-10-12T08:01:00Z',
    messageCount: 1,
    messages: [
      {
        content: 'Cinque carte.',
        role: 'assistant',
        timestamp: '2026-10-12T08:01:00Z',
        ...message,
      },
    ],
  };
}

describe('ChatThreadDtoSchema — manual references (#5367)', () => {
  it('legge i riferimenti di una risposta', () => {
    const references = [
      { pdfId: UUID_A, page: 14 },
      { pdfId: UUID_B, page: null },
    ];

    const parsed = ChatThreadDtoSchema.parse(thread({ references }));

    expect(parsed.messages[0].references).toEqual(references);
  });

  it.each([
    ['senza il campo', {}],
    ['col campo null', { references: null }],
    ['con una lista vuota', { references: [] }],
  ])('un messaggio %s ha riferimenti vuoti', (_case, fields) => {
    const parsed = ChatThreadDtoSchema.parse(thread(fields));

    expect(parsed.messages[0].references).toEqual([]);
  });

  it('scarta un riferimento rotto e tiene gli altri', () => {
    const result = ChatThreadDtoSchema.safeParse(
      thread({
        references: [
          // l'id di un documento vettoriale, non di un PDF
          { pdfId: 'vec-1', page: 3 },
          // una pagina che non esiste
          { pdfId: UUID_A, page: 0 },
          { pdfId: UUID_B, page: 2 },
        ],
      })
    );

    expect(result.success).toBe(true);
    expect(result.data?.messages[0].references).toEqual([{ pdfId: UUID_B, page: 2 }]);
  });

  it.each([
    ['un elemento che non è un oggetto', 'pagina 9'],
    ['un elemento null', null],
    ['senza la chiave page', { pdfId: UUID_A }],
    ['con una pagina frazionaria', { pdfId: UUID_A, page: 1.5 }],
  ])('scarta %s', (_case, broken) => {
    const parsed = ChatThreadDtoSchema.parse(
      thread({ references: [broken, { pdfId: UUID_B, page: 2 }] })
    );

    expect(parsed.messages[0].references).toEqual([{ pdfId: UUID_B, page: 2 }]);
  });

  it('non tiene i campi in più di un riferimento: il testo del manuale non passa di qui', () => {
    const parsed = ChatThreadDtoSchema.parse(
      thread({ references: [{ pdfId: UUID_A, page: 4, text: 'Il testo del manuale.' }] })
    );

    expect(parsed.messages[0].references).toEqual([{ pdfId: UUID_A, page: 4 }]);
  });
});
