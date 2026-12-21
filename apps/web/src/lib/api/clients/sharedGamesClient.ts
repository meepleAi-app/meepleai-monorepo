/**
 * Shared Game Catalog API Client (Issue #2372)
 *
 * API client for SharedGameCatalog bounded context.
 * Covers: Games search/CRUD, Categories, Mechanics, FAQs, Errata, Delete Workflow
 */

import { z } from 'zod';

import type { GameTint } from '@/lib/games/game-tint';

import { createApiError, isNotFoundError } from '../core/errors';
import { type HttpClient, downloadFile, getApiBase } from '../core/httpClient';
import { kbCardDtoSchema, type KbCardDto } from '../schemas/agent-definitions.schemas';
import {
  MECHANIC_CARD_FEEDBACK_ROUTES,
  type SubmitMechanicCardFeedbackBody,
} from '../schemas/mechanic-card-feedback.schemas';
import {
  MECHANIC_CARD_ROUTES,
  PublishedMechanicCardDtoSchema,
  type PublishedMechanicCardDto,
} from '../schemas/mechanic-card.schemas';
import { GameRagReadinessSchema, type GameRagReadiness } from '../schemas/rag-setup.schemas';
import {
  SeedingGameListSchema,
  BggQueueStatusSchema,
  type SeedingGameList,
  type BggQueueStatus,
} from '../schemas/seeding.schemas';
import {
  SharedGameDetailSchema,
  PagedSharedGamesSchema,
  GameCategorySchema,
  GameMechanicSchema,
  PagedDeleteRequestsSchema,
  CreatedResponseSchema,
  DeleteRequestAcceptedSchema,
  SharedGameDocumentSchema,
  BulkImportResultSchema,
  BggSearchResultSchema,
  BggDuplicateCheckResultSchema,
  RulebookAnalysisDtoSchema,
  type SharedGameDetail,
  type PagedSharedGames,
  type GameCategory,
  type GameMechanic,
  type PagedDeleteRequests,
  type CreateSharedGameRequest,
  type UpdateSharedGameRequest,
  type DeleteSharedGameRequestBody,
  type ApproveDeleteRequestBody,
  type RejectDeleteRequestBody,
  type AddFaqRequest,
  type UpdateFaqRequest,
  type AddErrataRequest,
  type UpdateErrataRequest,
  type SearchSharedGamesParams,
  type CreatedResponse,
  type DeleteRequestAccepted,
  type SharedGameDocument,
  type SharedGameDocumentTypeNumeric,
  type AddDocumentRequest,
  type BulkGameImportDto,
  type BulkImportResult,
  type BggSearchResult,
  type BggDuplicateCheckResult,
  type UpdateFromBggRequest,
  type BatchApprovalResult,
  type RulebookAnalysisDto,
} from '../schemas/shared-games.schemas';

// ========== Recently Processed Documents ==========

export const RecentlyProcessedDocumentSchema = z.object({
  pdfDocumentId: z.string(),
  jobId: z.string().nullable(),
  fileName: z.string(),
  processingState: z.string(),
  timestamp: z.string(),
  errorCategory: z.string().nullable(),
  canRetry: z.boolean(),
  sharedGameId: z.string(),
  gameName: z.string(),
  thumbnailUrl: z.string().nullable(),
});

export type RecentlyProcessedDocument = z.infer<typeof RecentlyProcessedDocumentSchema>;

// ========== Wizard Types ==========

export interface WizardGameMetadata {
  title?: string | null;
  year?: number | null;
  minPlayers?: number | null;
  maxPlayers?: number | null;
  playingTime?: number | null;
  minAge?: number | null;
  description?: string | null;
  confidenceScore: number;
}

export interface WizardBggSuggestion {
  bggId: number;
  name: string;
  yearPublished?: number | null;
  thumbnailUrl?: string | null;
  type: string;
}

export interface WizardPdfPreview {
  extractedMetadata: WizardGameMetadata;
  bggSuggestions: WizardBggSuggestion[];
  hasDuplicateWarning: boolean;
  duplicateTitles: string[];
  extractionConfidence: number;
  meetsQualityThreshold: boolean;
}

export type WizardBggSearchResult = WizardBggSuggestion;

export interface WizardBggGameDetails {
  bggId: number;
  name: string;
  description?: string | null;
  yearPublished?: number | null;
  minPlayers?: number | null;
  maxPlayers?: number | null;
  playingTime?: number | null;
  minPlayTime?: number | null;
  maxPlayTime?: number | null;
  minAge?: number | null;
  averageRating?: number | null;
  bayesAverageRating?: number | null;
  usersRated?: number | null;
  averageWeight?: number | null;
  thumbnailUrl?: string | null;
  imageUrl?: string | null;
  categories: string[];
  mechanics: string[];
  designers: string[];
  publishers: string[];
}

export interface WizardCreateGameResult {
  gameId: string;
  approvalStatus: string;
  qualityScore: number;
  duplicateWarning: boolean;
  duplicateTitles: string[];
  bggEnrichmentApplied: boolean;
  enrichedWithBggId?: number | null;
}

// ─── PDF Import Wizard v2 types ───────────────────────────────────────────────

/**
 * `GameMetadataDto` as the API serializes it (camelCase). The names are the backend's, not the
 * form's: `useExtractMetadata` maps `year` and `playingTime` onto the wizard's fields (#4459).
 */
export interface WizardExtractedMetadata {
  title?: string | null;
  year?: number | null;
  description?: string | null;
  minPlayers?: number | null;
  maxPlayers?: number | null;
  playingTime?: number | null;
  minAge?: number | null;
  publishers?: string[] | null;
  designers?: string[] | null;
  categories?: string[] | null;
  mechanics?: string[] | null;
  confidenceScore?: number | null;
}

export interface ImportGameFromPdfRequest {
  /** The draft game created by `startGameImport` (#4401). */
  gameId: string;
  title: string;
  pdfDocumentId: string;
  yearPublished?: number | null;
  description?: string | null;
  minPlayers?: number | null;
  maxPlayers?: number | null;
  playingTimeMinutes?: number | null;
  minAge?: number | null;
  coverImageUrl?: string | null;
  publishers?: string[] | null;
  designers?: string[] | null;
  categories?: string[] | null;
  mechanics?: string[] | null;
}

export interface ImportGameFromPdfResult {
  gameId: string;
  pdfDocumentId: string;
  indexingStatus: string;
  warning?: string | null;
}

export interface KnowledgeBaseSearchResult {
  answer?: string | null;
  chunks: Array<{
    text: string;
    pageNumber?: number | null;
    score?: number | null;
    documentTitle?: string | null;
  }>;
  queryId?: string | null;
}

export interface CreateSharedGamesClientParams {
  httpClient: HttpClient;
}

/**
 * The message of a failed chunked-upload call. The API answers in more than one shape — a
 * validation error is `{ error: 'validation_error', errors: { field: [message] } }`, a refused init
 * is `{ error: message }` — and reading only `detail`/`title` showed "Failed to initialize upload"
 * for all of them (#4401).
 */
async function readUploadError(res: Response, fallback: string): Promise<string> {
  const body = (await res.json().catch(() => ({}))) as {
    detail?: string;
    title?: string;
    message?: string;
    error?: string;
    errors?: Record<string, string[]>;
  };
  const fieldError = body.errors ? Object.values(body.errors).flat()[0] : undefined;
  const error = body.error === 'validation_error' ? undefined : body.error;
  return body.detail ?? fieldError ?? body.message ?? error ?? body.title ?? fallback;
}

/**
 * Shared Games API client with Zod validation
 *
 * @example
 * ```typescript
 * const client = createSharedGamesClient({ httpClient });
 *
 * // Search games (public)
 * const games = await client.search({ searchTerm: 'catan', page: 1 });
 *
 * // Get game details (public)
 * const game = await client.getById('uuid-here');
 *
 * // Admin: Create new game
 * const newId = await client.create({ title: 'New Game', ... });
 * ```
 */
export function createSharedGamesClient({ httpClient }: CreateSharedGamesClientParams) {
  return {
    // ========== Public Endpoints ==========

    /**
     * Search shared games with filters and pagination (PUBLIC)
     *
     * @param params - Search parameters
     * @returns Paginated list of shared games
     */
    async search(params: SearchSharedGamesParams = {}): Promise<PagedSharedGames> {
      const queryParams = new URLSearchParams();

      if (params.searchTerm) queryParams.set('search', params.searchTerm);
      if (params.categoryIds) queryParams.set('categoryIds', params.categoryIds);
      if (params.mechanicIds) queryParams.set('mechanicIds', params.mechanicIds);
      if (params.minPlayers !== undefined)
        queryParams.set('minPlayers', params.minPlayers.toString());
      if (params.maxPlayers !== undefined)
        queryParams.set('maxPlayers', params.maxPlayers.toString());
      if (params.maxPlayingTime !== undefined)
        queryParams.set('maxPlayingTime', params.maxPlayingTime.toString());
      if (params.status !== undefined) queryParams.set('status', params.status.toString());
      if (params.page !== undefined) queryParams.set('pageNumber', params.page.toString());
      if (params.pageSize !== undefined) queryParams.set('pageSize', params.pageSize.toString());
      if (params.sortBy) queryParams.set('sortBy', params.sortBy);
      if (params.sortDescending !== undefined)
        queryParams.set('sortDescending', params.sortDescending.toString());
      // S2 — filter for AI-ready games (matches backend hasKb query parameter)
      if (params.hasKnowledgeBase !== undefined)
        queryParams.set('hasKb', params.hasKnowledgeBase.toString());

      const queryString = queryParams.toString();
      const path = `/api/v1/shared-games${queryString ? `?${queryString}` : ''}`;

      const result = await httpClient.get(path, PagedSharedGamesSchema);
      return result ?? { items: [], total: 0, page: 1, pageSize: 20 };
    },

    /**
     * Get shared game by ID with full details (PUBLIC)
     *
     * @param id - Game UUID
     * @returns Game details or null if not found
     */
    async getById(id: string): Promise<SharedGameDetail | null> {
      if (!id || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id)) {
        return null;
      }
      return httpClient.get(`/api/v1/shared-games/${id}`, SharedGameDetailSchema);
    },

    /**
     * Get all game categories (PUBLIC)
     *
     * @returns List of categories
     */
    async getCategories(): Promise<GameCategory[]> {
      const result = await httpClient.get(
        '/api/v1/shared-games/categories',
        z.array(GameCategorySchema)
      );
      return result ?? [];
    },

    /**
     * Get all game mechanics (PUBLIC)
     *
     * @returns List of mechanics
     */
    async getMechanics(): Promise<GameMechanic[]> {
      const result = await httpClient.get(
        '/api/v1/shared-games/mechanics',
        z.array(GameMechanicSchema)
      );
      return result ?? [];
    },

    // ========== Admin CRUD Endpoints ==========

    /**
     * Get all shared games for admin list (ADMIN/EDITOR)
     *
     * @param params - Filter parameters
     * @returns Paginated list of shared games (all statuses)
     */
    async getAll(
      params: {
        status?: string;
        search?: string;
        page?: number;
        pageSize?: number;
        categoryId?: string;
      } = {}
    ): Promise<PagedSharedGames> {
      const queryParams = new URLSearchParams();

      if (params.status !== undefined) queryParams.set('status', params.status);
      if (params.search) queryParams.set('search', params.search);
      if (params.categoryId) queryParams.set('categoryId', params.categoryId);
      if (params.page !== undefined) queryParams.set('pageNumber', params.page.toString());
      if (params.pageSize !== undefined) queryParams.set('pageSize', params.pageSize.toString());

      const queryString = queryParams.toString();
      const path = `/api/v1/admin/shared-games${queryString ? `?${queryString}` : ''}`;

      const result = await httpClient.get(path, PagedSharedGamesSchema);
      return result ?? { items: [], total: 0, page: 1, pageSize: 20 };
    },

    /**
     * Create a new shared game (ADMIN/EDITOR)
     * Game starts in Draft status.
     *
     * @param request - Game creation data
     * @returns Created game ID
     */
    async create(request: CreateSharedGameRequest): Promise<string> {
      // Issue #2845/#HH (leg 1): POST /admin/shared-games returns a BARE Guid
      // string (`.Produces<Guid>`), not an object. Validating with
      // CreatedResponseSchema ({ id }) made the FE reject a successful 201
      // ("Schema validation failed") → no redirect + duplicate creations.
      // Validate the bare id string instead.
      return httpClient.post<string>('/api/v1/admin/shared-games', request, z.string().uuid());
    },

    /**
     * Update an existing shared game (ADMIN/EDITOR)
     *
     * @param id - Game UUID
     * @param request - Updated game data
     */
    async update(id: string, request: UpdateSharedGameRequest): Promise<void> {
      await httpClient.put(`/api/v1/admin/shared-games/${id}`, request);
    },

    /**
     * #5305: sceglie la tinta del gioco, oppure torna ad automatica con `null` (ADMIN/EDITOR).
     * Una tinta scelta resta anche quando la copertina cambia.
     */
    async setTint(id: string, tint: GameTint | null): Promise<void> {
      await httpClient.put(`/api/v1/admin/shared-games/${id}/tint`, { tint });
    },

    /**
     * Publish a draft game (ADMIN/EDITOR)
     * Makes the game publicly visible.
     *
     * @param id - Game UUID
     */
    async publish(id: string): Promise<void> {
      await httpClient.post(`/api/v1/admin/shared-games/${id}/publish`, {});
    },

    /**
     * Archive a game (ADMIN/EDITOR)
     * Removes from public view.
     *
     * @param id - Game UUID
     */
    async archive(id: string): Promise<void> {
      await httpClient.post(`/api/v1/admin/shared-games/${id}/archive`, {});
    },

    /**
     * Delete a game immediately (ADMIN ONLY)
     *
     * Admins can delete games immediately without approval.
     *
     * @param id - Game UUID
     */
    async delete(id: string): Promise<void> {
      await httpClient.delete(`/api/v1/admin/shared-games/${id}`);
    },

    /**
     * Bulk import games from JSON (ADMIN ONLY)
     *
     * Batch import multiple games in a single request.
     * More efficient than individual create calls.
     * Max 100 games per request.
     *
     * @param games - Array of game data to import
     * @returns Import result with success/failure counts and imported game IDs
     */
    async bulkImport(games: BulkGameImportDto[]): Promise<BulkImportResult> {
      return httpClient.post<BulkImportResult>(
        '/api/v1/admin/shared-games/bulk-import',
        { games },
        BulkImportResultSchema
      );
    },

    // ========== Approval Workflow Endpoints (Issue #2514) ==========

    /**
     * Submit a game for approval (ADMIN/EDITOR)
     *
     * Transitions game from Draft (0) to PendingApproval (1).
     * Game must be in Draft status to submit.
     *
     * @param id - Game UUID
     */
    async submitForApproval(id: string): Promise<void> {
      await httpClient.post(`/api/v1/admin/shared-games/${id}/submit-for-approval`, {});
    },

    /**
     * Approve game publication (ADMIN ONLY)
     *
     * Transitions game from PendingApproval (1) to Published (2).
     * Makes the game publicly visible.
     *
     * @param id - Game UUID
     */
    async approvePublication(id: string): Promise<void> {
      await httpClient.post(`/api/v1/admin/shared-games/${id}/approve-publication`, {});
    },

    /**
     * Reject game publication (ADMIN ONLY)
     *
     * Transitions game from PendingApproval (1) back to Draft (0).
     * Requires a reason for rejection.
     *
     * @param id - Game UUID
     * @param reason - Reason for rejection (required)
     */
    async rejectPublication(id: string, reason: string): Promise<void> {
      await httpClient.post(`/api/v1/admin/shared-games/${id}/reject-publication`, { reason });
    },

    /**
     * Batch approve multiple games (ADMIN ONLY)
     * Issue #3350: Batch Approval/Rejection for Games
     *
     * Approves multiple games in a single transaction.
     *
     * @param gameIds - Array of game UUIDs to approve
     * @param note - Optional approval note
     * @returns Result with success/failure counts and errors
     */
    async batchApprove(gameIds: string[], note?: string): Promise<BatchApprovalResult> {
      return httpClient.post(`/api/v1/admin/shared-games/batch-approve`, {
        gameIds,
        note,
      });
    },

    /**
     * Batch reject multiple games (ADMIN ONLY)
     * Issue #3350: Batch Approval/Rejection for Games
     *
     * Rejects multiple games in a single transaction with a common reason.
     *
     * @param gameIds - Array of game UUIDs to reject
     * @param reason - Reason for rejection (required)
     * @returns Result with success/failure counts and errors
     */
    async batchReject(gameIds: string[], reason: string): Promise<BatchApprovalResult> {
      return httpClient.post(`/api/v1/admin/shared-games/batch-reject`, {
        gameIds,
        reason,
      });
    },

    /**
     * Get games pending approval (ADMIN ONLY)
     *
     * Returns all games in PendingApproval status waiting for admin approval.
     *
     * @param params - Pagination parameters
     * @returns Paginated list of games pending approval
     */
    async getPendingApprovals(
      params: { pageNumber?: number; pageSize?: number } = {}
    ): Promise<PagedSharedGames> {
      const queryParams = new URLSearchParams();

      if (params.pageNumber !== undefined)
        queryParams.set('pageNumber', params.pageNumber.toString());
      if (params.pageSize !== undefined) queryParams.set('pageSize', params.pageSize.toString());

      const queryString = queryParams.toString();
      const path = `/api/v1/admin/shared-games/pending-approvals${queryString ? `?${queryString}` : ''}`;

      const result = await httpClient.get(path, PagedSharedGamesSchema);
      return result ?? { items: [], total: 0, page: 1, pageSize: 20 };
    },

    // ========== Delete Request Workflow (Issue #2372) ==========

    /**
     * Request deletion of a game (EDITOR)
     *
     * Editors must provide a reason; creates a delete request for admin approval.
     *
     * @param id - Game UUID
     * @param body - Reason for deletion (required)
     * @returns Delete request details with ID
     */
    async requestDelete(
      id: string,
      body: DeleteSharedGameRequestBody
    ): Promise<DeleteRequestAccepted> {
      return httpClient.post<DeleteRequestAccepted>(
        `/api/v1/admin/shared-games/${id}/request-delete`,
        body,
        DeleteRequestAcceptedSchema
      );
    },

    // ========== Delete Workflow Endpoints (ADMIN ONLY) ==========

    /**
     * Get pending delete requests (ADMIN ONLY)
     *
     * @param params - Pagination parameters
     * @returns Paginated list of pending delete requests
     */
    async getPendingDeletes(
      params: { page?: number; pageSize?: number } = {}
    ): Promise<PagedDeleteRequests> {
      const queryParams = new URLSearchParams();

      if (params.page !== undefined) queryParams.set('page', params.page.toString());
      if (params.pageSize !== undefined) queryParams.set('pageSize', params.pageSize.toString());

      const queryString = queryParams.toString();
      const path = `/api/v1/admin/shared-games/pending-deletes${queryString ? `?${queryString}` : ''}`;

      const result = await httpClient.get(path, PagedDeleteRequestsSchema);
      return result ?? { items: [], total: 0, page: 1, pageSize: 20 };
    },

    /**
     * Approve a delete request (ADMIN ONLY)
     *
     * @param requestId - Delete request UUID
     * @param body - Optional comment
     */
    async approveDelete(requestId: string, body?: ApproveDeleteRequestBody): Promise<void> {
      await httpClient.post(`/api/v1/admin/shared-games/approve-delete/${requestId}`, body ?? {});
    },

    /**
     * Reject a delete request (ADMIN ONLY)
     *
     * @param requestId - Delete request UUID
     * @param body - Rejection reason (required)
     */
    async rejectDelete(requestId: string, body: RejectDeleteRequestBody): Promise<void> {
      await httpClient.post(`/api/v1/admin/shared-games/reject-delete/${requestId}`, body);
    },

    // ========== FAQ Endpoints (ADMIN/EDITOR) ==========

    /**
     * Add FAQ to a game (ADMIN/EDITOR)
     *
     * @param gameId - Game UUID
     * @param request - FAQ data
     * @returns Created FAQ ID
     */
    async addFaq(gameId: string, request: AddFaqRequest): Promise<string> {
      const result = await httpClient.post<CreatedResponse>(
        `/api/v1/admin/shared-games/${gameId}/faq`,
        request,
        CreatedResponseSchema
      );
      return result.id;
    },

    /**
     * Update FAQ (ADMIN/EDITOR)
     *
     * @param gameId - Game UUID
     * @param faqId - FAQ UUID
     * @param request - Updated FAQ data
     */
    async updateFaq(gameId: string, faqId: string, request: UpdateFaqRequest): Promise<void> {
      await httpClient.put(`/api/v1/admin/shared-games/${gameId}/faq/${faqId}`, request);
    },

    /**
     * Delete FAQ (ADMIN/EDITOR)
     *
     * @param gameId - Game UUID
     * @param faqId - FAQ UUID
     */
    async deleteFaq(gameId: string, faqId: string): Promise<void> {
      await httpClient.delete(`/api/v1/admin/shared-games/${gameId}/faq/${faqId}`);
    },

    // ========== Errata Endpoints (ADMIN/EDITOR) ==========

    /**
     * Add errata to a game (ADMIN/EDITOR)
     *
     * @param gameId - Game UUID
     * @param request - Errata data
     * @returns Created errata ID
     */
    async addErrata(gameId: string, request: AddErrataRequest): Promise<string> {
      const result = await httpClient.post<CreatedResponse>(
        `/api/v1/admin/shared-games/${gameId}/errata`,
        request,
        CreatedResponseSchema
      );
      return result.id;
    },

    /**
     * Update errata (ADMIN/EDITOR)
     *
     * @param gameId - Game UUID
     * @param errataId - Errata UUID
     * @param request - Updated errata data
     */
    async updateErrata(
      gameId: string,
      errataId: string,
      request: UpdateErrataRequest
    ): Promise<void> {
      await httpClient.put(`/api/v1/admin/shared-games/${gameId}/errata/${errataId}`, request);
    },

    /**
     * Delete errata (ADMIN/EDITOR)
     *
     * @param gameId - Game UUID
     * @param errataId - Errata UUID
     */
    async deleteErrata(gameId: string, errataId: string): Promise<void> {
      await httpClient.delete(`/api/v1/admin/shared-games/${gameId}/errata/${errataId}`);
    },

    // ========== Document Management (Issue #2391 Sprint 1) ==========

    /**
     * Get all documents for a shared game (Admin/Editor)
     *
     * @param gameId - The game UUID
     * @param type - Optional filter by document type
     * @returns List of documents
     */
    async getDocuments(
      gameId: string,
      type?: SharedGameDocumentTypeNumeric
    ): Promise<SharedGameDocument[]> {
      const queryParams = type !== undefined ? `?type=${type}` : '';
      const result = await httpClient.get(
        `/api/v1/admin/shared-games/${gameId}/documents${queryParams}`,
        z.array(SharedGameDocumentSchema)
      );
      return result ?? [];
    },

    /**
     * Get active documents for a shared game (Admin/Editor)
     *
     * @param gameId - The game UUID
     * @returns List of active documents
     */
    async getActiveDocuments(gameId: string): Promise<SharedGameDocument[]> {
      const result = await httpClient.get(
        `/api/v1/admin/shared-games/${gameId}/documents/active`,
        z.array(SharedGameDocumentSchema)
      );
      return result ?? [];
    },

    /**
     * Add a document to a shared game (Admin/Editor)
     *
     * @param gameId - The game UUID
     * @param request - Document data
     * @returns Created document ID
     */
    async addDocument(gameId: string, request: AddDocumentRequest): Promise<CreatedResponse> {
      const result = await httpClient.post(
        `/api/v1/admin/shared-games/${gameId}/documents`,
        request,
        CreatedResponseSchema
      );
      return result;
    },

    /**
     * Set a document version as active (Admin/Editor)
     *
     * @param gameId - The game UUID
     * @param documentId - The document UUID
     */
    async setActiveDocument(gameId: string, documentId: string): Promise<void> {
      await httpClient.post(
        `/api/v1/admin/shared-games/${gameId}/documents/${documentId}/set-active`,
        {}
      );
    },

    /**
     * Remove a document from a shared game (Admin/Editor)
     *
     * @param gameId - The game UUID
     * @param documentId - The document UUID
     */
    async removeDocument(gameId: string, documentId: string): Promise<void> {
      await httpClient.delete(`/api/v1/admin/shared-games/${gameId}/documents/${documentId}`);
    },

    // ========== BGG Import Flow (Admin Add from BGG) ==========

    /**
     * Search BoardGameGeek for games (ADMIN/EDITOR)
     *
     * Used for autocomplete in the add-from-BGG flow.
     *
     * @param query - Search query (game name)
     * @param exact - Whether to search for exact match only
     * @returns List of BGG search results
     */
    async searchBgg(query: string, exact = false): Promise<BggSearchResult[]> {
      const queryParams = new URLSearchParams();
      queryParams.set('query', query);
      if (exact) queryParams.set('exact', 'true');

      const result = await httpClient.get(
        `/api/v1/admin/shared-games/bgg/search?${queryParams.toString()}`,
        z.array(BggSearchResultSchema)
      );
      return result ?? [];
    },

    /**
     * Check if a game with given BGG ID already exists (ADMIN/EDITOR)
     *
     * Returns both existing game data and fresh BGG data for diff comparison.
     * Used to detect duplicates before import and propose updates.
     *
     * @param bggId - BoardGameGeek game ID
     * @returns Duplicate check result with existing and BGG data
     */
    async checkBggDuplicate(bggId: number): Promise<BggDuplicateCheckResult> {
      const result = await httpClient.get(
        `/api/v1/admin/shared-games/bgg/check-duplicate/${bggId}`,
        BggDuplicateCheckResultSchema
      );
      return (
        result ?? { isDuplicate: false, existingGameId: null, existingGame: null, bggData: null }
      );
    },

    /**
     * Import a new game from BoardGameGeek (ADMIN/EDITOR)
     *
     * Creates a new SharedGame in Draft status with data from BGG.
     *
     * @param bggId - BoardGameGeek game ID
     * @returns Created game ID
     */
    async importFromBgg(bggId: number): Promise<string> {
      const result = await httpClient.post<CreatedResponse>(
        '/api/v1/admin/shared-games/import-bgg',
        { bggId },
        CreatedResponseSchema
      );
      return result.id;
    },

    /**
     * Update existing game from BGG data (ADMIN/EDITOR)
     *
     * Updates an existing game with fresh data from BGG.
     * Supports selective field updates via fieldsToUpdate parameter.
     *
     * @param gameId - Existing game UUID
     * @param request - BGG ID and optional fields to update
     * @returns Updated game ID
     */
    async updateFromBgg(gameId: string, request: UpdateFromBggRequest): Promise<string> {
      const result = await httpClient.put<string>(
        `/api/v1/admin/shared-games/${gameId}/update-from-bgg`,
        request,
        z.string().uuid()
      );
      return result;
    },

    // ========== PDF Wizard Upload (Issue #4168) ==========

    /**
     * Upload PDF for wizard import workflow (ADMIN/EDITOR)
     * Issue #4168: Wizard-specific upload endpoint
     *
     * Uploads PDF to temporary storage for wizard processing.
     * Does not require gameId (wizard-specific endpoint).
     *
     * @param file - PDF file to upload
     * @param onProgress - Optional progress callback (0-100)
     * @returns Upload result with documentId
     */
    async wizardUploadPdf(
      file: File,
      onProgress?: (percent: number) => void
    ): Promise<{ documentId: string; fileName: string }> {
      const formData = new FormData();
      formData.append('file', file);

      // Backend returns TempPdfUploadResult: { success, fileId, filePath, fileSizeBytes, errorMessage }
      const BackendResultSchema = z.object({
        success: z.boolean(),
        fileId: z.string().nullable(),
        filePath: z.string().nullable(),
        fileSizeBytes: z.number(),
        errorMessage: z.string().nullable().optional(),
      });

      // Use XMLHttpRequest for progress tracking
      return new Promise((resolve, reject) => {
        const xhr = new XMLHttpRequest();

        xhr.upload.addEventListener('progress', e => {
          if (e.lengthComputable && onProgress) {
            const percent = Math.round((e.loaded / e.total) * 100);
            onProgress(percent);
          }
        });

        xhr.addEventListener('load', () => {
          if (xhr.status >= 200 && xhr.status < 300) {
            try {
              const response = JSON.parse(xhr.responseText);
              const validated = BackendResultSchema.parse(response);

              if (!validated.success || !validated.fileId) {
                reject(new Error(validated.errorMessage ?? 'Upload failed'));
                return;
              }

              // Map backend fields to frontend expected shape
              resolve({
                documentId: validated.fileId,
                fileName: file.name,
              });
            } catch (_error) {
              reject(new Error('Invalid response format'));
            }
          } else {
            try {
              const errorBody = JSON.parse(xhr.responseText);
              reject(
                new Error(errorBody.error ?? `Upload failed: ${xhr.status} ${xhr.statusText}`)
              );
            } catch {
              reject(new Error(`Upload failed: ${xhr.status} ${xhr.statusText}`));
            }
          }
        });

        xhr.addEventListener('error', () => reject(new Error('Network error')));
        xhr.addEventListener('abort', () => reject(new Error('Upload cancelled')));

        xhr.open('POST', '/api/v1/admin/shared-games/wizard/upload-pdf');
        xhr.send(formData);
      });
    },

    // ========== PDF Wizard Preview & BGG ==========

    /**
     * Get PDF preview with extracted metadata and BGG suggestions (ADMIN/EDITOR)
     * GET /api/v1/admin/shared-games/wizard/pdf/preview?filePath=...
     *
     * Step 2: Extracts game metadata from uploaded PDF, fetches BGG match suggestions,
     * and checks for duplicate games by title.
     */
    async wizardGetPreview(filePath: string): Promise<WizardPdfPreview | null> {
      const BggSuggestionSchema = z.object({
        bggId: z.number(),
        name: z.string(),
        yearPublished: z.number().nullable().optional(),
        thumbnailUrl: z.string().nullable().optional(),
        type: z.string(),
      });

      const GameMetadataSchema = z.object({
        title: z.string().nullable().optional(),
        year: z.number().nullable().optional(),
        minPlayers: z.number().nullable().optional(),
        maxPlayers: z.number().nullable().optional(),
        playingTime: z.number().nullable().optional(),
        minAge: z.number().nullable().optional(),
        description: z.string().nullable().optional(),
        confidenceScore: z.number(),
      });

      const PreviewSchema = z.object({
        extractedMetadata: GameMetadataSchema,
        bggSuggestions: z.array(BggSuggestionSchema),
        hasDuplicateWarning: z.boolean(),
        duplicateTitles: z.array(z.string()),
        extractionConfidence: z.number(),
        meetsQualityThreshold: z.boolean(),
      });

      return httpClient.get(
        `/api/v1/admin/shared-games/wizard/pdf/preview?filePath=${encodeURIComponent(filePath)}`,
        PreviewSchema
      );
    },

    /**
     * Search BGG games by title (ADMIN/EDITOR)
     * GET /api/v1/admin/shared-games/wizard/bgg/search?query=...&exact=...
     *
     * Step 3a: Searches BoardGameGeek API for games matching the query.
     */
    async wizardBggSearch(
      query: string,
      exact: boolean = false
    ): Promise<WizardBggSearchResult[] | null> {
      const BggSearchResultSchema = z.object({
        bggId: z.number(),
        name: z.string(),
        yearPublished: z.number().nullable().optional(),
        thumbnailUrl: z.string().nullable().optional(),
        type: z.string(),
      });

      return httpClient.get(
        `/api/v1/admin/shared-games/wizard/bgg/search?query=${encodeURIComponent(query)}&exact=${exact}`,
        z.array(BggSearchResultSchema)
      );
    },

    /**
     * Get BGG game details by ID (ADMIN/EDITOR)
     * GET /api/v1/admin/shared-games/wizard/bgg/{bggId}
     *
     * Step 3b: Fetches detailed game information from BoardGameGeek API.
     */
    async wizardBggDetails(bggId: number): Promise<WizardBggGameDetails | null> {
      const BggGameDetailsSchema = z.object({
        bggId: z.number(),
        name: z.string(),
        description: z.string().nullable().optional(),
        yearPublished: z.number().nullable().optional(),
        minPlayers: z.number().nullable().optional(),
        maxPlayers: z.number().nullable().optional(),
        playingTime: z.number().nullable().optional(),
        minPlayTime: z.number().nullable().optional(),
        maxPlayTime: z.number().nullable().optional(),
        minAge: z.number().nullable().optional(),
        averageRating: z.number().nullable().optional(),
        bayesAverageRating: z.number().nullable().optional(),
        usersRated: z.number().nullable().optional(),
        averageWeight: z.number().nullable().optional(),
        thumbnailUrl: z.string().nullable().optional(),
        imageUrl: z.string().nullable().optional(),
        categories: z.array(z.string()),
        mechanics: z.array(z.string()),
        designers: z.array(z.string()),
        publishers: z.array(z.string()),
      });

      return httpClient.get(`/api/v1/admin/shared-games/wizard/bgg/${bggId}`, BggGameDetailsSchema);
    },

    // ========== PDF Wizard Create Game ==========

    /**
     * Create SharedGame from wizard data (ADMIN/EDITOR)
     * POST /api/v1/admin/shared-games/wizard/create
     *
     * Final wizard step: creates game from extracted metadata + optional BGG enrichment.
     */
    async wizardCreateGame(request: {
      pdfDocumentId: string;
      extractedTitle: string;
      minPlayers?: number | null;
      maxPlayers?: number | null;
      playingTimeMinutes?: number | null;
      minAge?: number | null;
      selectedBggId?: number | null;
    }): Promise<WizardCreateGameResult> {
      const ResultSchema = z.object({
        gameId: z.string(),
        approvalStatus: z.string(),
        qualityScore: z.number(),
        duplicateWarning: z.boolean(),
        duplicateTitles: z.array(z.string()),
        bggEnrichmentApplied: z.boolean(),
        enrichedWithBggId: z.number().nullable().optional(),
      });

      return httpClient.post('/api/v1/admin/shared-games/wizard/create', request, ResultSchema);
    },

    // ========== KB Cards (Issue #4925 + #4926) ==========

    /**
     * Get KB cards (indexed vector documents) for a shared game (ADMIN/EDITOR)
     * GET /api/v1/admin/shared-games/{gameId}/kb-cards?status=completed
     *
     * @param gameId - Game UUID
     * @param status - Optional filter: pending|processing|completed|failed
     * @returns Array of KB card DTOs
     */
    async getKbCards(gameId: string, status?: string): Promise<KbCardDto[]> {
      const path = status
        ? `/api/v1/admin/shared-games/${gameId}/kb-cards?status=${encodeURIComponent(status)}`
        : `/api/v1/admin/shared-games/${gameId}/kb-cards`;
      const result = await httpClient.get(path, kbCardDtoSchema.array());
      return result ?? [];
    },

    // ========== User-Facing Document Access ==========

    /**
     * Get active documents for a shared game (Authenticated user)
     * GET /api/v1/shared-games/{gameId}/documents
     *
     * Returns only active documents. Access requires the game to be RAG-public
     * or the user to have the game in their library.
     *
     * @param gameId - Game UUID
     * @returns List of active documents (may be empty if access is denied)
     */
    async getDocumentsForUser(gameId: string): Promise<SharedGameDocument[]> {
      const result = await httpClient.get(
        `/api/v1/shared-games/${gameId}/documents`,
        z.array(SharedGameDocumentSchema)
      );
      return result ?? [];
    },

    // ========== Rulebook Analysis (Issue #5454) ==========

    /**
     * Get all active rulebook analyses for a game (PUBLIC)
     * GET /api/v1/shared-games/{gameId}/analysis
     *
     * @param gameId - Game UUID
     * @returns List of active rulebook analyses
     */
    async getGameAnalysis(gameId: string): Promise<RulebookAnalysisDto[]> {
      const result = await httpClient.get(
        `/api/v1/shared-games/${gameId}/analysis`,
        z.array(RulebookAnalysisDtoSchema)
      );
      return result ?? [];
    },

    // ========== Public Mechanic Card (ME-M1.6, Issue #528) ==========

    /**
     * Get the published, login-gated mechanic card for a game (AUTHENTICATED).
     * GET /api/v1/games/{gameId}/card — `gameId` is the sharedGameId.
     *
     * Returns `null` when the backend responds 404 (no published card, or the
     * card was suppressed/taken down) so the caller can render `notFound()`.
     * All other failures (5xx / network / schema) propagate so the caller can
     * distinguish "gone" from "broken".
     *
     * @param gameId - SharedGame UUID
     * @returns The published card, or null when 404
     */
    async getPublishedMechanicCard(gameId: string): Promise<PublishedMechanicCardDto | null> {
      if (
        !gameId ||
        !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(gameId)
      ) {
        return null;
      }
      try {
        return await httpClient.get(
          MECHANIC_CARD_ROUTES.card(gameId),
          PublishedMechanicCardDtoSchema
        );
      } catch (error) {
        // 404 = no published card OR suppressed/taken down → caller calls notFound().
        if (isNotFoundError(error)) {
          return null;
        }
        throw error;
      }
    },

    /**
     * Submit per-claim feedback on a published mechanic card (AUTHENTICATED).
     * POST /api/v1/mechanic-cards/{cardId}/feedback — ME-M3.1, Issue #533.
     *
     * The endpoint is status-only (201 created · 200 updated · 404 · 429 · 401)
     * so we don't parse a response body. Non-2xx responses are converted to the
     * typed `ApiError` subclass (`NotFoundError` / `RateLimitError` / …) via
     * `createApiError` so callers can branch on `instanceof`. A raw fetch is used
     * (rather than `httpClient.post`) because a status-only 200/201 may carry an
     * empty body, which `response.json()` would choke on.
     *
     * `errorType` is meaningful only for a 👎; it MUST be null for a 👍.
     *
     * @param cardId - Published card UUID (the card the claim belongs to)
     * @param body - Feedback payload
     */
    async submitMechanicCardFeedback(
      cardId: string,
      body: SubmitMechanicCardFeedbackBody
    ): Promise<void> {
      const path = MECHANIC_CARD_FEEDBACK_ROUTES.feedback(cardId);
      const response = await fetch(`${getApiBase()}${path}`, {
        method: 'POST',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      });
      if (!response.ok) {
        throw await createApiError(path, response);
      }
    },

    // ========== Admin PDF Upload (Issue #4922 + #4926) ==========

    /**
     * Upload a PDF for a shared game as admin (ADMIN/EDITOR)
     * POST /api/v1/admin/shared-games/{gameId}/documents/upload (multipart/form-data)
     *
     * @param gameId - Game UUID
     * @param formData - FormData with fields: file, documentType, version, setAsActive, tags
     * @param onProgress - Optional XHR progress callback (0-100)
     * @returns Upload result with pdfDocumentId and processingStatus
     */
    async uploadDocument(
      gameId: string,
      formData: FormData,
      onProgress?: (percent: number) => void
    ): Promise<{ pdfDocumentId: string; sharedGameDocumentId: string; processingStatus: string }> {
      const UploadResultSchema = z.object({
        pdfDocumentId: z.string().uuid(),
        sharedGameDocumentId: z.string().uuid(),
        processingStatus: z.string(),
      });

      return new Promise((resolve, reject) => {
        const xhr = new XMLHttpRequest();

        if (onProgress) {
          xhr.upload.addEventListener('progress', e => {
            if (e.lengthComputable) onProgress(Math.round((e.loaded / e.total) * 100));
          });
        }

        xhr.addEventListener('load', () => {
          if (xhr.status >= 200 && xhr.status < 300) {
            try {
              const parsed = UploadResultSchema.parse(JSON.parse(xhr.responseText));
              resolve(parsed);
            } catch {
              reject(new Error('Invalid response format'));
            }
          } else {
            try {
              const err = JSON.parse(xhr.responseText) as { error?: string };
              reject(new Error(err.error ?? `Upload failed: ${xhr.status}`));
            } catch {
              reject(new Error(`Upload failed: ${xhr.status} ${xhr.statusText}`));
            }
          }
        });

        xhr.addEventListener('error', () => reject(new Error('Network error during upload')));
        xhr.addEventListener('abort', () => reject(new Error('Upload cancelled')));

        // Use relative URL so requests route through the Next.js API proxy
        xhr.open('POST', `/api/v1/admin/shared-games/${gameId}/documents/upload`);
        xhr.send(formData);
      });
    },

    // ========== Distinct Metadata (for autocomplete) ==========

    /**
     * Get distinct categories, mechanics, designers, and publishers (ADMIN/EDITOR)
     *
     * Used to populate autocomplete inputs when creating or editing shared games.
     *
     * @returns Object with sorted distinct name arrays for each metadata type
     */
    async getDistinctMetadata(): Promise<{
      categories: string[];
      mechanics: string[];
      designers: string[];
      publishers: string[];
    }> {
      const DistinctMetadataSchema = z.object({
        categories: z.array(z.string()),
        mechanics: z.array(z.string()),
        designers: z.array(z.string()),
        publishers: z.array(z.string()),
      });
      const result = await httpClient.get(
        '/api/v1/admin/shared-games/metadata/distinct',
        DistinctMetadataSchema
      );
      return result ?? { categories: [], mechanics: [], designers: [], publishers: [] };
    },

    // ========== RAG Readiness ==========

    /** Get cross-BC RAG readiness status for a shared game (Admin only) */
    async getGameRagReadiness(gameId: string): Promise<GameRagReadiness | null> {
      return httpClient.get(
        `/api/v1/admin/shared-games/${gameId}/rag-readiness`,
        GameRagReadinessSchema
      );
    },

    // ========== Recently Processed Documents ==========

    /**
     * Get recently processed PDF documents across all shared games (ADMIN)
     * GET /api/v1/admin/shared-games/recently-processed?limit={limit}
     *
     * @param limit - Max number of results (default 10)
     * @returns List of recently processed documents
     */
    async getRecentlyProcessed(limit = 10): Promise<RecentlyProcessedDocument[]> {
      const result = await httpClient.get(
        `/api/v1/admin/shared-games/recently-processed?limit=${limit}`,
        z.array(RecentlyProcessedDocumentSchema)
      );
      return result ?? [];
    },

    // ========== Seeding & Enrichment (BGG queue) ==========

    /**
     * Get seeding status for all shared games (ADMIN ONLY)
     * GET /api/v1/admin/shared-games/seeding-status
     *
     * Returns all games with their GameDataStatus for seeding progress tracking.
     *
     * @returns List of games with seeding status
     */
    async getSeedingStatus(): Promise<SeedingGameList> {
      const result = await httpClient.get(
        '/api/v1/admin/shared-games/seeding-status',
        SeedingGameListSchema
      );
      return result ?? [];
    },

    /**
     * Get BGG import queue status (ADMIN ONLY)
     * GET /api/v1/admin/bgg-queue/status
     */
    async getBggQueueStatus(): Promise<BggQueueStatus> {
      const result = await httpClient.get('/api/v1/admin/bgg-queue/status', BggQueueStatusSchema);
      return result ?? { totalQueued: 0, totalProcessing: 0, items: [] };
    },

    /**
     * Enqueue a batch of BGG IDs for enrichment (ADMIN ONLY)
     * POST /api/v1/admin/bgg-queue/batch
     *
     * @param bggIds - Array of BoardGameGeek IDs to enqueue
     */
    async enqueueBggEnrichment(bggIds: number[]): Promise<void> {
      await httpClient.post('/api/v1/admin/bgg-queue/batch', { bggIds });
    },

    /**
     * Re-enqueue failed BGG games for enrichment (ADMIN ONLY)
     * POST /api/v1/admin/bgg-queue/batch
     * Reuses batch endpoint — failed games are accepted for re-queue.
     */
    async retryBggEnrichment(bggIds: number[]): Promise<void> {
      await httpClient.post('/api/v1/admin/bgg-queue/batch', { bggIds });
    },

    /**
     * Download the seeding tracking export as an Excel file (ADMIN ONLY)
     * GET /api/v1/admin/shared-games/tracking-export
     *
     * Uses raw fetch because httpClient.get() parses JSON; blob download requires
     * the raw response body.
     */
    // ========== PDF Import Wizard v2 (5-step flow) ==========

    /**
     * Extract game metadata from an already-uploaded PDF (by PdfDocumentId).
     * GET /api/v1/admin/shared-games/extract-metadata/{pdfId}
     */
    async extractMetadataByPdfId(pdfId: string): Promise<WizardExtractedMetadata | null> {
      // #4459: the backend's names, and a null title — that is the empty result
      // (`GameMetadataDto.CreateEmpty()`) whenever the extraction finds nothing.
      const MetadataSchema = z.object({
        title: z.string().nullable().optional(),
        year: z.number().nullable().optional(),
        description: z.string().nullable().optional(),
        minPlayers: z.number().nullable().optional(),
        maxPlayers: z.number().nullable().optional(),
        playingTime: z.number().nullable().optional(),
        minAge: z.number().nullable().optional(),
        publishers: z.array(z.string()).nullable().optional(),
        designers: z.array(z.string()).nullable().optional(),
        categories: z.array(z.string()).nullable().optional(),
        mechanics: z.array(z.string()).nullable().optional(),
        confidenceScore: z.number().nullable().optional(),
      });
      return httpClient.get(
        `/api/v1/admin/shared-games/extract-metadata/${encodeURIComponent(pdfId)}`,
        MetadataSchema
      );
    },

    /**
     * Step 1 of the import wizard: creates the draft game the rulebook is uploaded for (#4401).
     * POST /api/v1/admin/shared-games/import-from-pdf/start
     */
    async startGameImport(title: string): Promise<{ gameId: string }> {
      const result = await httpClient.post(
        '/api/v1/admin/shared-games/import-from-pdf/start',
        { title },
        z.object({ gameId: z.string().uuid() })
      );
      return result!;
    },

    /**
     * Chunked upload for the wizard: init → chunks → complete, for the draft game.
     * #4401: the upload needs a game — without one the init answers 422 — and a PDF uploaded for
     * its game is tied to it and indexed by the upload itself.
     * Returns { pdfDocumentId, fileName }.
     */
    async wizardChunkedUpload(
      file: File,
      gameId: string,
      onProgress?: (percent: number) => void
    ): Promise<{ pdfDocumentId: string; fileName: string }> {
      const baseUrl = getApiBase();
      const CHUNK_SIZE = 10 * 1024 * 1024; // 10 MB

      const initRes = await fetch(`${baseUrl}/api/v1/ingest/pdf/chunked/init`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        credentials: 'include',
        body: JSON.stringify({ gameId, fileName: file.name, totalFileSize: file.size }),
      });
      if (!initRes.ok) {
        throw new Error(await readUploadError(initRes, 'Failed to initialize upload'));
      }
      const initData = (await initRes.json()) as {
        sessionId: string;
        totalChunks: number;
        chunkSizeBytes: number;
      };
      const { sessionId, totalChunks } = initData;

      // Upload chunks
      for (let i = 0; i < totalChunks; i++) {
        const start = i * CHUNK_SIZE;
        const end = Math.min(start + CHUNK_SIZE, file.size);
        const chunk = file.slice(start, end);

        const formData = new FormData();
        formData.append('sessionId', sessionId);
        formData.append('chunkIndex', i.toString());
        formData.append('chunk', chunk, `chunk-${i}`);

        const chunkRes = await fetch(`${baseUrl}/api/v1/ingest/pdf/chunked/chunk`, {
          method: 'POST',
          credentials: 'include',
          body: formData,
        });
        if (!chunkRes.ok) {
          throw new Error(
            await readUploadError(chunkRes, `Chunk ${i + 1}/${totalChunks} upload failed`)
          );
        }
        const chunkData = (await chunkRes.json()) as { progressPercentage: number };
        onProgress?.(chunkData.progressPercentage ?? Math.round(((i + 1) / totalChunks) * 100));
      }

      // Complete
      const completeRes = await fetch(`${baseUrl}/api/v1/ingest/pdf/chunked/complete`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        credentials: 'include',
        body: JSON.stringify({ sessionId }),
      });
      if (!completeRes.ok) {
        throw new Error(await readUploadError(completeRes, 'Failed to complete upload'));
      }
      const completeData = (await completeRes.json()) as {
        success: boolean;
        documentId: string;
        fileName: string;
      };
      if (!completeData.success || !completeData.documentId) {
        throw new Error('Upload incomplete: no documentId returned');
      }
      return {
        pdfDocumentId: completeData.documentId,
        fileName: completeData.fileName ?? file.name,
      };
    },

    /**
     * Step 4 of the import wizard: completes the draft game with the reviewed metadata and
     * registers the uploaded PDF as its rulebook.
     * POST /api/v1/admin/shared-games/import-from-pdf
     */
    async importGameFromPdf(request: ImportGameFromPdfRequest): Promise<ImportGameFromPdfResult> {
      const ResultSchema = z.object({
        gameId: z.string(),
        pdfDocumentId: z.string(),
        indexingStatus: z.string(),
        warning: z.string().nullable().optional(),
      });
      const result = await httpClient.post<z.infer<typeof ResultSchema>>(
        '/api/v1/admin/shared-games/import-from-pdf',
        request,
        ResultSchema
      );
      return result!;
    },

    /**
     * Make a page of one of the game's PDFs its cover (ADMIN/EDITOR, #4413).
     * POST /api/v1/admin/shared-games/{gameId}/pdf-cover
     *
     * The PDF must be ready (409 otherwise): rendering writes the PDF row, which the upload still
     * holds while it processes it. 503 `cover_render_unavailable` when the page renderer is down.
     */
    async setPdfCoverFromPage(
      gameId: string,
      pdfDocumentId: string,
      pageNumber: number
    ): Promise<void> {
      await httpClient.post(
        `/api/v1/admin/shared-games/${encodeURIComponent(gameId)}/pdf-cover`,
        { pdfDocumentId, pageNumber },
        z.object({ coverR2Key: z.string() })
      );
    },

    /**
     * Get a single PDF page as JPEG image.
     * GET /api/v1/ingest/pdf/{pdfId}/page-image?page=N
     * Returns a blob URL string.
     */
    getPdfPageImageUrl(pdfId: string, page: number): string {
      return `${getApiBase()}/api/v1/ingest/pdf/${encodeURIComponent(pdfId)}/page-image?page=${page}`;
    },

    // ========== Cover-da-PDF (Task 8, Game Cover-da-PDF plan) ==========

    /**
     * Propose a PDF page as a game cover (AUTHENTICATED).
     * POST /api/v1/games/{gameId}/cover/propose-from-pdf
     *
     * Materializes the given page as a pending cover image and creates a
     * Pending CoverChange share request for admin review. If the render step
     * (SmolDocling) fails, the backend responds 503 with
     * `{ error: "cover_render_unavailable" }` — a non-blocking failure the
     * caller should surface as a retryable message, not a hard error.
     *
     * @param gameId - SharedGame UUID
     * @param pdfDocumentId - Source PDF UUID
     * @param pageNumber - 1-based page number to render as the cover
     * @returns The created share request ID
     */
    async proposeCoverFromPdf(
      gameId: string,
      pdfDocumentId: string,
      pageNumber: number
    ): Promise<{ shareRequestId: string }> {
      const Schema = z.object({ shareRequestId: z.string() });
      const result = await httpClient.post<z.infer<typeof Schema>>(
        `/api/v1/games/${encodeURIComponent(gameId)}/cover/propose-from-pdf`,
        { pdfDocumentId, pageNumber },
        Schema
      );
      return result!;
    },

    /**
     * Search knowledge base for a game (RAG test in Step 5).
     * POST /api/v1/knowledge-base/search
     */
    async searchKnowledgeBase(gameId: string, query: string): Promise<KnowledgeBaseSearchResult> {
      const ChunkSchema = z.object({
        text: z.string(),
        pageNumber: z.number().nullable().optional(),
        score: z.number().nullable().optional(),
        documentTitle: z.string().nullable().optional(),
      });
      const ResultSchema = z.object({
        answer: z.string().nullable().optional(),
        chunks: z.array(ChunkSchema),
        queryId: z.string().nullable().optional(),
      });
      const result = await httpClient.post<z.infer<typeof ResultSchema>>(
        '/api/v1/knowledge-base/search',
        { gameId, query, topK: 5 },
        ResultSchema
      );
      return result!;
    },

    async downloadTrackingExport(): Promise<void> {
      const path = '/api/v1/admin/shared-games/tracking-export';
      const response = await fetch(`${getApiBase()}${path}`, {
        method: 'GET',
        credentials: 'include',
      });
      if (!response.ok) {
        throw new Error(`Export failed: ${response.status} ${response.statusText}`);
      }

      // Extract filename from Content-Disposition header
      const contentDisposition = response.headers.get('Content-Disposition');
      let filename = `seeding-tracking-${Date.now()}.xlsx`;
      if (contentDisposition) {
        const match = contentDisposition.match(/filename[^;=\n]*=((['"]).*?\2|[^;\n]*)/);
        if (match?.[1]) {
          filename = match[1].replace(/['"]/g, '');
        }
      }

      const blob = await response.blob();
      downloadFile(blob, filename);
    },
  };
}

/**
 * Type for the shared games client instance
 */
export type SharedGamesClient = ReturnType<typeof createSharedGamesClient>;
