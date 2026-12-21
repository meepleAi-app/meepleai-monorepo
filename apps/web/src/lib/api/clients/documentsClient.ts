/**
 * Documents API Client
 *
 * Issue #2051: Multi-document upload API client
 *
 * Handles document collection operations:
 * - Create collections with initial documents
 * - List collections for a game
 * - Add documents to existing collections
 * - Remove documents from collections
 *
 * #3954: `updateCollection`, `deleteCollection`, `listDocuments` and `reorderDocument` went. Their
 * routes do not exist on the backend, and only their own tests called them. A collection's
 * documents arrive inside `DocumentCollection.documents`.
 */

import { z } from 'zod';

import {
  type CreateDocumentCollectionRequest,
  type DocumentCollection,
  type CollectionDocument,
  type AddDocumentToCollectionRequest,
  documentCollectionSchema,
  collectionDocumentSchema,
} from '../schemas/documents.schemas';
import { PdfDocumentDtoSchema, type PdfDocumentDto } from '../schemas/pdf.schemas';

import type { HttpClient } from '../core/httpClient';

export interface DocumentsClient {
  /**
   * Get all PDF documents for a game (Issue #2051)
   *
   * @param gameId - The game ID
   * @returns List of PDF documents
   */
  getDocumentsByGame(gameId: string): Promise<PdfDocumentDto[]>;

  /**
   * Create a new document collection
   *
   * @param gameId - The game ID
   * @param request - Collection creation request
   * @returns Created document collection
   */
  createCollection(
    gameId: string,
    request: CreateDocumentCollectionRequest
  ): Promise<DocumentCollection>;

  /**
   * List all collections for a game
   *
   * @param gameId - The game ID
   * @returns Array of document collections
   */
  listCollections(gameId: string): Promise<DocumentCollection[]>;

  /**
   * Get a specific collection by ID
   *
   * @param gameId - The game ID
   * @param collectionId - The collection ID
   * @returns Document collection with details
   */
  getCollection(gameId: string, collectionId: string): Promise<DocumentCollection>;

  /**
   * Add a document to a collection
   *
   * @param gameId - The game ID
   * @param collectionId - The collection ID
   * @param request - Add document request
   * @returns Added document details
   */
  addDocument(
    gameId: string,
    collectionId: string,
    request: AddDocumentToCollectionRequest
  ): Promise<CollectionDocument>;

  /**
   * Remove a document from a collection
   *
   * @param gameId - The game ID
   * @param collectionId - The collection ID
   * @param documentId - The document ID
   */
  removeDocument(gameId: string, collectionId: string, documentId: string): Promise<void>;

  /**
   * Accept copyright disclaimer for a PDF document (Issue #5446)
   */
  acceptDisclaimer(pdfId: string): Promise<{ success: boolean; message: string }>;

  /**
   * Toggle RAG active flag for a PDF document (Issue #5446)
   */
  setActiveForRag(
    pdfId: string,
    isActive: boolean
  ): Promise<{ success: boolean; message: string; isActive: boolean }>;

  /**
   * Reclassify a document's category, base document, and version label (Issue #5447)
   */
  reclassifyDocument(
    pdfId: string,
    request: {
      category: string;
      baseDocumentId?: string | null;
      versionLabel?: string | null;
    }
  ): Promise<{ success: boolean; message: string; pdfId: string }>;
}

export function createDocumentsClient({ httpClient }: { httpClient: HttpClient }): DocumentsClient {
  return {
    async getDocumentsByGame(gameId) {
      const response = await httpClient.get<{ pdfs: PdfDocumentDto[] }>(
        `/api/v1/games/${gameId}/pdfs`
      );
      return z.array(PdfDocumentDtoSchema).parse(response?.pdfs ?? []);
    },

    async createCollection(gameId, request) {
      const response = await httpClient.post<DocumentCollection>(
        `/api/v1/games/${gameId}/document-collections`,
        request
      );
      return documentCollectionSchema.parse(response);
    },

    async listCollections(gameId) {
      const response = await httpClient.get<DocumentCollection[]>(
        `/api/v1/games/${gameId}/document-collections`
      );
      return z.array(documentCollectionSchema).parse(response);
    },

    async getCollection(gameId, collectionId) {
      const response = await httpClient.get<DocumentCollection>(
        `/api/v1/games/${gameId}/document-collections/${collectionId}`
      );
      return documentCollectionSchema.parse(response);
    },

    async addDocument(gameId, collectionId, request) {
      const response = await httpClient.post<CollectionDocument>(
        `/api/v1/games/${gameId}/document-collections/${collectionId}/documents`,
        request
      );
      return collectionDocumentSchema.parse(response);
    },

    async removeDocument(gameId, collectionId, documentId) {
      await httpClient.delete(
        `/api/v1/games/${gameId}/document-collections/${collectionId}/documents/${documentId}`
      );
    },

    async acceptDisclaimer(pdfId) {
      return await httpClient.post<{ success: boolean; message: string }>(
        `/api/v1/documents/${pdfId}/accept-disclaimer`,
        {}
      );
    },

    async setActiveForRag(pdfId, isActive) {
      return await httpClient.patch<{ success: boolean; message: string; isActive: boolean }>(
        `/api/v1/documents/${pdfId}/active`,
        { isActive }
      );
    },

    async reclassifyDocument(pdfId, request) {
      return await httpClient.patch<{ success: boolean; message: string; pdfId: string }>(
        `/api/v1/documents/${pdfId}/classify`,
        request
      );
    },
  };
}
