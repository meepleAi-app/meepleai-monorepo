-- Smoke test SharedGame + UserLibraryEntry fixture — applied AFTER EF Core migrations.
--
-- Purpose: provide a deterministic SharedGame ID + library entry for smoke-user
-- (admin) so that nightly E2E specs in apps/web/e2e/smoke-real-backend/game-night-*.smoke.spec.ts
-- can navigate to /library/games/{id}?tab=aiChat without runtime seeding (which
-- requires admin SharedGame creation endpoint we don't have).
--
-- Used by:
--   apps/web/e2e/smoke-real-backend/game-night-low-confidence.smoke.spec.ts
--   apps/web/e2e/smoke-real-backend/game-night-out-of-context.smoke.spec.ts
--   apps/web/e2e/smoke-real-backend/game-night-pdf-non-owner.smoke.spec.ts
--
-- All chat UI behavior is mocked at SSE level (mockQaStreamV2) — SharedGame doesn't
-- need a real KB / PDF / vector index. Only the route /library/games/{id} must resolve.
--
-- ⚠️  Apply AFTER tests/fixtures/smoke-test-users.sql (smoke-user already exists as INITIAL_ADMIN).
-- Idempotent: ON CONFLICT DO NOTHING for both inserts.

-- Deterministic SharedGame UUID (v4, not in any real catalog)
-- Last segment "53e1d" encodes "seedi" = "seeded" shorthand
INSERT INTO shared_games (
    id,
    bgg_id,
    title,
    year_published,
    description,
    min_players,
    max_players,
    playing_time_minutes,
    min_age,
    image_url,
    thumbnail_url,
    status,
    "GameDataStatus",
    "HasUploadedPdf",
    created_by,
    created_at,
    is_deleted,
    is_rag_public,
    has_knowledge_base
)
SELECT
    '00000000-0000-4000-8000-000000053e1d'::uuid,
    NULL,
    'Smoke Chat Fixture Game',
    0,
    'Deterministic smoke test fixture — DO NOT delete. See tests/fixtures/smoke-test-games.sql',
    2,
    4,
    30,
    8,
    '',
    '',
    2,  -- GameStatus enum: 0=Draft, 1=PendingApproval, 2=Published, 3=Archived
    5,  -- GameDataStatus enum: 5 = Complete
    false,
    u."Id",
    NOW(),
    false,
    false,
    false
FROM users u
WHERE u."Email" = 'smoke-user@meepleai.test'
ON CONFLICT (id) DO NOTHING;

-- UserLibraryEntry: smoke-user owns the smoke fixture game
INSERT INTO user_library_entries (
    "Id",
    "UserId",
    shared_game_id,
    "AddedAt",
    "OwnershipDeclaredAt",
    "CurrentState",
    "TimesPlayed",
    "CompetitiveSessions",
    "IsFavorite"
)
SELECT
    '00000000-0000-4000-8000-000000053e1e'::uuid,
    u."Id",
    '00000000-0000-4000-8000-000000053e1d'::uuid,
    NOW(),
    NOW(),
    0,
    0,
    0,
    false
FROM users u
WHERE u."Email" = 'smoke-user@meepleai.test'
ON CONFLICT ("Id") DO NOTHING;

-- ============================================================================
-- KB FK chain (#960 Cat B): an indexed document for the seed game
-- ============================================================================
-- Until #5315 the chat tab (GameAiChatTab, now deleted) gated the chat on
-- `kbDocs.some(d => d.status === 'indexed' || 'processing')`: without indexed
-- docs ChatInputBar never mounted (data-testid=message-input invisible → smoke
-- specs timeout 30s). Since #5315 the chat page (`/library/{id}/agent`) opens
-- the chat on the rules status (`GET /api/v1/knowledge-base/{gameId}/status`),
-- which the smoke specs mock (`mockHasIndexedDocument` in
-- e2e/smoke-real-backend/_helpers/game-chat.ts). These rows still back the
-- documents list; whether they alone make the real status answer «ready» is
-- not verified.
--
-- Backend handler GetGameDocumentsHandler (KnowledgeBase BC) joins:
--   vector_documents vd JOIN pdf_documents pdf ON vd.PdfDocumentId = pdf.Id
--   WHERE vd.GameId == query.GameId
--
-- vector_documents.GameId FK → games.Id (NOT shared_games — schema reality).
-- The smoke endpoint is called with the URL gameId, which we use as both
-- shared_games.id and games.Id (same UUID for fixture symmetry).

-- 1) Game row mirroring SharedGame (FK target for vector_documents.GameId).
--    games.Name has UNIQUE constraint — suffix avoids collisions if rerun.
INSERT INTO games (
    "Id",
    "Name",
    "CreatedAt",
    "SharedGameId",
    "MinPlayers",
    "MaxPlayers",
    approval_status
)
VALUES (
    '00000000-0000-4000-8000-000000053e1d'::uuid,  -- same as SharedGame.id
    'Smoke Chat Fixture Game (smoke)',
    NOW(),
    '00000000-0000-4000-8000-000000053e1d'::uuid,
    2,
    4,
    2  -- Approved (mirrors SharedGameStatus.Published)
)
ON CONFLICT ("Id") DO NOTHING;

-- 2) PdfDocument with all NOT NULL columns + processing_state='Ready' so the
--    backend treats it as indexed-source. UploadedByUserId resolves to
--    smoke-user (admin) via subquery. Path/file are placeholders — not
--    served by any real PDF endpoint in smoke flow.
INSERT INTO pdf_documents (
    "Id",
    "FileName",
    "FilePath",
    "FileSizeBytes",
    "ContentType",
    "UploadedByUserId",
    "UploadedAt",
    processing_state,
    "PageCount",
    "Language",
    "DocumentType",
    "SortOrder",
    "IsPublic",
    document_category,
    is_active_for_rag,
    license_type,
    processing_priority
)
SELECT
    '00000000-0000-4000-8000-000000053edd'::uuid,
    'smoke-fixture-rulebook.pdf',
    '/tmp/smoke-fixture-rulebook.pdf',
    1024,
    'application/pdf',
    u."Id",
    NOW(),
    'Ready',
    1,
    'it',
    'base',
    0,
    false,
    'Rulebook',
    true,
    0,
    'Normal'
FROM users u
WHERE u."Email" = 'smoke-user@meepleai.test'
ON CONFLICT ("Id") DO NOTHING;

-- 3) VectorDocument linking PDF + Game with IndexingStatus='completed'
--    (handler MapIndexingStatus maps 'completed' → 'indexed', the value the
--    chat tab checked until #5315). Embedding fields are placeholders.
INSERT INTO vector_documents (
    "Id",
    "GameId",
    "PdfDocumentId",
    "ChunkCount",
    "TotalCharacters",
    "IndexingStatus",
    "IndexedAt",
    "EmbeddingModel",
    "EmbeddingDimensions"
)
VALUES (
    '00000000-0000-4000-8000-000000053ede'::uuid,
    '00000000-0000-4000-8000-000000053e1d'::uuid,
    '00000000-0000-4000-8000-000000053edd'::uuid,
    1,
    100,
    'completed',
    NOW(),
    'intfloat/multilingual-e5-base',
    768
)
ON CONFLICT ("Id") DO NOTHING;
