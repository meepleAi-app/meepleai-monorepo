/**
 * Il titolo di una conversazione (#5367, tappa 3 di #5297, compito C2, K11).
 *
 * Una regola sola, provata qui: la testata della chat, la riga di «Le tue conversazioni» e la voce dell'hub la
 * chiamano, e nessuna la riscrive.
 */

import { describe, expect, it } from 'vitest';

import { NEW_CONVERSATION_TITLE, conversationTitle } from '../conversation-title';

describe('conversationTitle', () => {
  it('il titolo dato con Rinomina vince sulla prima domanda', () => {
    expect(conversationTitle({ title: 'Il faro e la stiva', firstQuestion: 'Q' })).toBe(
      'Il faro e la stiva'
    );
  });

  it('senza titolo, o con un titolo di soli spazi, vale la prima domanda, senza spazi ai bordi', () => {
    expect(conversationTitle({ title: null, firstQuestion: ' Quante carte? ' })).toBe(
      'Quante carte?'
    );
    expect(conversationTitle({ title: '   ', firstQuestion: ' Quante carte? ' })).toBe(
      'Quante carte?'
    );
  });

  it('il titolo non porta spazi ai bordi', () => {
    expect(conversationTitle({ title: '  Il faro  ', firstQuestion: 'Q' })).toBe('Il faro');
  });

  it('senza titolo e senza prima domanda, o con valori di soli spazi, è «Nuova conversazione»', () => {
    expect(conversationTitle({ title: null, firstQuestion: null })).toBe('Nuova conversazione');
    expect(conversationTitle({ title: ' ', firstQuestion: '\n\t ' })).toBe(NEW_CONVERSATION_TITLE);
    expect(NEW_CONVERSATION_TITLE).toBe('Nuova conversazione');
  });
});
