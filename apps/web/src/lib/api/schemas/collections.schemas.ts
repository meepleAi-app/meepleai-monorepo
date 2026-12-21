/**
 * Collection schemas and types for generic collection operations.
 * Issue #4263: Phase 2 - Generic UserCollection System
 *
 * The collection client and its hooks called `/api/v1/library/collections/*`, which the backend
 * does not register, and no page used them: they were removed with #3954. What is left is the
 * type the bulk-removal warning dialog renders.
 *
 * @module lib/api/schemas/collections.schemas
 */

// ============================================================================
// Bulk Operations (Issue #4268)
// ============================================================================

/**
 * Aggregated associated data for bulk operations.
 * Used to show total data loss across multiple entities.
 */
export interface BulkAssociatedDataDto {
  /** Total private PDFs that will be deleted */
  totalPrivatePdfs: number;
  /** Total chat sessions that will be deleted */
  totalChatSessions: number;
  /** Total game sessions that will be deleted */
  totalGameSessions: number;
  /** Total checklist items that will be deleted */
  totalChecklistItems: number;
  /** Total custom labels that will be unassigned */
  totalLabels: number;
}
