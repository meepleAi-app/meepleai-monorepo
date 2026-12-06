/**
 * PDF Client (FE-IMP-005)
 *
 * Modular client for DocumentProcessing bounded context.
 * Covers: PDF processing progress, cancellation, download
 */

import { z } from 'zod';

import { getApiBase, type HttpClient } from '../core/httpClient';
import {
  PdfIngestResponseSchema,
  type PdfExistingKbInfo,
  ProcessingProgressSchema,
  type ProcessingProgress,
  PdfMetricsSchema,
  type PdfMetrics,
  ImageRegionsResponseSchema,
  type ImageRegion,
} from '../schemas';
import {
  IndexerVersionListSchema,
  type IndexerVersionList,
} from '../schemas/indexer-versions.schemas';

/**
 * #4449: GET /api/v1/ingest/pdf/limits — the PDF upload limits for the current user.
 * `maxFileSizeBytes` is their effective limit: the smaller of the single technical limit
 * (PdfProcessing:MaxFileSizeBytes) and their plan's PDF size.
 */
export const PdfUploadLimitsSchema = z.object({
  maxFileSizeBytes: z.number().int().positive(),
  maxConcurrentChunkedUploads: z.number().int().positive(),
});

export type PdfUploadLimits = z.infer<typeof PdfUploadLimitsSchema>;

/**
 * #4683: body of `DELETE /api/v1/pdf/{id}` when the PDF was NOT deleted because other games still
 * link it (#4627): `unlinked` = this game's link was removed, `kept` = there was none to remove.
 * A deleted PDF answers 204 with no body, so `deleted` is not a value of the wire format.
 */
export const PdfDeleteOutcomeSchema = z.object({
  outcome: z.enum(['unlinked', 'kept']),
  message: z.string().optional(),
});

export interface DeletePdfResult {
  outcome: 'deleted' | 'unlinked' | 'kept';
  message?: string;
}

export interface CreatePdfClientParams {
  httpClient: HttpClient;
}

/**
 * PDF API client with Zod validation
 */
export function createPdfClient({ httpClient }: CreatePdfClientParams) {
  return {
    // ========== Upload limits (#4449) ==========

    /**
     * The PDF upload limits for the current user. Upload zones read the size limit from here
     * instead of carrying their own constant (they had 50, 150 and 500 MB).
     */
    async getUploadLimits(): Promise<PdfUploadLimits | null> {
      return httpClient.get('/api/v1/ingest/pdf/limits', PdfUploadLimitsSchema);
    },

    // ========== PDF Processing ==========

    /**
     * Get processing progress for a PDF document
     * @param pdfId PDF document ID (GUID format)
     */
    async getProcessingProgress(pdfId: string): Promise<ProcessingProgress | null> {
      return httpClient.get(
        `/api/v1/pdfs/${encodeURIComponent(pdfId)}/progress`,
        ProcessingProgressSchema
      );
    },

    /**
     * Get detailed processing metrics with per-state timing and ETA
     * Issue #4219: Duration metrics and ETA calculation
     * @param documentId Document ID (GUID format)
     * @returns Metrics with timing, progress, and ETA
     */
    async getMetrics(documentId: string): Promise<PdfMetrics | null> {
      return httpClient.get(
        `/api/v1/documents/${encodeURIComponent(documentId)}/metrics`,
        PdfMetricsSchema
      );
    },

    /**
     * Cancel ongoing PDF processing
     * @param pdfId PDF document ID (GUID format)
     */
    async cancelProcessing(pdfId: string): Promise<void> {
      return httpClient.delete(`/api/v1/pdfs/${encodeURIComponent(pdfId)}/processing`);
    },

    /**
     * Get PDF file download URL (BGAI-074)
     * @param pdfId PDF document ID (GUID format)
     * @returns URL to download/view the PDF file
     */
    getPdfDownloadUrl(pdfId: string): string {
      const baseUrl = getApiBase();
      return `${baseUrl}/api/v1/pdfs/${encodeURIComponent(pdfId)}/download`;
    },

    /**
     * Upload a PDF file for a game
     * POST /api/v1/ingest/pdf (multipart/form-data)
     * @param gameId Game ID to associate the PDF with
     * @param file PDF file to upload
     * @param onProgress Optional progress callback (0-100) via XMLHttpRequest
     * @param options.priority Processing priority (#4443): admin and editor only, a user gets 403.
     *   An admin upload is queued by the backend with it — do not enqueue it again.
     * @returns Upload result with documentId and fileName. When the same content is already stored for the
     *   game (#4893) the backend stores nothing and answers with the existing document: `documentId` is
     *   that document's id and `existingKb` says so (with its processing state).
     */
    async uploadPdf(
      gameId: string,
      file: File,
      onProgress?: (percent: number) => void,
      options?: { isPrivateGame?: boolean; priority?: 'normal' | 'urgent' }
    ): Promise<{ documentId: string; fileName: string; existingKb?: PdfExistingKbInfo }> {
      const baseUrl = getApiBase();
      const query = options?.priority ? `?priority=${options.priority}` : '';
      const url = `${baseUrl}/api/v1/ingest/pdf${query}`;

      return new Promise((resolve, reject) => {
        const xhr = new XMLHttpRequest();
        xhr.open('POST', url, true);
        xhr.withCredentials = true;

        if (onProgress) {
          xhr.upload.onprogress = event => {
            if (event.lengthComputable) {
              const percent = Math.round((event.loaded / event.total) * 100);
              onProgress(percent);
            }
          };
        }

        xhr.onload = () => {
          if (xhr.status >= 200 && xhr.status < 300) {
            let body: unknown;
            try {
              body = JSON.parse(xhr.responseText);
            } catch {
              // A 2xx with no JSON body at all: the old behaviour, an empty id.
              resolve({ documentId: '', fileName: file.name });
              return;
            }
            // #4893: JSON that is neither an upload nor an existing KB is an error, not an empty id.
            const outcome = PdfIngestResponseSchema.safeParse(body);
            if (!outcome.success) {
              reject(new Error('Risposta del server non valida'));
              return;
            }
            resolve(
              outcome.data.kind === 'existing'
                ? {
                    documentId: outcome.data.documentId,
                    fileName: outcome.data.fileName,
                    existingKb: outcome.data.existingKb,
                  }
                : { documentId: outcome.data.documentId, fileName: outcome.data.fileName }
            );
          } else {
            let message = `Upload failed (${xhr.status})`;
            let errorCode: string | undefined;
            try {
              const err = JSON.parse(xhr.responseText);
              errorCode = err.error;
              message = err.detail || err.title || err.message || message;
            } catch {
              /* use default message */
            }
            const error = new Error(message);
            (error as Error & { statusCode?: number; errorCode?: string }).statusCode = xhr.status;
            (error as Error & { statusCode?: number; errorCode?: string }).errorCode = errorCode;
            reject(error);
          }
        };

        xhr.onerror = () => reject(new Error('Errore di rete durante il caricamento'));
        xhr.ontimeout = () => reject(new Error('Timeout durante il caricamento'));

        const formData = new FormData();
        formData.append('file', file);
        if (options?.isPrivateGame) {
          formData.append('privateGameId', gameId);
        } else {
          formData.append('gameId', gameId);
        }
        xhr.send(formData);
      });
    },

    // ========== Chunked Upload ==========

    /**
     * Initialize a chunked upload session for large PDF files.
     * POST /api/v1/ingest/pdf/chunked/init
     * @param gameId Game ID to associate the PDF with
     * @param fileName Original file name
     * @param totalFileSize Total file size in bytes
     */
    async initChunkedUpload(
      gameId: string,
      fileName: string,
      totalFileSize: number
    ): Promise<ChunkedUploadInitResult> {
      const result = await httpClient.post<ChunkedUploadInitResult>(
        '/api/v1/ingest/pdf/chunked/init',
        { gameId, fileName, totalFileSize }
      );
      return result ?? { sessionId: '', totalChunks: 0, chunkSizeBytes: 0, expiresAt: '' };
    },

    /**
     * Upload a single chunk of a large PDF file.
     * POST /api/v1/ingest/pdf/chunked/chunk
     * @param sessionId Chunked upload session ID
     * @param chunkIndex Zero-based chunk index
     * @param chunk Blob representing the chunk data
     */
    async uploadChunk(
      sessionId: string,
      chunkIndex: number,
      chunk: Blob
    ): Promise<ChunkedUploadChunkResult> {
      const baseUrl = getApiBase();
      const url = `${baseUrl}/api/v1/ingest/pdf/chunked/chunk`;
      const formData = new FormData();
      formData.append('sessionId', sessionId);
      formData.append('chunkIndex', chunkIndex.toString());
      formData.append('chunk', chunk, `chunk-${chunkIndex}`);

      const response = await fetch(url, {
        method: 'POST',
        body: formData,
        credentials: 'include',
      });

      if (!response.ok) {
        let message = `Chunk upload failed (${response.status})`;
        try {
          const err = await response.json();
          message = err.detail || err.title || err.message || message;
        } catch {
          /* use default */
        }
        throw new Error(message);
      }

      return await response.json();
    },

    /**
     * Complete a chunked upload session, assembling all chunks.
     * POST /api/v1/ingest/pdf/chunked/complete
     * @param sessionId Chunked upload session ID
     * @param priority Processing priority of the job the backend creates (#4443)
     */
    async completeChunkedUpload(
      sessionId: string,
      priority?: 'normal' | 'urgent'
    ): Promise<{ success: boolean; documentId: string; fileName: string }> {
      const result = await httpClient.post<{
        success: boolean;
        documentId: string;
        fileName: string;
      }>('/api/v1/ingest/pdf/chunked/complete', priority ? { sessionId, priority } : { sessionId });
      return result ?? { success: false, documentId: '', fileName: '' };
    },

    /**
     * Get the status of a chunked upload session.
     * GET /api/v1/ingest/pdf/chunked/{sessionId}/status
     */
    async getChunkedUploadStatus(sessionId: string): Promise<ChunkedUploadStatusResult | null> {
      return httpClient.get<ChunkedUploadStatusResult>(
        `/api/v1/ingest/pdf/chunked/${encodeURIComponent(sessionId)}/status`
      );
    },

    /**
     * Set PDF visibility in public library (Admin Wizard)
     * PATCH /api/v1/pdfs/{pdfId}/visibility
     * @param pdfId PDF document ID (GUID format)
     * @param isPublic Whether the PDF should be publicly visible
     * @returns Result with success status and message
     */
    async setVisibility(
      pdfId: string,
      isPublic: boolean
    ): Promise<{ success: boolean; message: string; pdfId?: string }> {
      const result = await httpClient.patch<{ success: boolean; message: string; pdfId?: string }>(
        `/api/v1/pdfs/${encodeURIComponent(pdfId)}/visibility`,
        { isPublic }
      );
      return result ?? { success: false, message: 'No response from server' };
    },

    // ========== Admin PDF Management ==========

    /**
     * Get admin PDF list with filters and sorting
     * PDF Storage Management Hub
     */
    async getAdminPdfList(params?: {
      status?: string;
      state?: string;
      minSizeBytes?: number;
      maxSizeBytes?: number;
      uploadedAfter?: string;
      uploadedBefore?: string;
      gameId?: string;
      sortBy?: string;
      sortOrder?: string;
      pageSize?: number;
      page?: number;
    }): Promise<AdminPdfListResult> {
      const searchParams = new URLSearchParams();
      if (params?.status) searchParams.set('status', params.status);
      if (params?.state) searchParams.set('state', params.state);
      if (params?.minSizeBytes) searchParams.set('minSizeBytes', String(params.minSizeBytes));
      if (params?.maxSizeBytes) searchParams.set('maxSizeBytes', String(params.maxSizeBytes));
      if (params?.uploadedAfter) searchParams.set('uploadedAfter', params.uploadedAfter);
      if (params?.uploadedBefore) searchParams.set('uploadedBefore', params.uploadedBefore);
      if (params?.gameId) searchParams.set('gameId', params.gameId);
      if (params?.sortBy) searchParams.set('sortBy', params.sortBy);
      if (params?.sortOrder) searchParams.set('sortOrder', params.sortOrder);
      if (params?.pageSize) searchParams.set('pageSize', String(params.pageSize));
      if (params?.page) searchParams.set('page', String(params.page));

      const qs = searchParams.toString();
      const url = `/api/v1/admin/pdfs${qs ? `?${qs}` : ''}`;
      const result = await httpClient.get<AdminPdfListResult>(url);
      return result ?? { items: [], total: 0, page: 1, pageSize: 50 };
    },

    /**
     * Delete a PDF document (admin). The PDF is only removed when no other game links it: the result
     * says what happened (204 → `deleted`, 200 → `unlinked` | `kept`).
     */
    async adminDeletePdf(pdfId: string): Promise<DeletePdfResult> {
      const result = await httpClient.deleteWithResult(
        `/api/v1/pdf/${encodeURIComponent(pdfId)}`,
        PdfDeleteOutcomeSchema
      );
      return result ?? { outcome: 'deleted' };
    },

    /**
     * Bulk delete PDF documents (admin)
     */
    async bulkDeletePdfs(pdfIds: string[]): Promise<BulkDeleteResult> {
      const result = await httpClient.post<BulkDeleteResult>('/api/v1/admin/pdfs/bulk/delete', {
        pdfIds,
      });
      return (
        result ?? {
          totalRequested: pdfIds.length,
          successCount: 0,
          failedCount: pdfIds.length,
          items: [],
        }
      );
    },

    /**
     * Get storage health metrics (admin)
     */
    async getStorageHealth(): Promise<PdfStorageHealth> {
      const result = await httpClient.get<PdfStorageHealth>('/api/v1/admin/pdfs/storage/health');
      return (
        result ?? {
          postgres: { totalDocuments: 0, totalChunks: 0, estimatedChunksSizeMB: 0 },
          vectorStore: {
            vectorCount: 0,
            memoryBytes: 0,
            memoryFormatted: '0 B',
            isAvailable: false,
          },
          fileStorage: {
            totalFiles: 0,
            totalSizeBytes: 0,
            totalSizeFormatted: '0 B',
            sizeByState: {},
          },
          overallHealth: 'critical',
          measuredAt: new Date().toISOString(),
        }
      );
    },

    /**
     * Get PDF status distribution (admin)
     */
    async getStatusDistribution(): Promise<PdfStatusDistribution> {
      const result = await httpClient.get<PdfStatusDistribution>(
        '/api/v1/admin/pdfs/analytics/distribution'
      );
      return result ?? { countByState: {}, totalDocuments: 0, topBySize: [] };
    },

    /**
     * Get extracted text for a specific page of a PDF document
     * GET /api/v1/pdfs/{pdfId}/pages/{pageNumber}/text
     * Used by the chat's PageViewerPanel to show the page a source cites
     */
    async getPageText(pdfId: string, pageNumber: number): Promise<PdfPageTextResponse | null> {
      return httpClient.get<PdfPageTextResponse>(
        `/api/v1/pdfs/${encodeURIComponent(pdfId)}/pages/${pageNumber}/text`
      );
    },

    /**
     * Reindex a PDF document with optional indexer version (Issue #1673).
     * POST /api/v1/admin/pdfs/{pdfId}/reindex
     */
    async reindexDocument(pdfId: string, body?: { indexerVersion?: string }): Promise<void> {
      const payload =
        body?.indexerVersion !== undefined ? { indexerVersion: body.indexerVersion } : {};
      return httpClient.post(`/api/v1/admin/pdfs/${encodeURIComponent(pdfId)}/reindex`, payload);
    },

    /**
     * Get the registry of selectable indexer versions (Issue #1673).
     * GET /api/v1/admin/indexer/versions
     */
    async getIndexerVersions(): Promise<IndexerVersionList | null> {
      return httpClient.get('/api/v1/admin/indexer/versions', IndexerVersionListSchema);
    },

    /**
     * Delete a KB document by ID with cascade (admin) — Issue #1653.
     * DELETE /api/v1/admin/pdfs/{docId} → 204
     */
    async adminDeleteKbDoc(pdfId: string): Promise<void> {
      return httpClient.delete(`/api/v1/admin/pdfs/${encodeURIComponent(pdfId)}`);
    },

    /**
     * Export all chunks for a KB document (admin) — Issue #1653.
     * GET /api/v1/admin/kb/docs/{docId}/chunks/export
     */
    async exportDocChunks(pdfId: string): Promise<ExportedChunk[]> {
      const result = await httpClient.get<ExportedChunk[]>(
        `/api/v1/admin/kb/docs/${encodeURIComponent(pdfId)}/chunks/export`
      );
      return result ?? [];
    },

    /**
     * Run a scored similarity search against a document's chunks (admin) — Issue #1653.
     * POST /api/v1/admin/kb/docs/{docId}/chunks/search
     */
    async searchDocChunks(
      pdfId: string,
      body: { query: string; topK?: number; minScore?: number }
    ): Promise<DocChunkSearchResult> {
      const result = await httpClient.post<DocChunkSearchResult>(
        `/api/v1/admin/kb/docs/${encodeURIComponent(pdfId)}/chunks/search`,
        body
      );
      return result ?? { results: [], errorMessage: null };
    },

    /**
     * Purge stale documents stuck in processing (admin)
     */
    async purgeStaleDocuments(): Promise<{ purgedCount: number }> {
      const result = await httpClient.post<{ purgedCount: number }>(
        '/api/v1/admin/pdfs/maintenance/purge-stale',
        {}
      );
      return result ?? { purgedCount: 0 };
    },

    /**
     * Cleanup orphaned chunks and vectors (admin)
     */
    async cleanupOrphans(): Promise<{ orphanedChunks: number; orphanedVectors: number }> {
      const result = await httpClient.post<{ orphanedChunks: number; orphanedVectors: number }>(
        '/api/v1/admin/pdfs/maintenance/cleanup-orphans',
        {}
      );
      return result ?? { orphanedChunks: 0, orphanedVectors: 0 };
    },

    // ========== Image-Table Regions (#3447 slice) ==========

    /**
     * Get persisted hi_res image-table regions for a PDF (viewer overlay).
     * GET /api/v1/pdf/{pdfId}/image-regions
     */
    async getImageRegions(pdfId: string): Promise<ImageRegion[] | null> {
      const res = await httpClient.get(
        `/api/v1/pdf/${encodeURIComponent(pdfId)}/image-regions`,
        ImageRegionsResponseSchema
      );
      return res?.regions ?? null;
    },
  };
}

// ========== Page Text Types ==========

export interface PdfPageTextResponse {
  pageNumber: number;
  text: string;
  documentTitle: string;
  totalPages: number;
}

// ========== Admin PDF Types ==========

export interface AdminPdfListItem {
  id: string;
  fileName: string;
  gameTitle: string | null;
  gameId: string | null;
  processingStatus: string;
  processingState: string;
  progressPercentage: number;
  fileSizeBytes: number;
  pageCount: number | null;
  chunkCount: number;
  processingError: string | null;
  errorCategory: string | null;
  retryCount: number;
  uploadedAt: string;
  processedAt: string | null;
}

export interface AdminPdfListResult {
  items: AdminPdfListItem[];
  total: number;
  page: number;
  pageSize: number;
}

export interface BulkDeleteResult {
  totalRequested: number;
  successCount: number;
  failedCount: number;
  items: Array<{ pdfId: string; success: boolean; error?: string }>;
}

export interface PdfStorageHealth {
  postgres: {
    totalDocuments: number;
    totalChunks: number;
    estimatedChunksSizeMB: number;
  };
  vectorStore: {
    vectorCount: number;
    memoryBytes: number;
    memoryFormatted: string;
    isAvailable: boolean;
  };
  fileStorage: {
    totalFiles: number;
    totalSizeBytes: number;
    totalSizeFormatted: string;
    sizeByState: Record<string, number>;
  };
  overallHealth: 'healthy' | 'warning' | 'critical';
  measuredAt: string;
}

export interface PdfStatusDistribution {
  countByState: Record<string, number>;
  totalDocuments: number;
  topBySize: Array<{ id: string; fileName: string; fileSizeBytes: number }>;
}

// ========== Chunked Upload Types ==========

export interface ChunkedUploadInitResult {
  sessionId: string;
  totalChunks: number;
  chunkSizeBytes: number;
  expiresAt: string;
}

export interface ChunkedUploadChunkResult {
  success: boolean;
  receivedChunks: number;
  totalChunks: number;
  progressPercentage: number;
  isComplete: boolean;
}

export interface ChunkedUploadStatusResult {
  sessionId: string;
  status: string;
  receivedChunks: number;
  totalChunks: number;
  progressPercentage: number;
  isComplete: boolean;
}

// ========== KB Doc Admin Types (Issue #1653) ==========

/** A single exported chunk from GET /api/v1/admin/kb/docs/{id}/chunks/export */
export interface ExportedChunk {
  id: string;
  chunkIndex: number;
  pageNumber: number | null;
  heading: string | null;
  content: string;
}

/** A single hit returned by the chunk similarity-search endpoint */
export interface DocChunkSearchHit {
  chunkIndex: number;
  pageNumber: number | null;
  score: number;
  snippet: string;
}

/** Response shape for POST /api/v1/admin/kb/docs/{id}/chunks/search */
export interface DocChunkSearchResult {
  results: DocChunkSearchHit[];
  errorMessage: string | null;
}

export type PdfClient = ReturnType<typeof createPdfClient>;
