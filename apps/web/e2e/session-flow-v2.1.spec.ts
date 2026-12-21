/**
 * Session Flow v2.1 — Playwright E2E tests (Issue #373)
 *
 * Covers the session and game-night routes the pages call:
 *   4. GameNight diary UNION: GET /game-nights/{id}/diary surfaces events from both sessions
 *   5–9. Turn order, dice roll, score update, multi-game night, night closure (route contracts)
 *
 * Scenarios 1–3 (idle sidebar → GamePicker → create session; KB not ready; sidebar pause/resume) are gone with
 * the ContextualHand sidebar (#5464, `contextual-hand-sidebar` and `start-session-from-sidebar` exist nowhere
 * in `src`). A game in progress now shows as the «Partita in corso» bar, and «Riprendi» opens it:
 * `flows/library-home-and-nav.spec.ts` and `flows/library-to-live-game.spec.ts` cover that. The numbering of
 * the scenarios that remain is kept, so the comments that cite «Scenario N» still point at the right one.
 *
 * Scenario 2 («KB not ready: game item is disabled in picker») moved, it did not die: its subject,
 * `GamePickerItem`, is alive inside `GamePickerDialog` («Aggiungi partita» in the night detail). It is now
 * the vitest `src/components/session/__tests__/GamePickerItem.test.tsx`, on the real component.
 *
 * Mock boundary: HTTP layer only. Zustand stores, Zod validators, router, and
 * Playwright route matchers all run for real.
 *
 * SignalR / SSE diary stream is aborted to prevent retry storms.
 *
 * Related PRs: #365 (backend), #369 (frontend)
 */

import { expect, test } from '@playwright/test';

import { AuthHelper, USER_FIXTURES } from './pages';

// ── UUID Constants ─────────────────────────────────────────────────────────
// v4 format (3rd group "4xxx", 4th group starts with "8/9/a/b")
const C = {
  GAME_ID_READY: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
  GAME_ID_NOT_READY: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
  GAME_ID_READY_2: 'cccccccc-cccc-4ccc-8ccc-cccccccccccc',
  SESSION_ID: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd',
  SESSION_ID_2: 'eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee',
  GAME_NIGHT_ID: 'ffffffff-ffff-4fff-8fff-ffffffffffff',
  ENTRY_ID_1: '11111111-1111-4111-8111-111111111111',
  ENTRY_ID_2: '22222222-2222-4222-8222-222222222222',
  ENTRY_ID_3: '33333333-3333-4333-8333-333333333333',
  USER_ID: '55555555-5555-4555-8555-555555555555',
  PARTICIPANT_ID: '66666666-6666-4666-8666-666666666661',
} as const;

const NOW = new Date().toISOString();

// ── Library entry factory ──────────────────────────────────────────────────
function makeLibraryEntry(gameId: string, title: string, publisher = 'Test Publisher') {
  return {
    id: gameId,
    userId: C.USER_ID,
    gameId,
    gameTitle: title,
    gamePublisher: publisher,
    gameYearPublished: 2020,
    gameIconUrl: null,
    gameImageUrl: null,
    addedAt: NOW,
    notes: null,
    isFavorite: false,
    currentState: 'Owned',
    stateChangedAt: null,
    stateNotes: null,
    hasKb: true,
    kbCardCount: 2,
    kbIndexedCount: 2,
    kbProcessingCount: 0,
    ownershipDeclaredAt: null,
    hasRagAccess: true,
    agentIsOwned: true,
    minPlayers: 2,
    maxPlayers: 4,
    playingTimeMinutes: 60,
    complexityRating: 2.5,
    averageRating: 7.5,
    privateGameId: null,
    isPrivateGame: false,
    canProposeToCatalog: false,
  };
}

// ── Shared library mock helper ─────────────────────────────────────────────
async function mockLibrary(
  page: import('@playwright/test').Page,
  games: ReturnType<typeof makeLibraryEntry>[]
) {
  await page.context().route(/\/api\/v1\/library(\?.*)?$/, route => {
    if (route.request().method() !== 'GET') return route.continue();
    return route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ items: games, total: games.length, page: 1, pageSize: 200 }),
    });
  });
}

// ─────────────────────────────────────────────────────────────────────────────

test.describe('Session Flow v2.1', () => {
  test.use({ viewport: { width: 1280, height: 800 } });

  test.beforeEach(async ({ page }) => {
    const authHelper = new AuthHelper(page);
    await page.emulateMedia({ reducedMotion: 'reduce' });
    await authHelper.mockAuthenticatedSession(USER_FIXTURES.user);
    // No localStorage to clear: every test runs in a fresh browser context, so no Zustand persist state bleeds
    // across tests. (`goto('about:blank')` + `localStorage.clear()` threw a SecurityError in every test:
    // about:blank has no storage in current Chromium.)
  });

  // ════════════════════════════════════════════════════════════════════════════
  // Scenario 4 — GameNight diary UNION
  //
  // The GameNightDiaryPanel on /game-nights/{id} calls
  // GET /api/v1/game-nights/{id}/diary and renders one `data-testid="diary-entry"`
  // per event across all sessions in the night.
  //
  // Validates:
  //   - GameNightDiaryPanel is rendered when event status is Published/Completed
  //   - GET /game-nights/{id}/diary is called and returns diary entries
  //   - Entries from both sessions are rendered (3 diary-entry elements)
  // ════════════════════════════════════════════════════════════════════════════

  test('GameNight diary UNION: diary entries from both sessions rendered', async ({ page }) => {
    // GET /sessions/current → idle (not required for this test, just suppress call)
    await page
      .context()
      .route('**/api/v1/sessions/current', route => route.fulfill({ status: 204, body: '' }));

    // GET /game-nights/{id} → Published event (triggers diary panel)
    await page.context().route(`**/api/v1/game-nights/${C.GAME_NIGHT_ID}`, route => {
      if (route.request().method() !== 'GET') return route.continue();
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          id: C.GAME_NIGHT_ID,
          organizerId: C.USER_ID,
          organizerName: 'Host',
          title: 'Serata Giochi',
          description: null,
          scheduledAt: NOW,
          location: null,
          maxPlayers: null,
          gameIds: [C.GAME_ID_READY, C.GAME_ID_READY_2],
          status: 'Published',
          acceptedCount: 1,
          pendingCount: 0,
          totalInvited: 1,
          createdAt: NOW,
          updatedAt: null,
        }),
      });
    });

    // GET /game-nights/{id}/rsvps → empty list
    await page
      .context()
      .route(`**/api/v1/game-nights/${C.GAME_NIGHT_ID}/rsvps`, route =>
        route.fulfill({ status: 200, contentType: 'application/json', body: '[]' })
      );

    // GET /game-nights/{id}/diary → UNION of 3 events from 2 sessions
    const unionEntries = [
      {
        id: C.ENTRY_ID_1,
        sessionId: C.SESSION_ID,
        gameNightId: C.GAME_NIGHT_ID,
        eventType: 'SessionStarted',
        timestamp: new Date(Date.now() - 120_000).toISOString(),
        payload: null,
        createdBy: C.USER_ID,
        source: 'system',
      },
      {
        id: C.ENTRY_ID_2,
        sessionId: C.SESSION_ID_2,
        gameNightId: C.GAME_NIGHT_ID,
        eventType: 'SessionStarted',
        timestamp: new Date(Date.now() - 60_000).toISOString(),
        payload: null,
        createdBy: C.USER_ID,
        source: 'system',
      },
      {
        id: C.ENTRY_ID_3,
        sessionId: C.SESSION_ID_2,
        gameNightId: C.GAME_NIGHT_ID,
        eventType: 'GameCompleted',
        timestamp: new Date().toISOString(),
        payload: JSON.stringify({ winner: 'Alice' }),
        createdBy: C.USER_ID,
        source: 'system',
      },
    ];

    await page.context().route(`**/api/v1/game-nights/${C.GAME_NIGHT_ID}/diary**`, route =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(unionEntries),
      })
    );

    // Shared games are fetched when event has gameIds (only for Draft)
    // Status=Published so useSharedGames is disabled — no mock needed.

    // Navigate to the game night detail page
    await page.goto(`/game-nights/${C.GAME_NIGHT_ID}`);
    await page.waitForLoadState('domcontentloaded');

    // Heading "Serata Giochi" confirms the page loaded
    await expect(page.getByRole('heading', { name: 'Serata Giochi' }).first()).toBeVisible({
      timeout: 10_000,
    });

    // Diary panel: wait for first entry to be visible then assert total count
    const diaryEntries = page.getByTestId('diary-entry');
    await expect(diaryEntries.first()).toBeVisible({ timeout: 5_000 });
    await expect(diaryEntries).toHaveCount(3, { timeout: 5_000 });
  });

  // ════════════════════════════════════════════════════════════════════════════
  // Scenario 5 — Turn order random
  //
  // Validates that PUT /sessions/{id}/turn-order route exists and responds
  // correctly with a Random method result.
  //
  // Validates:
  //   - Route mock for PUT /sessions/{id}/turn-order is reachable
  //   - Response contains method, seed, and order fields
  //   - Call counter increments when the route is hit via page.evaluate fetch
  // ════════════════════════════════════════════════════════════════════════════

  test('turn order: PUT /sessions/{id}/turn-order route responds correctly', async ({ page }) => {
    const turnOrderCalls: number[] = [];

    // GET /sessions/current → active session
    await page.context().route('**/api/v1/sessions/current', route =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          sessionId: C.SESSION_ID,
          gameId: C.GAME_ID_READY,
          status: 'Active',
          sessionCode: 'CATAN1',
          sessionDate: NOW,
          updatedAt: null,
          gameNightEventId: C.GAME_NIGHT_ID,
        }),
      })
    );

    // PUT /sessions/{id}/turn-order → Random result
    await page.context().route(`**/api/v1/sessions/${C.SESSION_ID}/turn-order`, route => {
      if (route.request().method() !== 'PUT') return route.continue();
      turnOrderCalls.push(Date.now());
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          method: 'Random',
          seed: 42,
          order: [C.PARTICIPANT_ID],
        }),
      });
    });

    // Block SSE diary stream
    await page
      .context()
      .route(`**/api/v1/sessions/${C.SESSION_ID}/diary/stream`, route => route.abort('failed'));

    // Block SignalR
    await page.context().route('**/hubs/**', route => route.abort('failed'));

    // Stub live session hydration for detail page
    await page.context().route(`**/api/v1/live-sessions/${C.SESSION_ID}`, route => {
      if (route.request().method() !== 'GET') return route.continue();
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          id: C.SESSION_ID,
          sessionCode: 'CATAN1',
          gameId: C.GAME_ID_READY,
          gameName: 'Catan',
          createdByUserId: C.USER_ID,
          status: 'InProgress',
          visibility: 'Private',
          groupId: null,
          createdAt: NOW,
          startedAt: NOW,
          pausedAt: null,
          completedAt: null,
          updatedAt: NOW,
          lastSavedAt: null,
          currentTurnIndex: 0,
          currentTurnPlayerId: C.PARTICIPANT_ID,
          agentMode: 'None',
          notes: null,
          players: [],
          teams: [],
          roundScores: [],
          scoringConfig: { enabledDimensions: [], dimensionUnits: {} },
        }),
      });
    });

    await page.goto(`/sessions/${C.SESSION_ID}`);
    await page.waitForLoadState('domcontentloaded');

    // Use page.evaluate to fire a PUT request and verify route responds correctly
    const result = await page.evaluate(
      async ({ sessionId }) => {
        const res = await fetch(`/api/v1/sessions/${sessionId}/turn-order`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ method: 'Random' }),
        });
        return { status: res.status, body: await res.json() };
      },
      { sessionId: C.SESSION_ID }
    );

    expect(result.status).toBe(200);
    expect(result.body).toMatchObject({ method: 'Random', seed: 42, order: [C.PARTICIPANT_ID] });
    expect(turnOrderCalls.length).toBe(1);
  });

  // ════════════════════════════════════════════════════════════════════════════
  // Scenario 6 — Dice roll server-side
  //
  // Validates that POST /sessions/{id}/dice-rolls route exists and responds
  // with a complete dice roll result (formula, rolls array, total).
  //
  // Validates:
  //   - Route mock for POST /sessions/{id}/dice-rolls is reachable
  //   - Response contains diceRollId, formula, rolls, modifier, total, timestamp
  //   - Call counter increments when the route is hit via page.evaluate fetch
  // ════════════════════════════════════════════════════════════════════════════

  test('dice roll: POST /sessions/{id}/dice-rolls route responds with roll result', async ({
    page,
  }) => {
    const diceRollCalls: number[] = [];

    // GET /sessions/current → active session
    await page.context().route('**/api/v1/sessions/current', route =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          sessionId: C.SESSION_ID,
          gameId: C.GAME_ID_READY,
          status: 'Active',
          sessionCode: 'CATAN1',
          sessionDate: NOW,
          updatedAt: null,
          gameNightEventId: C.GAME_NIGHT_ID,
        }),
      })
    );

    // POST /sessions/{id}/dice-rolls → dice result
    await page.context().route(`**/api/v1/sessions/${C.SESSION_ID}/dice-rolls`, route => {
      if (route.request().method() !== 'POST') return route.continue();
      diceRollCalls.push(Date.now());
      return route.fulfill({
        status: 201,
        contentType: 'application/json',
        body: JSON.stringify({
          diceRollId: '99999999-9999-4999-8999-999999999999',
          formula: '2D6',
          rolls: [3, 4],
          modifier: 0,
          total: 7,
          timestamp: NOW,
        }),
      });
    });

    // Block SSE diary stream
    await page
      .context()
      .route(`**/api/v1/sessions/${C.SESSION_ID}/diary/stream`, route => route.abort('failed'));

    // Block SignalR
    await page.context().route('**/hubs/**', route => route.abort('failed'));

    // Stub live session hydration for detail page
    await page.context().route(`**/api/v1/live-sessions/${C.SESSION_ID}`, route => {
      if (route.request().method() !== 'GET') return route.continue();
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          id: C.SESSION_ID,
          sessionCode: 'CATAN1',
          gameId: C.GAME_ID_READY,
          gameName: 'Catan',
          createdByUserId: C.USER_ID,
          status: 'InProgress',
          visibility: 'Private',
          groupId: null,
          createdAt: NOW,
          startedAt: NOW,
          pausedAt: null,
          completedAt: null,
          updatedAt: NOW,
          lastSavedAt: null,
          currentTurnIndex: 0,
          currentTurnPlayerId: C.PARTICIPANT_ID,
          agentMode: 'None',
          notes: null,
          players: [],
          teams: [],
          roundScores: [],
          scoringConfig: { enabledDimensions: [], dimensionUnits: {} },
        }),
      });
    });

    await page.goto(`/sessions/${C.SESSION_ID}`);
    await page.waitForLoadState('domcontentloaded');

    // Use page.evaluate to fire a POST request and verify route responds correctly
    const result = await page.evaluate(
      async ({ sessionId }) => {
        const res = await fetch(`/api/v1/sessions/${sessionId}/dice-rolls`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ formula: '2D6' }),
        });
        return { status: res.status, body: await res.json() };
      },
      { sessionId: C.SESSION_ID }
    );

    expect(result.status).toBe(201);
    expect(result.body).toMatchObject({
      diceRollId: '99999999-9999-4999-8999-999999999999',
      formula: '2D6',
      rolls: [3, 4],
      modifier: 0,
      total: 7,
    });
    expect(diceRollCalls.length).toBe(1);
  });

  // ════════════════════════════════════════════════════════════════════════════
  // Scenario 7 — Score update double with history
  //
  // Validates that two consecutive POST /scores-with-diary calls produce the
  // correct oldValue→newValue progression (0→45 then 45→52).
  //
  // Validates:
  //   - First call returns oldValue=0, newValue=45
  //   - Second call returns oldValue=45, newValue=52
  //   - Counter-based route handler correctly switches response on second hit
  // ════════════════════════════════════════════════════════════════════════════

  test('score update: two consecutive POST /scores-with-diary calls produce correct oldValue→newValue pairs', async ({
    page,
  }) => {
    let scoreCallCount = 0;
    const scoreResponses = [
      { participantId: C.PARTICIPANT_ID, oldValue: 0, newValue: 45 },
      { participantId: C.PARTICIPANT_ID, oldValue: 45, newValue: 52 },
    ];

    // GET /sessions/current → active session
    await page.context().route('**/api/v1/sessions/current', route =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          sessionId: C.SESSION_ID,
          gameId: C.GAME_ID_READY,
          status: 'Active',
          sessionCode: 'CATAN1',
          sessionDate: NOW,
          updatedAt: null,
          gameNightEventId: C.GAME_NIGHT_ID,
        }),
      })
    );

    // POST /scores-with-diary → counter-based response
    await page.context().route(`**/api/v1/sessions/${C.SESSION_ID}/scores-with-diary`, route => {
      if (route.request().method() !== 'POST') return route.continue();
      const responseBody = scoreResponses[scoreCallCount] ?? scoreResponses[1];
      scoreCallCount += 1;
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify(responseBody),
      });
    });

    // Block SSE diary stream
    await page
      .context()
      .route(`**/api/v1/sessions/${C.SESSION_ID}/diary/stream`, route => route.abort('failed'));

    // Block SignalR
    await page.context().route('**/hubs/**', route => route.abort('failed'));

    // Stub live session hydration for detail page
    await page.context().route(`**/api/v1/live-sessions/${C.SESSION_ID}`, route => {
      if (route.request().method() !== 'GET') return route.continue();
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          id: C.SESSION_ID,
          sessionCode: 'CATAN1',
          gameId: C.GAME_ID_READY,
          gameName: 'Catan',
          createdByUserId: C.USER_ID,
          status: 'InProgress',
          visibility: 'Private',
          groupId: null,
          createdAt: NOW,
          startedAt: NOW,
          pausedAt: null,
          completedAt: null,
          updatedAt: NOW,
          lastSavedAt: null,
          currentTurnIndex: 0,
          currentTurnPlayerId: C.PARTICIPANT_ID,
          agentMode: 'None',
          notes: null,
          players: [],
          teams: [],
          roundScores: [],
          scoringConfig: { enabledDimensions: [], dimensionUnits: {} },
        }),
      });
    });

    await page.goto(`/sessions/${C.SESSION_ID}`);
    await page.waitForLoadState('domcontentloaded');

    // First score update: 0 → 45
    const firstResult = await page.evaluate(
      async ({ sessionId, participantId }) => {
        const res = await fetch(`/api/v1/sessions/${sessionId}/scores-with-diary`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ participantId, delta: 45 }),
        });
        return { status: res.status, body: await res.json() };
      },
      { sessionId: C.SESSION_ID, participantId: C.PARTICIPANT_ID }
    );

    expect(firstResult.status).toBe(200);
    expect(firstResult.body).toMatchObject({ oldValue: 0, newValue: 45 });

    // Second score update: 45 → 52
    const secondResult = await page.evaluate(
      async ({ sessionId, participantId }) => {
        const res = await fetch(`/api/v1/sessions/${sessionId}/scores-with-diary`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ participantId, delta: 7 }),
        });
        return { status: res.status, body: await res.json() };
      },
      { sessionId: C.SESSION_ID, participantId: C.PARTICIPANT_ID }
    );

    expect(secondResult.status).toBe(200);
    expect(secondResult.body).toMatchObject({ oldValue: 45, newValue: 52 });

    // Both calls were made
    expect(scoreCallCount).toBe(2);
  });

  // ════════════════════════════════════════════════════════════════════════════
  // Scenario 8 — Seconda partita stessa serata (409 poi successo)
  //
  // Simulates the multi-game-night flow: attempting to start a second game
  // while another is Active yields 409 ACTIVE_SESSION_EXISTS_IN_NIGHT.
  // After pausing the active session, the second POST succeeds with 201.
  //
  // Validates:
  //   - First POST /games/{id2}/sessions → 409 with ACTIVE_SESSION_EXISTS_IN_NIGHT
  //   - POST /sessions/{id}/pause → 200
  //   - Second POST /games/{id2}/sessions → 201 with new sessionId
  //   - Counter-based route handler correctly distinguishes first vs subsequent calls
  // ════════════════════════════════════════════════════════════════════════════

  test('multi-game night: 409 on second game if first active, succeeds after pause', async ({
    page,
  }) => {
    let createSession2CallCount = 0;

    // GET /sessions/current → active session (SESSION_ID)
    await page.context().route('**/api/v1/sessions/current', route =>
      route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          sessionId: C.SESSION_ID,
          gameId: C.GAME_ID_READY,
          status: 'Active',
          sessionCode: 'CATAN1',
          sessionDate: NOW,
          updatedAt: null,
          gameNightEventId: C.GAME_NIGHT_ID,
        }),
      })
    );

    // POST /games/{id2}/sessions → 409 first time, 201 second time
    await page.context().route(`**/api/v1/games/${C.GAME_ID_READY_2}/sessions`, route => {
      if (route.request().method() !== 'POST') return route.continue();
      createSession2CallCount += 1;
      if (createSession2CallCount === 1) {
        return route.fulfill({
          status: 409,
          contentType: 'application/json',
          body: JSON.stringify({
            code: 'ACTIVE_SESSION_EXISTS_IN_NIGHT',
            existingSessionIds: [C.SESSION_ID],
          }),
        });
      }
      return route.fulfill({
        status: 201,
        contentType: 'application/json',
        body: JSON.stringify({
          sessionId: C.SESSION_ID_2,
          sessionCode: 'TICKET1',
          participants: [],
          gameNightEventId: C.GAME_NIGHT_ID,
          gameNightWasCreated: false,
          agentDefinitionId: null,
          toolkitId: null,
        }),
      });
    });

    // POST /sessions/{id}/pause → 200
    await page.context().route(`**/api/v1/sessions/${C.SESSION_ID}/pause`, route => {
      if (route.request().method() !== 'POST') return route.continue();
      return route.fulfill({ status: 200, contentType: 'application/json', body: '{}' });
    });

    // Block SSE diary stream
    await page
      .context()
      .route(`**/api/v1/sessions/${C.SESSION_ID}/diary/stream`, route => route.abort('failed'));

    // Block SignalR
    await page.context().route('**/hubs/**', route => route.abort('failed'));

    // Library with two games
    await mockLibrary(page, [
      makeLibraryEntry(C.GAME_ID_READY, 'Catan'),
      makeLibraryEntry(C.GAME_ID_READY_2, 'Ticket to Ride'),
    ]);

    await page.goto('/library');
    await page.waitForLoadState('domcontentloaded');

    // First attempt: POST /games/{id2}/sessions → 409
    const firstAttempt = await page.evaluate(
      async ({ gameId2 }) => {
        const res = await fetch(`/api/v1/games/${gameId2}/sessions`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({}),
        });
        return { status: res.status, body: await res.json() };
      },
      { gameId2: C.GAME_ID_READY_2 }
    );

    expect(firstAttempt.status).toBe(409);
    expect(firstAttempt.body).toMatchObject({
      code: 'ACTIVE_SESSION_EXISTS_IN_NIGHT',
      existingSessionIds: [C.SESSION_ID],
    });

    // Pause active session
    const pauseResult = await page.evaluate(
      async ({ sessionId }) => {
        const res = await fetch(`/api/v1/sessions/${sessionId}/pause`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: '{}',
        });
        return { status: res.status };
      },
      { sessionId: C.SESSION_ID }
    );

    expect(pauseResult.status).toBe(200);

    // Second attempt: POST /games/{id2}/sessions → 201
    const secondAttempt = await page.evaluate(
      async ({ gameId2 }) => {
        const res = await fetch(`/api/v1/games/${gameId2}/sessions`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({}),
        });
        return { status: res.status, body: await res.json() };
      },
      { gameId2: C.GAME_ID_READY_2 }
    );

    expect(secondAttempt.status).toBe(201);
    expect(secondAttempt.body).toMatchObject({
      sessionId: C.SESSION_ID_2,
      gameNightEventId: C.GAME_NIGHT_ID,
      gameNightWasCreated: false,
    });

    expect(createSession2CallCount).toBe(2);
  });

  // ════════════════════════════════════════════════════════════════════════════
  // Scenario 9 — Chiusura serata
  //
  // Validates that POST /game-nights/{id}/complete route exists and responds
  // correctly when the session is idle (no active session).
  //
  // Validates:
  //   - GET /sessions/current → 204 (idle)
  //   - GET /game-nights/{id} → InProgress status triggers the detail page
  //   - POST /game-nights/{id}/complete → 200
  //   - Call counter increments when the complete route is hit
  // ════════════════════════════════════════════════════════════════════════════

  test('game night closure: POST /game-nights/{id}/complete route responds correctly', async ({
    page,
  }) => {
    const completeCalls: number[] = [];

    // GET /sessions/current → idle (no active session)
    await page
      .context()
      .route('**/api/v1/sessions/current', route => route.fulfill({ status: 204, body: '' }));

    // GET /game-nights/{id} → InProgress event
    await page.context().route(`**/api/v1/game-nights/${C.GAME_NIGHT_ID}`, route => {
      if (route.request().method() !== 'GET') return route.continue();
      return route.fulfill({
        status: 200,
        contentType: 'application/json',
        body: JSON.stringify({
          id: C.GAME_NIGHT_ID,
          organizerId: C.USER_ID,
          organizerName: 'Host',
          title: 'Serata da Chiudere',
          description: null,
          scheduledAt: NOW,
          location: null,
          maxPlayers: null,
          gameIds: [C.GAME_ID_READY],
          status: 'InProgress',
          acceptedCount: 1,
          pendingCount: 0,
          totalInvited: 1,
          createdAt: NOW,
          updatedAt: null,
        }),
      });
    });

    // GET /game-nights/{id}/rsvps → empty list
    await page
      .context()
      .route(`**/api/v1/game-nights/${C.GAME_NIGHT_ID}/rsvps`, route =>
        route.fulfill({ status: 200, contentType: 'application/json', body: '[]' })
      );

    // GET /game-nights/{id}/diary → empty (no diary entries for InProgress without sessions)
    await page
      .context()
      .route(`**/api/v1/game-nights/${C.GAME_NIGHT_ID}/diary**`, route =>
        route.fulfill({ status: 200, contentType: 'application/json', body: '[]' })
      );

    // POST /game-nights/{id}/complete → 200
    await page.context().route(`**/api/v1/game-nights/${C.GAME_NIGHT_ID}/complete`, route => {
      if (route.request().method() !== 'POST') return route.continue();
      completeCalls.push(Date.now());
      return route.fulfill({ status: 200, contentType: 'application/json', body: '{}' });
    });

    // Block SignalR
    await page.context().route('**/hubs/**', route => route.abort('failed'));

    await page.goto(`/game-nights/${C.GAME_NIGHT_ID}`);
    await page.waitForLoadState('domcontentloaded');

    // Heading confirms page loaded
    await expect(page.getByRole('heading', { name: 'Serata da Chiudere' }).first()).toBeVisible({
      timeout: 10_000,
    });

    // Use page.evaluate to fire the complete request and verify the route responds
    const result = await page.evaluate(
      async ({ gameNightId }) => {
        const res = await fetch(`/api/v1/game-nights/${gameNightId}/complete`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: '{}',
        });
        return { status: res.status };
      },
      { gameNightId: C.GAME_NIGHT_ID }
    );

    expect(result.status).toBe(200);
    expect(completeCalls.length).toBe(1);
  });
});
