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
