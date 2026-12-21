import { describe, expect, it, vi, beforeEach, afterEach } from 'vitest';

import { ApiError } from '@/lib/api/core/errors';

import {
  GamebookCampaignSchema,
  GamebookCampaignSpineSchema,
  SessionBookProgressSchema,
  createCampaign,
  deleteCampaign,
  getCampaign,
  getCampaignProgress,
  getCampaignSpine,
  listMyCampaigns,
  updateProgress,
} from '../gamebook-campaigns';

// Valid v4 UUIDs: position 14 = [1-8], position 19 = [89ab]
const validRow = {
  id: '11111111-1111-4111-a111-111111111111',
  // Issue #1392 / #1405: gameRefId/gameRefKind are the canonical BE discriminator
  // fields. The legacy `gameId` alias was removed in #1405.
  gameRefId: '22222222-2222-4222-a222-222222222222',
  gameRefKind: 0, // Shared
  ownerUserId: '33333333-3333-4333-a333-333333333333',
  title: 'Campagna #1',
  currentParagraph: 47,
  history: [42, 45, 47],
  lastReadAt: '2026-05-07T12:00:00Z',
  createdAt: '2026-05-01T10:00:00Z',
  updatedAt: '2026-05-07T12:00:00Z',
};

describe('GamebookCampaignSchema', () => {
  it('parses valid payload', () => {
    expect(() => GamebookCampaignSchema.parse(validRow)).not.toThrow();
  });

  it('rejects negative currentParagraph', () => {
    expect(() => GamebookCampaignSchema.parse({ ...validRow, currentParagraph: -1 })).toThrow();
  });

  it('handles null history → empty array', () => {
    const parsed = GamebookCampaignSchema.parse({ ...validRow, history: null });
    expect(parsed.history).toEqual([]);
  });

  it('parses GameRef discriminator (issue #1392)', () => {
    const parsed = GamebookCampaignSchema.parse(validRow);
    expect(parsed.gameRefId).toBe(validRow.gameRefId);
    expect(parsed.gameRefKind).toBe(0);
  });

  it('parses Private discriminator', () => {
    const parsed = GamebookCampaignSchema.parse({ ...validRow, gameRefKind: 1 });
    expect(parsed.gameRefKind).toBe(1);
  });

  it('falls back to Shared and warns on unknown gameRefKind (issue #1406)', () => {
    // Schema is widened from min(0).max(1) to nonnegative() so a future BE-side
    // enum extension (e.g. 2 = Hybrid) does not hard-break the play page. The
    // unknown value is normalized to Shared (0) and a console.warn surfaces the
    // drift so the FE schema can be updated.
    const warnSpy = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    try {
      const parsed = GamebookCampaignSchema.parse({ ...validRow, gameRefKind: 2 });
      expect(parsed.gameRefKind).toBe(0);
      expect(warnSpy).toHaveBeenCalledOnce();
      expect(warnSpy.mock.calls[0][0]).toMatch(/unknown GameRefKind=2/);
    } finally {
      warnSpy.mockRestore();
    }
  });

  it('rejects negative gameRefKind', () => {
    // nonnegative() still rejects negatives — the fallback only applies to
    // forward-compatible enum extensions, not to malformed payloads.
    expect(() => GamebookCampaignSchema.parse({ ...validRow, gameRefKind: -1 })).toThrow();
  });

  it('rejects non-integer gameRefKind', () => {
    // .int() still rejects fractional values.
    expect(() => GamebookCampaignSchema.parse({ ...validRow, gameRefKind: 0.5 })).toThrow();
  });
});

describe('gamebook-campaigns client', () => {
  const fetchMock = vi.fn();

  beforeEach(() => {
    fetchMock.mockReset();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('createCampaign POSTs body and parses response', async () => {
    fetchMock.mockResolvedValueOnce(
      new Response(JSON.stringify(validRow), {
        status: 201,
        headers: { 'Content-Type': 'application/json' },
      })
    );

    const result = await createCampaign({ gameId: validRow.gameRefId, title: validRow.title });

    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toContain('/api/v1/gamebook/campaigns');
    expect(init.method).toBe('POST');
    expect(init.credentials).toBe('include');
    expect(JSON.parse(init.body as string)).toEqual({
      gameId: validRow.gameRefId,
      title: validRow.title,
    });
    expect(result.id).toBe(validRow.id);
  });

  it('getCampaign GETs by id', async () => {
    fetchMock.mockResolvedValueOnce(new Response(JSON.stringify(validRow), { status: 200 }));
    const result = await getCampaign(validRow.id);
    expect(fetchMock.mock.calls[0][0]).toContain(`/api/v1/gamebook/campaigns/${validRow.id}`);
    expect(result.title).toBe('Campagna #1');
  });

  it('getCampaignSpine GETs /spine and parses the spine (#2632)', async () => {
    const spine = {
      gameNightId: '44444444-4444-4444-a444-444444444444',
      gameNightTitle: 'Serata da Marco',
      organizerId: '55555555-5555-4555-a555-555555555555',
      gameNightStatus: 'InProgress',
      totalSessions: 2,
      completedSessions: 1,
      hasLiveSession: true,
      campaignStatus: 'InProgress',
    };
    fetchMock.mockResolvedValueOnce(new Response(JSON.stringify(spine), { status: 200 }));

    const result = await getCampaignSpine(validRow.id);

    expect(fetchMock.mock.calls[0][0]).toContain(`/api/v1/gamebook/campaigns/${validRow.id}/spine`);
    expect(result?.gameNightTitle).toBe('Serata da Marco');
    expect(result?.hasLiveSession).toBe(true);
  });

  it('getCampaignSpine returns null on 204 (standalone campaign)', async () => {
    fetchMock.mockResolvedValueOnce(new Response(null, { status: 204 }));
    const result = await getCampaignSpine(validRow.id);
    expect(result).toBeNull();
  });

  it('listMyCampaigns appends gameId query when provided', async () => {
    fetchMock.mockResolvedValueOnce(new Response(JSON.stringify([validRow]), { status: 200 }));
    await listMyCampaigns(validRow.gameRefId);
    expect(fetchMock.mock.calls[0][0]).toContain(`gameId=${validRow.gameRefId}`);
  });

  it('updateProgress PUTs new paragraph with gameBookId (C2 multi-book)', async () => {
    fetchMock.mockResolvedValueOnce(new Response(JSON.stringify(validRow), { status: 200 }));
    const gameBookId = '44444444-4444-4444-a444-444444444444';
    await updateProgress(validRow.id, gameBookId, 50);
    const [url, init] = fetchMock.mock.calls[0];
    expect(url).toContain(`/progress`);
    expect(init.method).toBe('PUT');
    expect(JSON.parse(init.body as string)).toEqual({ gameBookId, currentParagraph: 50 });
  });

  it('throws helpful error on non-2xx', async () => {
    fetchMock.mockResolvedValueOnce(new Response('forbidden', { status: 403 }));
    await expect(getCampaign(validRow.id)).rejects.toThrow(/403/);
  });

  // #5367: chi mostra l'errore lo riconosce dal codice della risposta (`error`), come la quota delle partite dal vivo
  // (`isSessionQuotaError`), e lo dice con parole sue. Il corpo grezzo non entra nel messaggio.
  it('a refusal carries the code of the answer, not its raw body', async () => {
    fetchMock.mockResolvedValueOnce(
      new Response(
        JSON.stringify({
          error: 'quota_exceeded',
          message: 'Concurrent session limit reached (3 sessions for Free tier).',
          correlationId: 'trace-1',
        }),
        { status: 400, headers: { 'Content-Type': 'application/json' } }
      )
    );

    const error = await createCampaign({ gameId: validRow.gameRefId, title: 'Campagna' }).catch(
      (thrown: unknown) => thrown
    );

    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({ statusCode: 400, code: 'quota_exceeded' });
    expect((error as ApiError).message).not.toContain('{');
    expect((error as ApiError).message).not.toContain('trace-1');
  });

  it('deleteCampaign: a refusal carries the code too', async () => {
    fetchMock.mockResolvedValueOnce(
      new Response(JSON.stringify({ error: 'forbidden', message: 'Not the owner' }), {
        status: 403,
        headers: { 'Content-Type': 'application/json' },
      })
    );

    const error = await deleteCampaign(validRow.id).catch((thrown: unknown) => thrown);

    expect(error).toBeInstanceOf(ApiError);
    expect(error).toMatchObject({ statusCode: 403, code: 'forbidden' });
    expect((error as ApiError).message).not.toContain('{');
  });

  it('getCampaignProgress GETs /progress and parses array (issue #1388)', async () => {
    const row = {
      bookId: '55555555-5555-4555-a555-555555555555',
      bookName: 'Press Start',
      lastLocation: '§250',
      lastVisitedAt: '2026-05-21T10:00:00Z',
    };
    fetchMock.mockResolvedValueOnce(new Response(JSON.stringify([row]), { status: 200 }));

    const result = await getCampaignProgress(validRow.id);

    expect(fetchMock.mock.calls[0][0]).toContain(
      `/api/v1/gamebook/campaigns/${validRow.id}/progress`
    );
    expect(result).toHaveLength(1);
    expect(result[0]).toEqual(row);
  });

  it('getCampaignProgress returns empty array when BE has no progress rows', async () => {
    fetchMock.mockResolvedValueOnce(new Response('[]', { status: 200 }));
    const result = await getCampaignProgress(validRow.id);
    expect(result).toEqual([]);
  });
});

describe('SessionBookProgressSchema', () => {
  const validRow = {
    bookId: '55555555-5555-4555-a555-555555555555',
    bookName: 'Rules Reference',
    lastLocation: '§120',
    lastVisitedAt: '2026-05-21T10:00:00Z',
  };

  it('parses valid row', () => {
    expect(() => SessionBookProgressSchema.parse(validRow)).not.toThrow();
  });

  it('rejects non-UUID bookId', () => {
    expect(() => SessionBookProgressSchema.parse({ ...validRow, bookId: 'not-a-uuid' })).toThrow();
  });

  it('rejects non-ISO lastVisitedAt', () => {
    expect(() =>
      SessionBookProgressSchema.parse({ ...validRow, lastVisitedAt: 'yesterday' })
    ).toThrow();
  });
});
