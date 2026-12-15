/**
 * #5248 / #5280 — lo stato della KB di un gioco, dallo stato live letto dal server.
 *
 * Il modulo è nato come `kbPanelStatus` del pannello laterale della chat (#5367 D7: il pannello non c'è più). I casi
 * sono quelli di allora, senza le etichette del pannello.
 */

import { describe, expect, it } from 'vitest';

import type { KnowledgeBaseStatus } from '@/lib/api/schemas/knowledge-base.schemas';
import { kbReadiness } from '@/lib/games/kb-readiness';

function data(status: KnowledgeBaseStatus['status'], totalChunks: number): KnowledgeBaseStatus {
  return {
    status,
    progress: status === 'Completed' ? 100 : 50,
    totalChunks,
    processedChunks: totalChunks,
  };
}

describe('kbReadiness (#5248)', () => {
  it.each([
    ['Completed con chunk', data('Completed', 120), 'ready'],
    ['Completed con 0 chunk', data('Completed', 0), 'no-index'],
    ['Failed', data('Failed', 0), 'failed'],
    ['Pending', data('Pending', 0), 'indexing'],
    ['Extracting', data('Extracting', 0), 'indexing'],
    ['Chunking', data('Chunking', 40), 'indexing'],
    ['Embedding', data('Embedding', 40), 'indexing'],
  ] as const)('%s → %s', (_case, live, expected) => {
    expect(kbReadiness({ data: live, error: null, isNotFound: false })).toBe(expected);
  });

  it('Pending on a game with no PDF is a KB with no index, not one being indexed', () => {
    const live = { data: data('Pending', 0), error: null, isNotFound: false };

    expect(kbReadiness(live, 0)).toBe('no-index');
    expect(kbReadiness(live, 1)).toBe('indexing');
    expect(kbReadiness(live)).toBe('indexing');
  });

  it('a status the server did not find (404) is unknown, not ready', () => {
    expect(kbReadiness({ data: null, error: null, isNotFound: true })).toBe('unknown');
  });

  it('a status that could not be read is unknown', () => {
    expect(kbReadiness({ data: null, error: new Error('HTTP 500'), isNotFound: false })).toBe(
      'unknown'
    );
  });

  it('a status not read yet is loading: neither ready nor indexing', () => {
    expect(kbReadiness({ data: null, error: null, isNotFound: false })).toBe('loading');
  });

  it('data read wins over an error of an earlier read', () => {
    expect(
      kbReadiness({
        data: data('Completed', 10),
        error: new Error('HTTP 500'),
        isNotFound: false,
      })
    ).toBe('ready');
  });

  describe('with the readiness of the answers (#5280)', () => {
    function withReadiness(
      status: KnowledgeBaseStatus['status'],
      readinessErrorCode: string | null,
      indexedDocumentCount: number
    ) {
      return {
        data: { ...data(status, 0), readinessErrorCode, indexedDocumentCount },
        error: null,
        isNotFound: false,
      };
    }

    it.each([
      [
        'another user’s upload mid-way, a readable index',
        withReadiness('Embedding', null, 1),
        'ready',
      ],
      ['my upload in progress', withReadiness('Completed', 'DOCUMENT_PROCESSING', 1), 'indexing'],
      ['every PDF I read failed', withReadiness('Embedding', 'DOCUMENTS_FAILED', 0), 'failed'],
      ['nothing in progress, no readable index', withReadiness('Pending', null, 0), 'no-index'],
      [
        'a code this client does not know',
        withReadiness('Embedding', 'SOMETHING_NEW', 1),
        'indexing',
      ],
    ] as const)('%s → %s', (_case, live, expected) => {
      expect(kbReadiness(live)).toBe(expected);
    });
  });
});
