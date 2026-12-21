/**
 * «Le tue conversazioni»: lo schema dell'elenco (#5367, tappa 3 di #5297, compito D3, K10).
 *
 * Il server manda il gioco di una riga con `isPrivate` (`GET /api/v1/chat-threads/conversations`, A9); il client lo
 * legge come un `ChatGameRef`, con `kind`, perché è quello che chiedono gli indirizzi della chat. La tinta è un nome
 * dell'elenco chiuso: un nome che il client non conosce vale null, e la riga resta.
 */

import { describe, expect, it } from 'vitest';

import { ConversationListSchema, ConversationSummarySchema } from '../chat-conversations.schemas';

const THREAD_ID = '1a2b3c4d-5e6f-4a1b-9c2d-3e4f5a6b7c8d';
const GAME_ID = '81cc97e4-f148-fb7b-db36-bf700d1f4561';

function row(game: Record<string, unknown> = {}, extra: Record<string, unknown> = {}) {
  return {
    id: THREAD_ID,
    title: null,
    firstQuestion: 'Quante carte si pescano?',
    lastMessageAt: '2026-12-14T13:20:00Z',
    game: {
      id: GAME_ID,
      isPrivate: false,
      title: 'Porto Ventoso',
      tint: 'Petrolio',
      coverUrl: 'https://cdn.example.com/porto.webp',
      ...game,
    },
    ...extra,
  };
}

describe('ConversationSummarySchema', () => {
  it('schema: isPrivate diventa kind; una tinta sconosciuta vale null; senza isPrivate si rifiuta', () => {
    expect(ConversationSummarySchema.parse(row())).toEqual({
      id: THREAD_ID,
      title: null,
      firstQuestion: 'Quante carte si pescano?',
      lastMessageAt: '2026-12-14T13:20:00Z',
      game: {
        kind: 'catalog',
        id: GAME_ID,
        title: 'Porto Ventoso',
        tint: 'Petrolio',
        coverUrl: 'https://cdn.example.com/porto.webp',
      },
    });

    expect(ConversationSummarySchema.parse(row({ isPrivate: true })).game.kind).toBe('private');
    expect(ConversationSummarySchema.parse(row({ tint: 'Arcobaleno' })).game.tint).toBeNull();
    expect(ConversationSummarySchema.parse(row({ tint: null })).game.tint).toBeNull();

    const { isPrivate: _isPrivate, ...gameWithoutIsPrivate } = row().game;
    const withoutIsPrivate = { ...row(), game: gameWithoutIsPrivate };
    expect(ConversationSummarySchema.safeParse(withoutIsPrivate).success).toBe(false);
  });

  it('una copertina vuota vale assente', () => {
    expect(ConversationSummarySchema.parse(row({ coverUrl: '' })).game.coverUrl).toBeNull();
    expect(ConversationSummarySchema.parse(row({ coverUrl: '  ' })).game.coverUrl).toBeNull();
    expect(ConversationSummarySchema.parse(row({ coverUrl: null })).game.coverUrl).toBeNull();
  });
});

describe('ConversationListSchema', () => {
  it('l’elenco porta le righe, il totale e la pagina servita', () => {
    const list = ConversationListSchema.parse({
      items: [row(), row({ isPrivate: true })],
      totalCount: 7,
      page: 1,
      pageSize: 50,
    });

    expect(list.items.map(item => item.game.kind)).toEqual(['catalog', 'private']);
    expect(list).toMatchObject({ totalCount: 7, page: 1, pageSize: 50 });
  });
});
