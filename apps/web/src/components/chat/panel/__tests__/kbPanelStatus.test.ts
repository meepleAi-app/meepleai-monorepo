/**
 * #5248 — lo stato della KB che il pannello della chat mostra, dallo stato live letto dal server.
 */

import { describe, expect, it } from 'vitest';

import type { KnowledgeBaseStatus } from '@/lib/api/schemas/knowledge-base.schemas';

import { kbPanelStatus, kbStatusLabel } from '../kbPanelStatus';

function data(status: KnowledgeBaseStatus['status'], totalChunks: number): KnowledgeBaseStatus {
  return {
    status,
    progress: status === 'Completed' ? 100 : 50,
    totalChunks,
    processedChunks: totalChunks,
  };
}

describe('kbPanelStatus (#5248)', () => {
  it.each([
    ['Completed con chunk', data('Completed', 120), 'ready'],
    ['Completed con 0 chunk', data('Completed', 0), 'no-index'],
    ['Failed', data('Failed', 0), 'failed'],
    ['Pending', data('Pending', 0), 'indexing'],
    ['Extracting', data('Extracting', 0), 'indexing'],
    ['Chunking', data('Chunking', 40), 'indexing'],
    ['Embedding', data('Embedding', 40), 'indexing'],
  ] as const)('%s → %s', (_case, live, expected) => {
    expect(kbPanelStatus({ data: live, error: null, isNotFound: false })).toBe(expected);
  });

  it('Pending on a game with no PDF is a KB with no index, not one being indexed', () => {
    const live = { data: data('Pending', 0), error: null, isNotFound: false };

    expect(kbPanelStatus(live, 0)).toBe('no-index');
    expect(kbPanelStatus(live, 1)).toBe('indexing');
    expect(kbPanelStatus(live)).toBe('indexing');
  });

  it('a status the server did not find (404) is unknown, not ready', () => {
    expect(kbPanelStatus({ data: null, error: null, isNotFound: true })).toBe('unknown');
  });

  it('a status that could not be read is unknown', () => {
    expect(kbPanelStatus({ data: null, error: new Error('HTTP 500'), isNotFound: false })).toBe(
      'unknown'
    );
  });

  it('a status not read yet is loading: neither ready nor indexing', () => {
    expect(kbPanelStatus({ data: null, error: null, isNotFound: false })).toBe('loading');
  });

  it('data read wins over an error of an earlier read', () => {
    expect(
      kbPanelStatus({
        data: data('Completed', 10),
        error: new Error('HTTP 500'),
        isNotFound: false,
      })
    ).toBe('ready');
  });

  it.each([
    ['ready', 'KB pronta'],
    ['no-index', 'KB senza indice'],
    ['failed', 'KB in errore'],
    ['indexing', 'KB in indicizzazione'],
    ['unknown', 'Stato della KB sconosciuto'],
    ['loading', 'Stato della KB in caricamento'],
  ] as const)('the label of %s is «%s»', (status, label) => {
    expect(kbStatusLabel(status)).toBe(label);
  });
});
