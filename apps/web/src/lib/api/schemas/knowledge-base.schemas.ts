/**
 * Knowledge Base Status API Schemas (Issue #4065)
 *
 * Zod schemas for validating Knowledge Base embedding status responses.
 * Used by useEmbeddingStatus hook for RAG readiness polling.
 */

import { z } from 'zod';

// ========== Embedding Status Enum ==========

export const EmbeddingStatusSchema = z.enum([
  'Pending',
  'Extracting',
  'Chunking',
  'Embedding',
  'Completed',
  'Failed',
]);

export type EmbeddingStatus = z.infer<typeof EmbeddingStatusSchema>;

// ========== KB Status Response ==========

/**
 * Knowledge Base embedding status response.
 * Returned by GET /api/v1/knowledge-base/{gameId}/status
 */
export const KnowledgeBaseStatusSchema = z.object({
  /** Current embedding pipeline status */
  status: EmbeddingStatusSchema,
  /** Overall progress percentage (0-100) */
  progress: z.number().min(0).max(100),
  /** Total number of chunks to process */
  totalChunks: z.number().int().nonnegative(),
  /** Number of chunks processed so far */
  processedChunks: z.number().int().nonnegative(),
  /** Error message if status is Failed */
  errorMessage: z.string().nullable().optional(),
  /** Game name for notification display */
  gameName: z.string().optional(),
  /**
   * #5280: the PDFs of the game with a searchable index that the caller's answers read — the criterion of the library
   * and of the catalog flag. Optional: a server before #5280 does not send it.
   */
  indexedDocumentCount: z.number().int().nonnegative().optional(),
  /**
   * #5280: `DOCUMENT_PROCESSING` or `DOCUMENTS_FAILED` when a question would be refused or flagged, null when nothing
   * blocks it. A string, not an enum: a code the server adds later must not fail the whole status.
   */
  readinessErrorCode: z.string().nullable().optional(),
});

export type KnowledgeBaseStatus = z.infer<typeof KnowledgeBaseStatusSchema>;

// ========== RAG Config Schemas (Issue #5311) ==========

export const GenerationParamsSchema = z.object({
  temperature: z.number().min(0).max(2),
  topK: z.number().int().positive(),
  topP: z.number().min(0).max(1),
  maxTokens: z.number().int().positive(),
});

export const RetrievalParamsSchema = z.object({
  chunkSize: z.number().int().positive(),
  chunkOverlap: z.number().int().min(0).max(50),
  topResults: z.number().int().positive(),
  similarityThreshold: z.number().min(0).max(1),
});

export const RerankerSettingsSchema = z.object({
  enabled: z.boolean(),
  model: z.string(),
  topN: z.number().int().positive(),
});

export const ModelSelectionSchema = z.object({
  primaryModel: z.string(),
  fallbackModel: z.string().nullable(),
  evaluationModel: z.string().nullable(),
});

export const StrategySpecificSettingsSchema = z.object({
  hybridAlpha: z.number().min(0).max(1),
  contextWindow: z.number().int().positive(),
  maxHops: z.number().int().positive(),
});

export const RagConfigSchema = z.object({
  generation: GenerationParamsSchema,
  retrieval: RetrievalParamsSchema,
  reranker: RerankerSettingsSchema,
  models: ModelSelectionSchema,
  strategySpecific: StrategySpecificSettingsSchema,
  activeStrategy: z.string(),
});

export type RagConfigResponse = z.infer<typeof RagConfigSchema>;

// ========== KB Management Schemas (KB-01/02/03/06/08/10) ==========

/**
 * User-facing knowledge base status for a game.
 * Returned by GET /api/v1/games/{gameId}/knowledge-base
 */
export const UserGameKbStatusSchema = z.object({
  gameId: z.string(),
  isIndexed: z.boolean(),
  documentCount: z.number().int().nonnegative(),
  coverageScore: z.number().min(0).max(100),
  coverageLevel: z.enum(['None', 'Basic', 'Standard', 'Complete']),
  suggestedQuestions: z.array(z.string()),
  // #5332: whether the requester may rebuild this KB (POST /games/{id}/kb/reindex), by the server's rule: the
  // owner of a private game, an editor or above on a catalog game. Absent means no: the hub hides the CTA.
  canReindex: z.boolean().optional(),
});

export type UserGameKbStatus = z.infer<typeof UserGameKbStatusSchema>;

/**
 * Admin view of indexed documents for a game's KB.
 * Returned by GET /api/v1/admin/kb/games/{gameId}/documents
 */
export const AdminKbDocumentSchema = z.object({
  id: z.string(),
  pdfDocumentId: z.string(),
  language: z.string(),
  chunkCount: z.number().int().nonnegative(),
  indexingStatus: z.string(),
  indexedAt: z.string(),
  sharedGameId: z.string().optional(),
});

export const AdminGameKbDocumentsSchema = z.object({
  gameId: z.string(),
  documents: z.array(AdminKbDocumentSchema),
});

export type AdminGameKbDocuments = z.infer<typeof AdminGameKbDocumentsSchema>;

/**
 * Admin feedback list (KB-08).
 * Returned by GET /api/v1/admin/kb/feedback. #4469: filtrata per versione del profilo e per gioco,
 * senza UUID digitato a mano; ogni voce dice il gioco, la versione e l'inizio della risposta valutata.
 * L'API scrive i campi nulli come `null`: un feedback senza commento faceva fallire lo schema, che
 * accettava solo una stringa o l'assenza.
 */
export const AdminKbFeedbackItemSchema = z.object({
  id: z.string(),
  userId: z.string(),
  gameId: z.string(),
  gameName: z.string().nullable(),
  chatSessionId: z.string(),
  messageId: z.string(),
  profileVersionId: z.string().nullable(),
  versionNumber: z.number().int().nullable(),
  outcome: z.string(),
  comment: z.string().nullable(),
  createdAt: z.string(),
  answerExcerpt: z.string().nullable(),
});

export const AdminKbFeedbackSchema = z.object({
  total: z.number().int().nonnegative(),
  items: z.array(AdminKbFeedbackItemSchema),
});

export type AdminKbFeedback = z.infer<typeof AdminKbFeedbackSchema>;
export type AdminKbFeedbackItem = z.infer<typeof AdminKbFeedbackItemSchema>;

/**
 * #4469 (ADR-095 fetta 7a): utili e non utili per versione del profilo, e i giochi con feedback.
 * Returned by GET /api/v1/admin/kb/feedback/summary. La voce con `profileVersionId` nullo raccoglie
 * i feedback senza versione.
 */
export const AdminKbFeedbackVersionSchema = z.object({
  profileVersionId: z.string().nullable(),
  versionNumber: z.number().int().nullable(),
  status: z.string().nullable(),
  publishedAt: z.string().nullable(),
  helpful: z.number().int().nonnegative(),
  notHelpful: z.number().int().nonnegative(),
});

export const AdminKbFeedbackGameSchema = z.object({
  gameId: z.string(),
  gameName: z.string().nullable(),
});

export const AdminKbFeedbackSummarySchema = z.object({
  versions: z.array(AdminKbFeedbackVersionSchema),
  games: z.array(AdminKbFeedbackGameSchema),
});

export type AdminKbFeedbackVersion = z.infer<typeof AdminKbFeedbackVersionSchema>;
export type AdminKbFeedbackGame = z.infer<typeof AdminKbFeedbackGameSchema>;
export type AdminKbFeedbackSummary = z.infer<typeof AdminKbFeedbackSummarySchema>;

/**
 * #4470 (ADR-095 fetta 7b, D8): le domande di riferimento dell'agente, in sola lettura.
 * Returned by GET /api/v1/admin/kb/reference-questions. `gameName` è null se il gioco non è più nel
 * catalogo; `games` elenca i giochi con domande, senza filtri, per scegliere il gioco per nome.
 */
export const AdminReferenceQuestionSchema = z.object({
  code: z.string(),
  gameId: z.string(),
  gameName: z.string().nullable(),
  question: z.string(),
  expectedAnswer: z.string(),
  category: z.string(),
  difficulty: z.string(),
  questionType: z.string(),
  sourceReference: z.string(),
  outOfCorpus: z.boolean(),
  inGate: z.boolean(),
});

export const AdminReferenceQuestionGameSchema = z.object({
  gameId: z.string(),
  gameName: z.string().nullable(),
  questionCount: z.number().int().nonnegative(),
});

export const AdminReferenceQuestionsSchema = z.object({
  items: z.array(AdminReferenceQuestionSchema),
  games: z.array(AdminReferenceQuestionGameSchema),
});

export type AdminReferenceQuestion = z.infer<typeof AdminReferenceQuestionSchema>;
export type AdminReferenceQuestionGame = z.infer<typeof AdminReferenceQuestionGameSchema>;
export type AdminReferenceQuestions = z.infer<typeof AdminReferenceQuestionsSchema>;
