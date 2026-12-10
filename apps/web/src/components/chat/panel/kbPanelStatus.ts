import type { KnowledgeBaseStatus } from '@/lib/api/schemas/knowledge-base.schemas';
import type { ChatKbStatus } from '@/lib/stores/chat-panel-store';

/** What `useEmbeddingStatus` read about a game's KB. */
export interface LiveKbStatus {
  data: KnowledgeBaseStatus | null;
  error: Error | null;
  isNotFound: boolean;
}

/**
 * #5248: the state of a game's KB as the chat panel shows it, from the state read live and, when known, the PDFs
 * linked to the game.
 *
 * The panel used to say «ready» for a KB whose processing ended without a chunk, and «indexing» for one the server did
 * not find, one that failed, and one not read yet. A KB answers only if it has chunks.
 */
export function kbPanelStatus(live: LiveKbStatus, documentCount?: number): ChatKbStatus {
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
 * mid-way, made the panel read «indexing» for a game that answered, and with the polling now stopping it would stay so.
 * A server before #5280, or a code this client does not know, falls back to `status`.
 */
function fromAnswersReadiness(data: KnowledgeBaseStatus): ChatKbStatus | null {
  const { readinessErrorCode: code, indexedDocumentCount: indexed } = data;
  if (code === undefined || indexed === undefined) return null;
  if (code === 'DOCUMENT_PROCESSING') return 'indexing';
  if (code === 'DOCUMENTS_FAILED') return 'failed';
  if (code !== null) return null;
  return indexed > 0 ? 'ready' : 'no-index';
}

const LABELS: Record<ChatKbStatus, string> = {
  ready: 'KB pronta',
  'no-index': 'KB senza indice',
  failed: 'KB in errore',
  indexing: 'KB in indicizzazione',
  unknown: 'Stato della KB sconosciuto',
  loading: 'Stato della KB in caricamento',
};

/** The words for a KB state, the same in the context label and on the dot of the game in the list. */
export function kbStatusLabel(status: ChatKbStatus): string {
  return LABELS[status];
}
