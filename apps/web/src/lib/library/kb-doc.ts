/**
 * KbDoc — greenfield FE interface for the cross-game user KB listing.
 *
 * This shape will be replaced by an inferred Zod schema in
 * `lib/api/schemas/kb-docs.schemas.ts` when BE-1 #1588 ships the
 * `GET /kb-docs?userId` endpoint. The fields here mirror what we expect from
 * `PdfDocumentEntity` filtered by `UploadedByUserId` (see issue #1588 body).
 * Keep this stable: replacing the type later should be a zero-touch swap.
 *
 * Viveva in `hybrid-hub.mappers.ts`; quando la libreria è diventata la home (#5464) i mapper dell'hub sono stati
 * tolti e il tipo, che la KB globale usa ancora, è rimasto qui.
 */
export interface KbDoc {
  readonly id: string;
  readonly gameId: string | null;
  readonly gameName: string | null;
  readonly fileName: string;
  readonly processingState: string;
  readonly pageCount?: number | null;
  readonly processedAt: string | null;
  readonly uploadedAt: string;
  readonly updatedAt: string;
}
