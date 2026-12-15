import type { KnowledgeBaseStatus } from '@/lib/api/schemas/knowledge-base.schemas';

/**
 * #5248: the state of a game's KB. `no-index` is a KB whose processing ended without a chunk; `unknown` a state the
 * server did not find or could not give; `loading` one not read yet.
 */
export type KbReadiness = 'ready' | 'no-index' | 'failed' | 'indexing' | 'unknown' | 'loading';

/** What `useEmbeddingStatus` read about a game's KB. */
export interface LiveKbStatus {
  data: KnowledgeBaseStatus | null;
  error: Error | null;
  isNotFound: boolean;
}

/**
 * #5248: the state of a game's KB, from the state read live and, when known, the PDFs linked to the game.
 *
 * It used to say «ready» for a KB whose processing ended without a chunk, and «indexing» for one the server did not
 * find, one that failed, and one not read yet. A KB answers only if it has chunks.
 */
export function kbReadiness(live: LiveKbStatus, documentCount?: number): KbReadiness {
  if (live.data) {
    const fromReadiness = fromAnswersReadiness(live.data);
    if (fromReadiness) return fromReadiness;
    switch (live.data.status) {
      case 'Completed':
        return live.data.totalChunks > 0 ? 'ready' : 'no-index';
      case 'Failed':
        return 'failed';
      case 'Pending':
        // A game with no PDF is «Pending» too, and it would read «indexing» for ever.
        return documentCount === 0 ? 'no-index' : 'indexing';
      default:
        return 'indexing';
    }
  }
  if (live.error || live.isNotFound) return 'unknown';
  return 'loading';
}

/**
 * #5280: what the game's answers can read now, when the server says it (`readinessErrorCode` and
 * `indexedDocumentCount`, the rules the answers use). `status` is the most recent PDF's: another user's private upload,
 * mid-way, made the KB read «indexing» for a game that answered, and with the polling now stopping it would stay so.
 * A server before #5280, or a code this client does not know, falls back to `status`.
 */
function fromAnswersReadiness(data: KnowledgeBaseStatus): KbReadiness | null {
  const { readinessErrorCode: code, indexedDocumentCount: indexed } = data;
  if (code === undefined || indexed === undefined) return null;
  if (code === 'DOCUMENT_PROCESSING') return 'indexing';
  if (code === 'DOCUMENTS_FAILED') return 'failed';
  if (code !== null) return null;
  return indexed > 0 ? 'ready' : 'no-index';
}
