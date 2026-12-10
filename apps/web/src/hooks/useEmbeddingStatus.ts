/**
 * useEmbeddingStatus Hook (Issue #4065)
 *
 * React Query-based hook for polling Knowledge Base embedding status.
 * Polls GET /api/v1/knowledge-base/{gameId}/status every 2 seconds,
 * auto-stops on Completed or Failed status, or (#5280) when the server says nothing the game's answers wait for is
 * in progress (`readinessErrorCode` is not `DOCUMENT_PROCESSING`).
 *
 * @example
 * ```tsx
 * const { data, isPolling, isReady, isFailed } = useEmbeddingStatus(gameId, {
 *   enabled: uploadComplete,
 *   onReady: () => showNotification('KB ready!'),
 * });
 * ```
 */

import { useCallback, useEffect, useRef, useState } from 'react';

import { api } from '@/lib/api';
import { isNotFoundError } from '@/lib/api/core/errors';
import type {
  EmbeddingStatus,
  KnowledgeBaseStatus,
} from '@/lib/api/schemas/knowledge-base.schemas';

// ============================================================================
// Constants
// ============================================================================

const DEFAULT_POLLING_INTERVAL_MS = 2000;
const MAX_RETRY_ATTEMPTS = 3;
const RETRY_DELAY_MS = 1500;

// ============================================================================
// Types
// ============================================================================

export interface UseEmbeddingStatusOptions {
  /** Enable/disable polling (default: true when gameId is provided) */
  enabled?: boolean;
  /** Polling interval in milliseconds (default: 2000ms) */
  pollingInterval?: number;
  /** Callback when embedding completes (RAG ready) */
  onReady?: (gameName?: string) => void;
  /** Callback when embedding fails */
  onError?: (errorMessage: string) => void;
}

export interface UseEmbeddingStatusReturn {
  /** Current KB status data */
  data: KnowledgeBaseStatus | null;
  /** True during initial fetch */
  isLoading: boolean;
  /** True while actively polling (not in terminal state) */
  isPolling: boolean;
  /** True when status is Completed (RAG is ready) */
  isReady: boolean;
  /** True when status is Failed */
  isFailed: boolean;
  /** Current embedding stage label */
  stageLabel: string;
  /** Human-readable chunk progress (e.g., "87/120") */
  chunkProgress: string;
  /** Error object if fetch failed */
  error: Error | null;
  /**
   * #5248: the server answered 404 for the game (no status, or no access to it). Before the first read it is false,
   * as `data` is null: the two are different, and a KB that does not exist is not one still loading. It stays true
   * until a status arrives, and `error` holds the 404 as for any other failed read.
   */
  isNotFound: boolean;
  /** Manually trigger a refetch */
  refetch: () => void;
}

// ============================================================================
// Helpers
// ============================================================================

function isTerminalStatus(status: EmbeddingStatus): boolean {
  return status === 'Completed' || status === 'Failed';
}

/** The readiness code of a PDF still in progress for the caller's answers (`DocumentReadiness` on the server). */
const DOCUMENT_PROCESSING = 'DOCUMENT_PROCESSING';

/**
 * #5280: nothing more to wait for. Status is the most recent PDF's, and a PDF that stays in between — the demo seed's
 * rows, another user's private upload — kept the chat panel polling every 2 s for as long as it was open. The server
 * now says whether anything the caller's answers read is still processing; a server before #5280 does not send the
 * code, and then only the terminal states stop the polling, as before.
 */
function isSettled(data: KnowledgeBaseStatus): boolean {
  return (
    isTerminalStatus(data.status) ||
    (data.readinessErrorCode !== undefined && data.readinessErrorCode !== DOCUMENT_PROCESSING)
  );
}

const STAGE_LABELS: Record<EmbeddingStatus, string> = {
  Pending: 'In attesa...',
  Extracting: 'Estrazione del testo dalle pagine...',
  Chunking: 'Creazione dei chunks semantici...',
  Embedding: 'Generazione degli embeddings vettoriali...',
  Completed: 'Knowledge Base pronta!',
  Failed: 'Elaborazione fallita',
};

function getStageLabel(status: EmbeddingStatus, data: KnowledgeBaseStatus | null): string {
  if (!data) return STAGE_LABELS.Pending;

  const base = STAGE_LABELS[status];

  if (status === 'Chunking' && data.totalChunks > 0) {
    return `Creazione chunks: ${data.processedChunks}/${data.totalChunks}`;
  }
  if (status === 'Embedding' && data.totalChunks > 0) {
    return `Generazione embeddings: ${data.processedChunks}/${data.totalChunks} (${data.progress}%)`;
  }

  return base;
}

function getChunkProgress(data: KnowledgeBaseStatus | null): string {
  if (!data || data.totalChunks === 0) return '0/0';
  return `${data.processedChunks}/${data.totalChunks}`;
}

// ============================================================================
// Hook Implementation
// ============================================================================

export function useEmbeddingStatus(
  gameId: string | null,
  options: UseEmbeddingStatusOptions = {}
): UseEmbeddingStatusReturn {
  const {
    enabled = true,
    pollingInterval = DEFAULT_POLLING_INTERVAL_MS,
    onReady,
    onError,
  } = options;

  const [data, setData] = useState<KnowledgeBaseStatus | null>(null);
  const [isLoading, setIsLoading] = useState(false);
  const [error, setError] = useState<Error | null>(null);
  const [isNotFound, setIsNotFound] = useState(false);

  // Refs for cleanup and deduplication
  const isMountedRef = useRef(true);
  const intervalRef = useRef<NodeJS.Timeout | null>(null);
  const retryCountRef = useRef(0);
  const hasNotifiedReadyRef = useRef(false);
  const hasNotifiedErrorRef = useRef(false);
  const dataRef = useRef<KnowledgeBaseStatus | null>(null);
  // #5280: `refetch` reads again even once there was nothing more to wait for, and a status in progress restarts the
  // polling. Before, it was a no-op after a terminal state; with the polling now stopping when nothing is in progress,
  // a PDF uploaded elsewhere would have gone unseen.
  const forceNextFetchRef = useRef(false);
  const [pollGeneration, setPollGeneration] = useState(0);
  // #5248: the game the hook reads now. A read of the game before, answering after the change, is dropped: it used
  // to write its status on the new game, and a «ready» on a game with no KB was the symptom of the issue.
  const gameIdRef = useRef(gameId);

  // Stable callback refs
  const onReadyRef = useRef(onReady);
  const onErrorRef = useRef(onError);
  useEffect(() => {
    onReadyRef.current = onReady;
    onErrorRef.current = onError;
  }, [onReady, onError]);

  // Reset on gameId change
  useEffect(() => {
    gameIdRef.current = gameId;
    hasNotifiedReadyRef.current = false;
    hasNotifiedErrorRef.current = false;
    dataRef.current = null;
    setData(null);
    setError(null);
    setIsNotFound(false);
    retryCountRef.current = 0;
  }, [gameId]);

  const fetchStatus = useCallback(async () => {
    if (!gameId || !isMountedRef.current) return;

    // Skip if there is nothing more to wait for, unless `refetch` asked
    if (dataRef.current && isSettled(dataRef.current) && !forceNextFetchRef.current) return;
    forceNextFetchRef.current = false;

    const isCurrent = () => isMountedRef.current && gameIdRef.current === gameId;

    try {
      // #5248: the error of the read before stays until a read succeeds. Cleared here, every poll after a failure
      // showed «loading» for the time of the request, then the failure again.
      setIsLoading(true);

      const result = await api.knowledgeBase.getEmbeddingStatus(gameId);

      if (!isCurrent()) return;

      if (result) {
        dataRef.current = result;
        setData(result);
        setError(null);
        setIsNotFound(false);
        retryCountRef.current = 0;

        // Notify on completion
        if (result.status === 'Completed' && !hasNotifiedReadyRef.current) {
          hasNotifiedReadyRef.current = true;
          onReadyRef.current?.(result.gameName);
        }

        // Notify on failure
        if (result.status === 'Failed' && !hasNotifiedErrorRef.current) {
          hasNotifiedErrorRef.current = true;
          onErrorRef.current?.(result.errorMessage ?? 'Embedding failed');
        }

        // Stop polling when there is nothing more to wait for
        if (isSettled(result) && intervalRef.current) {
          clearInterval(intervalRef.current);
          intervalRef.current = null;
        }
      }
    } catch (err) {
      if (!isCurrent()) return;

      // #5248: a 404 is an answer, not a fault: retrying it 1.5 s later gives the same answer. The status read before
      // no longer describes the game.
      if (isNotFoundError(err)) {
        dataRef.current = null;
        setData(null);
        setIsNotFound(true);
        setError(err instanceof Error ? err : new Error('Embedding status not found'));
        return;
      }

      if (retryCountRef.current < MAX_RETRY_ATTEMPTS) {
        retryCountRef.current += 1;
        setTimeout(() => {
          if (isCurrent()) void fetchStatus();
        }, RETRY_DELAY_MS);
        return;
      }

      setError(err instanceof Error ? err : new Error('Failed to fetch embedding status'));
    } finally {
      if (isCurrent()) setIsLoading(false);
    }
  }, [gameId]);

  const refetch = useCallback(() => {
    retryCountRef.current = 0;
    hasNotifiedReadyRef.current = false;
    hasNotifiedErrorRef.current = false;
    setError(null);
    // The polling effect runs again: it reads now, and keeps polling while the answer is still in progress.
    forceNextFetchRef.current = true;
    setPollGeneration(generation => generation + 1);
  }, []);

  // Polling effect
  useEffect(() => {
    isMountedRef.current = true;

    if (intervalRef.current) {
      clearInterval(intervalRef.current);
      intervalRef.current = null;
    }

    if (!enabled || !gameId) return;

    void fetchStatus();

    intervalRef.current = setInterval(() => {
      if (!isMountedRef.current) return;
      if (dataRef.current && isSettled(dataRef.current)) {
        if (intervalRef.current) {
          clearInterval(intervalRef.current);
          intervalRef.current = null;
        }
        return;
      }
      void fetchStatus();
    }, pollingInterval);

    return () => {
      isMountedRef.current = false;
      if (intervalRef.current) {
        clearInterval(intervalRef.current);
        intervalRef.current = null;
      }
    };
  }, [enabled, gameId, pollingInterval, fetchStatus, pollGeneration]);

  const currentStatus = data?.status ?? 'Pending';

  return {
    data,
    isLoading: isLoading && !data,
    isPolling: enabled && !!gameId && !(data && isSettled(data)) && !error,
    isReady: currentStatus === 'Completed',
    isFailed: currentStatus === 'Failed',
    stageLabel: getStageLabel(currentStatus, data),
    chunkProgress: getChunkProgress(data),
    error,
    isNotFound,
    refetch,
  };
}
