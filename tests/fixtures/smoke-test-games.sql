-- Smoke test SharedGame + UserLibraryEntry fixture — applied AFTER EF Core migrations.
--
-- Purpose: a deterministic catalog game in the library of smoke-user (admin), so that the
-- library of the smoke specs is not empty: `games.smoke.spec.ts` expects the games grid
-- (it accepts the empty state too, if this fixture changes). The diagnostics step of
-- `.github/workflows/e2e-smoke-real-backend.yml` probes this game by id.
--
-- History: it was written for the three `game-night-*.smoke.spec.ts` of the old chat tab,
-- with an indexed rulebook behind the game (#960, #1019). Those specs went with the chat
-- (#5367), and so did the rulebook rows that only they read.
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
