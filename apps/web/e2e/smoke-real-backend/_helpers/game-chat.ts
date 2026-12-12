/**
 * Game-chat helpers for nightly smoke specs (B+ ibrida — see #938).
 *
 * Used by 3 mock specs in this directory:
 *   game-night-low-confidence.smoke.spec.ts
 *   game-night-out-of-context.smoke.spec.ts
 *   game-night-pdf-non-owner.smoke.spec.ts
 *
 * SSE protocol: type=7 Token, type=4 Complete (matches chatClient.ts qaStream parser).
 * Auth model: smoke-user (admin) seeds game inline; no smoke-aaron / no snapshot DB needed.
 *
 * Spec: docs/superpowers/specs/2026-05-10-e2e-smoke-game-night-integration-design.md
 * Plan: docs/superpowers/plans/2026-05-10-e2e-smoke-integration.md
 */
import type { APIRequestContext, Page, Route } from '@playwright/test';

const API_BASE = process.env.SMOKE_API_BASE ?? 'http://localhost:8080';

interface MockCitation {
  documentId: string;
  pageNumber: number;
  snippet: string;
  relevanceScore: number;
  copyrightTier?: 'full' | 'protected';
}

interface MockQaV2Options {
  tokens: string[];
  citations?: MockCitation[];
  confidence?: number;
  chatThreadId?: string;
}

/**
 * Deterministic SharedGame ID seeded via SQL fixture (tests/fixtures/smoke-test-games.sql).
 *
 * Inline runtime seeding via API was attempted (PR #956) but failed because
 * POST /api/v1/games creates a Game (GameManagement BC), while the library
 * route requires a SharedGame (SharedGameCatalog BC) — different aggregates,
 * no public admin endpoint for SharedGame creation. SQL fixture is applied
 * by the workflow before specs run.
 *
 * The `request` and `cookieHeader` parameters are unused but kept for API
 * stability across spec call sites — future migrations may need real seeding.
 *
 * @returns deterministic UUID matching tests/fixtures/smoke-test-games.sql
 */
export function seedGameForChat(
  _request: APIRequestContext,
  _cookieHeader: string
): Promise<string> {
  return Promise.resolve('00000000-0000-4000-8000-000000053e1d');
}

/**
 * Mock SSE V2 stream — formato `{type, data}` come usato da chatClient.ts qaStream.
 *
 * type=7 → Token (string accumulated in buffer da useGameChat)
 * type=4 → Complete (confidence + Citations + chatThreadId)
 *
 * NB: parser qaStream estrae solo le linee `data:` (ignora `event:`).
 * Il payload JSON DEVE contenere il campo `type` numerico.
 * Citations DEVE essere PascalCase per match con backend Contracts.cs.
 */
export async function mockQaStreamV2(page: Page, options: MockQaV2Options): Promise<void> {
  const { tokens, citations = [], confidence = 0.9, chatThreadId } = options;

  let sseBody = '';

  // Stream token events (type=7, data=string)
  for (const token of tokens) {
    sseBody += `data: ${JSON.stringify({ type: 7, data: token })}\n\n`;
  }

  // Complete event (type=4, data=StreamingComplete with PascalCase Citations)
  const completePayload: Record<string, unknown> = {
    estimatedReadingTimeMinutes: 0,
    promptTokens: 10,
    completionTokens: tokens.length * 5,
    totalTokens: tokens.length * 5 + 10,
    confidence,
    Citations: citations,
  };
  if (chatThreadId) completePayload.chatThreadId = chatThreadId;
  sseBody += `data: ${JSON.stringify({ type: 4, data: completePayload })}\n\n`;

  await page.route('**/api/v1/agents/qa/stream', async (route: Route) => {
    await route.fulfill({
      status: 200,
      headers: {
        'Content-Type': 'text/event-stream',
        'Cache-Control': 'no-cache',
      },
      body: sseBody,
    });
  });
}

/**
 * Mock empty getThreadsByGame (forces no historical messages — fresh chat).
 * Used by edge case specs to isolate single message flow without G2 hydrate noise.
 */
export async function mockNoChatHistory(page: Page, gameId: string): Promise<void> {
  await page.route(`**/api/v1/chat-threads*`, async (route: Route) => {
    const url = route.request().url();
    if (url.includes(`gameId=${gameId}`)) {
      await route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
    } else {
      await route.continue();
    }
  });
}

/**
 * Mock empty getGameDocuments (forces non-owner state for G4 ownership gate).
 * useCanViewPdf vede documents=[] → canView=false → CitationOwnershipUpsell.
 */
export async function mockNoDocuments(page: Page, gameId: string): Promise<void> {
  await page.route(`**/api/v1/knowledge-base/${gameId}/documents`, async (route: Route) => {
    await route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
  });
}

/**
 * Mock the rules of the game as ready, with at least one indexed document.
 *
 * Required for game-night specs that need ChatInputBar to mount. The chat page
 * of a game (`/library/{id}/agent`, #5315) opens the chat only when the rules
 * status (`GET /api/v1/knowledge-base/{gameId}/status`) says the rules are
 * ready; with the real backend and no PDF uploaded for the seed game it shows
 * "Per fare domande servono le regole" and message-input never appears,
 * causing waitForSelector to time out (#960 Cat B real root cause, when the
 * gate was the documents list of the retired chat tab).
 *
 * The documents list is mocked too: the citation viewer reads it to decide
 * whether the user can open the PDF. The doc shape mirrors what
 * /api/v1/knowledge-base/{gameId}/documents returns in production; fields are
 * present for type safety against PdfDocumentResponseSchema.
 */
export async function mockHasIndexedDocument(page: Page, gameId: string): Promise<void> {
  // Schema reference: apps/web/src/lib/api/schemas/game-documents.schemas.ts
  // GameDocumentSchema requires: id (uuid), title, status (indexed|processing|failed),
  // pageCount (int >=0), createdAt (datetime with offset), category (Rulebook|...),
  // versionLabel (string|null). Mismatch causes httpClient zod parse to throw
  // (#960 Cat B real residual).
  const doc = {
    id: '00000000-0000-4000-8000-000000053edd',
    title: 'Smoke Fixture Rulebook',
    status: 'indexed',
    pageCount: 1,
    createdAt: new Date().toISOString(),
    category: 'Rulebook',
    versionLabel: null,
  };

  await page.route(`**/api/v1/knowledge-base/${gameId}/status`, async (route: Route) => {
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        status: 'Completed',
        progress: 100,
        totalChunks: 1,
        processedChunks: 1,
        indexedDocumentCount: 1,
        readinessErrorCode: null,
      }),
    });
  });

  // #1004 debug instrumentation: log when mock fires + when un-mocked
  // /documents request slips through. CI artifact will surface this in
  // test stdout (visible in HTML report). Remove after root cause identified.
  await page.route('**/api/v1/knowledge-base/**/documents', async (route: Route) => {
    const url = route.request().url();
    if (url.includes(gameId)) {
      console.log(`[mockHasIndexedDocument] HIT ${url}`);
      await route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify([doc]),
      });
    } else {
      console.log(`[mockHasIndexedDocument] PASS (other gameId): ${url}`);
      await route.continue();
    }
  });

  // Capture all /knowledge-base/*/documents requests at network level too —
  // page.route handler runs only if the URL matches its glob; this listener
  // shows the actual URL shape regardless of pattern match.
  page.on('request', req => {
    if (req.url().includes('/api/v1/knowledge-base/') && req.url().includes('/documents')) {
      console.log(`[network REQ] ${req.method()} ${req.url()}`);
    }
  });
  page.on('response', async resp => {
    const url = resp.url();
    if (url.includes('/api/v1/knowledge-base/') && url.includes('/documents')) {
      const body = (await resp.text().catch(() => '')).slice(0, 150);
      console.log(`[network RES] ${resp.status()} ${url} → ${body}`);
    }
  });
}
