/**
 * PDF Schema Tests (Issue #3371)
 *
 * Validates that frontend Zod schemas correctly parse backend JSON responses.
 * Tests real-world JSON formats from .NET API serialization.
 */

import { describe, it, expect } from 'vitest';
import {
  EXISTING_PDF_DOCUMENT_ID,
  INGEST_EXISTING_SHARED_BODY,
  INGEST_EXISTING_USER_BODY,
  INGEST_UPLOADED_BODY,
  NEW_DOCUMENT_ID,
} from '@/__tests__/fixtures/pdf-ingest-responses';

import {
  PdfIngestResponseSchema,
  ProcessingProgressSchema,
  ProcessingStepSchema,
  PdfDocumentDtoSchema,
} from '../pdf.schemas';

describe('ProcessingStepSchema', () => {
  it('should accept all valid processing steps', () => {
    const validSteps = [
      'Uploading',
      'Extracting',
      'Chunking',
      'Embedding',
      'Indexing',
      'Completed',
      'Failed',
    ];

    validSteps.forEach(step => {
      const result = ProcessingStepSchema.safeParse(step);
      expect(result.success, `Step "${step}" should be valid`).toBe(true);
    });
  });

  it('should reject invalid processing steps', () => {
    const invalidSteps = ['Pending', 'Processing', 'Unknown', 'uploading', '', null, 123];

    invalidSteps.forEach(step => {
      const result = ProcessingStepSchema.safeParse(step);
      expect(result.success, `Step "${step}" should be invalid`).toBe(false);
    });
  });
});

describe('ProcessingProgressSchema', () => {
  it('should parse valid backend JSON response', () => {
    // Real-world backend response format
    const backendResponse = {
      currentStep: 'Extracting',
      percentComplete: 35,
      elapsedTime: '00:01:23.4567890',
      estimatedTimeRemaining: '00:02:15.0000000',
      pagesProcessed: 5,
      totalPages: 15,
      startedAt: '2026-02-01T10:30:00.000Z',
      completedAt: null,
      errorMessage: null,
    };

    const result = ProcessingProgressSchema.safeParse(backendResponse);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.currentStep).toBe('Extracting');
      expect(result.data.percentComplete).toBe(35);
      expect(result.data.pagesProcessed).toBe(5);
      expect(result.data.totalPages).toBe(15);
    }
  });

  it('should parse completed processing response', () => {
    const completedResponse = {
      currentStep: 'Completed',
      percentComplete: 100,
      elapsedTime: '00:05:30.1234567',
      estimatedTimeRemaining: null,
      pagesProcessed: 25,
      totalPages: 25,
      startedAt: '2026-02-01T10:30:00.000Z',
      completedAt: '2026-02-01T10:35:30.123Z',
      errorMessage: null,
    };

    const result = ProcessingProgressSchema.safeParse(completedResponse);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.currentStep).toBe('Completed');
      expect(result.data.percentComplete).toBe(100);
      expect(result.data.completedAt).toBe('2026-02-01T10:35:30.123Z');
    }
  });

  it('should parse failed processing response with error message', () => {
    const failedResponse = {
      currentStep: 'Failed',
      percentComplete: 42,
      elapsedTime: '00:02:15.0000000',
      estimatedTimeRemaining: null,
      pagesProcessed: 8,
      totalPages: 20,
      startedAt: '2026-02-01T10:30:00.000Z',
      completedAt: '2026-02-01T10:32:15.000Z',
      errorMessage: 'Failed to extract text from page 9: Invalid PDF structure',
    };

    const result = ProcessingProgressSchema.safeParse(failedResponse);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.currentStep).toBe('Failed');
      expect(result.data.errorMessage).toBe(
        'Failed to extract text from page 9: Invalid PDF structure'
      );
    }
  });

  it('should parse uploading step at start of processing', () => {
    const uploadingResponse = {
      currentStep: 'Uploading',
      percentComplete: 10,
      elapsedTime: '00:00:05.0000000',
      estimatedTimeRemaining: '00:00:45.0000000',
      pagesProcessed: 0,
      totalPages: 0,
      startedAt: '2026-02-01T10:30:00.000Z',
      completedAt: null,
      errorMessage: null,
    };

    const result = ProcessingProgressSchema.safeParse(uploadingResponse);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.currentStep).toBe('Uploading');
      expect(result.data.pagesProcessed).toBe(0);
      expect(result.data.totalPages).toBe(0);
    }
  });

  it('should accept errorMessage being undefined (optional)', () => {
    const responseWithoutError = {
      currentStep: 'Indexing',
      percentComplete: 85,
      elapsedTime: '00:03:00.0000000',
      estimatedTimeRemaining: '00:00:30.0000000',
      pagesProcessed: 20,
      totalPages: 20,
      startedAt: '2026-02-01T10:30:00.000Z',
      completedAt: null,
      // errorMessage not present
    };

    const result = ProcessingProgressSchema.safeParse(responseWithoutError);
    expect(result.success).toBe(true);
  });

  it('should reject invalid percentComplete values', () => {
    const invalidResponses = [
      { ...validBaseResponse(), percentComplete: -1 },
      { ...validBaseResponse(), percentComplete: 101 },
      { ...validBaseResponse(), percentComplete: 50.5 }, // must be int
    ];

    invalidResponses.forEach(response => {
      const result = ProcessingProgressSchema.safeParse(response);
      expect(result.success).toBe(false);
    });
  });

  it('should reject invalid currentStep values', () => {
    const response = {
      ...validBaseResponse(),
      currentStep: 'InvalidStep',
    };

    const result = ProcessingProgressSchema.safeParse(response);
    expect(result.success).toBe(false);
  });

  it('should reject missing required fields', () => {
    const missingFields = [
      { percentComplete: 50 }, // missing currentStep
      { currentStep: 'Extracting' }, // missing percentComplete
      { currentStep: 'Extracting', percentComplete: 50 }, // missing other required fields
    ];

    missingFields.forEach(response => {
      const result = ProcessingProgressSchema.safeParse(response);
      expect(result.success).toBe(false);
    });
  });

  it('should reject invalid datetime format for startedAt', () => {
    const response = {
      ...validBaseResponse(),
      startedAt: '2026-02-01', // incomplete datetime
    };

    const result = ProcessingProgressSchema.safeParse(response);
    expect(result.success).toBe(false);
  });

  it('should parse all processing steps through the pipeline', () => {
    const steps = ['Uploading', 'Extracting', 'Chunking', 'Embedding', 'Indexing'];

    steps.forEach(step => {
      const response = {
        ...validBaseResponse(),
        currentStep: step,
      };

      const result = ProcessingProgressSchema.safeParse(response);
      expect(result.success, `Step "${step}" should parse successfully`).toBe(true);
    });
  });
});

describe('PdfDocumentDtoSchema', () => {
  it('should parse valid PDF document response', () => {
    const pdfDocument = {
      id: '550e8400-e29b-41d4-a716-446655440000',
      gameId: '6ba7b810-9dad-11d1-80b4-00c04fd430c8',
      fileName: 'rulebook.pdf',
      filePath: '/uploads/games/rulebook.pdf',
      fileSizeBytes: 1024000,
      processingStatus: 'Completed',
      uploadedAt: '2026-02-01T10:30:00.000Z',
      processedAt: '2026-02-01T10:35:00.000Z',
      pageCount: 25,
      documentType: 'base',
      isPublic: false,
    };

    const result = PdfDocumentDtoSchema.safeParse(pdfDocument);
    expect(result.success).toBe(true);
  });

  it('should handle nullable fields', () => {
    const pdfDocument = {
      id: '550e8400-e29b-41d4-a716-446655440000',
      gameId: '6ba7b810-9dad-11d1-80b4-00c04fd430c8',
      fileName: 'rulebook.pdf',
      filePath: '/uploads/games/rulebook.pdf',
      fileSizeBytes: 1024000,
      processingStatus: 'Processing',
      uploadedAt: '2026-02-01T10:30:00.000Z',
      processedAt: null,
      pageCount: null,
      documentType: 'base',
      isPublic: false,
    };

    const result = PdfDocumentDtoSchema.safeParse(pdfDocument);
    expect(result.success).toBe(true);
  });

  // #5315, decisione del 2026-12-13 («tre valori»): `GET /api/v1/games/{id}/pdfs` dice se le risposte di chi chiede
  // leggono il PDF, lo leggeranno a elaborazione finita o mai, con i nomi dell'enum del backend (`PdfViewerAnswers`).
  // #5363 aggiunge `NoText`: il PDF è pronto, ma non se ne è ricavato testo da leggere.
  describe('viewerAnswers', () => {
    const base = {
      id: '550e8400-e29b-41d4-a716-446655440000',
      gameId: '6ba7b810-9dad-11d1-80b4-00c04fd430c8',
      fileName: 'rulebook.pdf',
      filePath: '/uploads/games/rulebook.pdf',
      fileSizeBytes: 1024000,
      uploadedAt: '2026-02-01T10:30:00.000Z',
      processedAt: null,
      pageCount: null,
    };

    it.each(['Read', 'NotYet', 'NoText', 'Never'] as const)('legge «%s»', value => {
      expect(PdfDocumentDtoSchema.parse({ ...base, viewerAnswers: value }).viewerAnswers).toBe(
        value
      );
    });

    it('assente resta assente: le altre rotte non lo mandano, e non vuol dire «mai»', () => {
      expect(PdfDocumentDtoSchema.parse(base).viewerAnswers).toBeUndefined();
    });

    it('rifiuta un valore che il backend non manda', () => {
      expect(PdfDocumentDtoSchema.safeParse({ ...base, viewerAnswers: 'read' }).success).toBe(
        false
      );
      expect(PdfDocumentDtoSchema.safeParse({ ...base, viewerAnswers: true }).success).toBe(false);
    });

    it('il campo a due valori di prima non arriva più ai componenti', () => {
      const parsed = PdfDocumentDtoSchema.parse({ ...base, readByViewerAnswers: true });
      expect(parsed).not.toHaveProperty('readByViewerAnswers');
    });
  });
});

// Helper function for creating valid base response
function validBaseResponse() {
  return {
    currentStep: 'Extracting',
    percentComplete: 35,
    elapsedTime: '00:01:23.4567890',
    estimatedTimeRemaining: '00:02:15.0000000',
    pagesProcessed: 5,
    totalPages: 15,
    startedAt: '2026-02-01T10:30:00.000Z',
    completedAt: null,
    errorMessage: null,
  };
}

// ========== POST /api/v1/ingest/pdf (#4893) ==========

describe('PdfIngestResponseSchema', () => {
  it('reads the body of a PDF uploaded now as an upload', () => {
    expect(PdfIngestResponseSchema.parse(INGEST_UPLOADED_BODY)).toStrictEqual({
      kind: 'uploaded',
      documentId: NEW_DOCUMENT_ID,
      fileName: 'catan_en_rulebook.pdf',
    });
  });

  it('reads the existing-KB body of the user as the existing document, with its state', () => {
    const outcome = PdfIngestResponseSchema.parse(INGEST_EXISTING_USER_BODY);

    expect(outcome).toMatchObject({
      kind: 'existing',
      documentId: EXISTING_PDF_DOCUMENT_ID,
      fileName: 'catan_en_rulebook.pdf',
      message: 'Existing KB found in your uploads',
    });
    expect(outcome.kind === 'existing' && outcome.existingKb).toMatchObject({
      pdfDocumentId: EXISTING_PDF_DOCUMENT_ID,
      source: 'user',
      processingState: 'Pending',
      totalChunks: null,
    });
  });

  it('reads the existing-KB body of the catalog game, indexed', () => {
    const outcome = PdfIngestResponseSchema.parse(INGEST_EXISTING_SHARED_BODY);

    expect(outcome.kind).toBe('existing');
    expect(outcome.documentId).toBe(EXISTING_PDF_DOCUMENT_ID);
    expect(outcome.kind === 'existing' && outcome.existingKb).toMatchObject({
      source: 'shared',
      processingState: 'Ready',
      totalChunks: 42,
    });
  });

  it('accepts the existing body the way the issue captured it, without the two optional keys', () => {
    const {
      originalGameName: _a,
      sharedGameId: _b,
      ...captured
    } = INGEST_EXISTING_USER_BODY.existingKb;

    const outcome = PdfIngestResponseSchema.safeParse({
      ...INGEST_EXISTING_USER_BODY,
      existingKb: captured,
    });

    expect(outcome.success).toBe(true);
  });

  it('rejects an existing body that names no document', () => {
    const { pdfDocumentId: _id, ...withoutId } = INGEST_EXISTING_USER_BODY.existingKb;

    expect(
      PdfIngestResponseSchema.safeParse({ ...INGEST_EXISTING_USER_BODY, existingKb: withoutId })
        .success
    ).toBe(false);
  });

  it('rejects a body that is neither an upload nor an existing KB', () => {
    expect(PdfIngestResponseSchema.safeParse({}).success).toBe(false);
    expect(PdfIngestResponseSchema.safeParse({ fileName: 'x.pdf' }).success).toBe(false);
    expect(PdfIngestResponseSchema.safeParse({ existingKbFound: false }).success).toBe(false);
    expect(PdfIngestResponseSchema.safeParse(null).success).toBe(false);
  });
});
