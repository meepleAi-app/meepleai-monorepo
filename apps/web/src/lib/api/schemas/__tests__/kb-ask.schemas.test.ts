import { describe, it, expect } from 'vitest';
import { KbCitationSchema, KbAskEventSchema, type KbAskEvent } from '../kb-ask.schemas';

describe('KbCitationSchema', () => {
  it('parses a valid page-level citation (D-E: no chunkId)', () => {
    const valid = {
      docId: '550e8400-e29b-41d4-a716-446655440000',
      source: '550e8400-e29b-41d4-a716-446655440000',
      page: 14,
      snippet: 'The Scout class begins with three signature abilities.',
      score: 0.87,
    };
    expect(KbCitationSchema.parse(valid)).toEqual(valid);
  });

  it('rejects negative page numbers', () => {
    expect(() =>
      KbCitationSchema.parse({
        docId: 'd',
        source: 's',
        page: -1,
        snippet: 't',
        score: 0.5,
      })
    ).toThrow();
  });

  it('rejects missing required fields', () => {
    expect(() => KbCitationSchema.parse({ docId: 'd' })).toThrow();
  });
});

describe('KbCitationSchema — chunk-level fields (#1702)', () => {
  const basePayload = {
    docId: 'doc-123',
    source: 'PDF:doc-123',
    page: 14,
    snippet: 'rules text',
    score: 0.85,
  };

  it('parses cleanly when chunk fields are absent (page-level legacy payload)', () => {
    const result = KbCitationSchema.safeParse(basePayload);
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.chunkId).toBeUndefined();
      expect(result.data.chunkPosition).toBeUndefined();
    }
  });

  it('parses cleanly with both chunk fields set (cross-game chunk-level payload)', () => {
    const result = KbCitationSchema.safeParse({
      ...basePayload,
      chunkId: 'doc-123_3',
      chunkPosition: 3,
    });
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.chunkId).toBe('doc-123_3');
      expect(result.data.chunkPosition).toBe(3);
    }
  });

  it('parses cleanly with only chunkId (partial set)', () => {
    const result = KbCitationSchema.safeParse({
      ...basePayload,
      chunkId: 'doc-123_0',
    });
    expect(result.success).toBe(true);
    if (result.success) {
      expect(result.data.chunkId).toBe('doc-123_0');
      expect(result.data.chunkPosition).toBeUndefined();
    }
  });

  it('rejects chunkPosition that is negative', () => {
    const result = KbCitationSchema.safeParse({ ...basePayload, chunkPosition: -1 });
    expect(result.success).toBe(false);
  });

  it('rejects chunkPosition that is non-integer', () => {
    const result = KbCitationSchema.safeParse({ ...basePayload, chunkPosition: 1.5 });
    expect(result.success).toBe(false);
  });
});

describe('KbAskEventSchema (discriminated union on numeric type)', () => {
  it('parses StateUpdate (type=0)', () => {
    const evt = { type: 0 as const, data: { message: 'Ricerca…' } };
    const parsed = KbAskEventSchema.parse(evt);
    expect(parsed.type).toBe(0);
  });

  it('parses Citations (type=1)', () => {
    const evt = {
      type: 1 as const,
      data: {
        citations: [
          {
            docId: 'd',
            source: 's',
            page: 14,
            snippet: 't',
            score: 0.9,
          },
        ],
      },
    };
    expect(KbAskEventSchema.parse(evt).type).toBe(1);
  });

  it('parses Token (type=7)', () => {
    expect(KbAskEventSchema.parse({ type: 7 as const, data: { token: 'hello' } }).type).toBe(7);
  });

  it('parses Complete (type=4) with null confidence', () => {
    const evt = {
      type: 4 as const,
      data: {
        totalTokens: 412,
        promptTokens: 150,
        completionTokens: 262,
        estimatedReadingTimeMinutes: 0,
        confidence: null,
      },
    };
    expect(KbAskEventSchema.parse(evt).type).toBe(4);
  });

  it('parses Error (type=5) with message + code', () => {
    const evt = {
      type: 5 as const,
      data: { message: 'RBAC failed', code: 'RBAC_RESOLUTION_FAILED' },
    };
    expect(KbAskEventSchema.parse(evt).type).toBe(5);
  });

  it('rejects unknown type value (e.g. 99)', () => {
    expect(() => KbAskEventSchema.parse({ type: 99, data: {} })).toThrow();
  });
});

describe('KbAskEventSchema — il filo vero del backend (#4168)', () => {
  it('maps a per-game citation, stripping the PDF: prefix from the docId', () => {
    const parsed = KbAskEventSchema.parse({
      type: 1,
      data: {
        citations: [{ text: 'rules text', source: 'PDF:doc-123', page: 3, line: 0, score: 0.8 }],
      },
    });
    expect(parsed).toEqual({
      type: 1,
      data: {
        citations: [
          { docId: 'doc-123', source: 'PDF:doc-123', page: 3, snippet: 'rules text', score: 0.8 },
        ],
      },
    });
  });

  it('maps an error without a code to a generic code instead of dropping it', () => {
    const parsed = KbAskEventSchema.parse({
      type: 5,
      data: { errorMessage: 'boom', errorCode: null },
    });
    expect(parsed).toEqual({ type: 5, data: { message: 'boom', code: 'UNKNOWN' } });
  });

  it('ignores the gameId of an ownership denial', () => {
    const parsed = KbAskEventSchema.parse({
      type: 5,
      data: {
        errorMessage: 'Dichiara il possesso.',
        errorCode: 'RAG_OWNERSHIP_REQUIRED',
        gameId: 'g-1',
      },
    });
    expect(parsed.data).toEqual({
      message: 'Dichiara il possesso.',
      code: 'RAG_OWNERSHIP_REQUIRED',
    });
  });

  /**
   * #4168 (5g-b): la domanda fermata dalla quota del piano porta i numeri e il link ai piani,
   * con gli stessi nomi del 403 tier_limit_exceeded. Il pannello li mostra: lo schema non li butta.
   */
  it('keeps what the backend says about the plan quota', () => {
    const parsed = KbAskEventSchema.parse({
      type: 5,
      data: {
        errorMessage: 'Tier limit exceeded: AgentQuery (3/3)',
        errorCode: 'TIER_LIMIT_EXCEEDED',
        limitType: 'AgentQuery',
        current: 3,
        max: 3,
        upgradeUrl: '/pricing',
      },
    });

    expect(parsed.data).toEqual({
      message: 'Tier limit exceeded: AgentQuery (3/3)',
      code: 'TIER_LIMIT_EXCEEDED',
      tierLimit: { current: 3, max: 3, upgradeUrl: '/pricing' },
    });
  });

  /**
   * #5367: quando riparte il contatore lo dice il server (`resetsAt`), come nella chat del gioco. Senza, l'avviso
   * ricadrebbe sulla mezzanotte UTC, che non è la fine della finestra vera.
   */
  it('keeps when the quota counter starts again, as the backend says it', () => {
    const parsed = KbAskEventSchema.parse({
      type: 5,
      data: {
        errorMessage: 'Tier limit exceeded: AgentQuery (3/3)',
        errorCode: 'TIER_LIMIT_EXCEEDED',
        current: 3,
        max: 3,
        upgradeUrl: '/pricing',
        resetsAt: '2026-12-15T10:30:00Z',
      },
    });

    expect(parsed.data).toEqual({
      message: 'Tier limit exceeded: AgentQuery (3/3)',
      code: 'TIER_LIMIT_EXCEEDED',
      tierLimit: { current: 3, max: 3, upgradeUrl: '/pricing', resetsAt: '2026-12-15T10:30:00Z' },
    });
  });

  it('keeps resetsAt in the shape of the page too', () => {
    const parsed = KbAskEventSchema.parse({
      type: 5,
      data: {
        message: 'Per oggi le domande sono finite',
        code: 'TIER_LIMIT_EXCEEDED',
        tierLimit: { current: 3, max: 3, resetsAt: '2026-12-15T10:30:00Z' },
      },
    });

    expect(parsed.data).toMatchObject({ tierLimit: { resetsAt: '2026-12-15T10:30:00Z' } });
  });

  /** Solo per quel codice: gli altri errori restano com'erano, senza un campo in più. */
  it('does not attach the plan quota to another error', () => {
    const parsed = KbAskEventSchema.parse({
      type: 5,
      data: { errorMessage: 'boom', errorCode: 'RETRIEVAL_FAILED', current: 3, max: 3 },
    });

    expect(parsed.data).toEqual({ message: 'boom', code: 'RETRIEVAL_FAILED' });
    expect(parsed.data).not.toHaveProperty('tierLimit');
  });
});

describe('KbCitationSchema — pagina assente (#4819)', () => {
  // Un campo obbligatorio che il server smette di mandare (o manda null) fa fallire la validazione
  // dell'intero evento, e `kbAskClient` lo scarta in silenzio: ordine «frontend tollerante, poi server».
  const noPage = { docId: 'd', source: 'PDF:d', page: null, snippet: 't', score: 0.5 };

  it('accepts a citation in the page shape whose page is null', () => {
    expect(KbCitationSchema.parse(noPage).page).toBeNull();
  });

  it('accepts a citation in the page shape that does not carry the page at all', () => {
    const { page: _page, ...withoutKey } = noPage;
    expect(KbCitationSchema.parse(withoutKey).page).toBeNull();
  });

  it('accepts a wire citation that does not carry the page at all, and reads it as no page', () => {
    const wire = { text: 'rules', source: 'PDF:d', line: 0, score: 0.5 };
    const parsed = KbAskEventSchema.parse({ type: 1, data: { citations: [wire] } }) as Extract<
      KbAskEvent,
      { type: 1 }
    >;

    expect(parsed.data.citations[0]?.page).toBeNull();
  });

  it('accepts a Citations event whose wire citation has a null page, in both shapes', () => {
    const wire = { text: 'rules', source: 'PDF:d', page: null, line: 0, score: 0.5 };
    const parsed = KbAskEventSchema.parse({
      type: 1,
      data: { citations: [wire, noPage] },
    }) as Extract<KbAskEvent, { type: 1 }>;

    expect(parsed.data.citations.map(c => c.page)).toEqual([null, null]);
    expect(parsed.data.citations[0]?.docId).toBe('d');
  });

  it('still reads a citation that has a page', () => {
    const wire = { text: 'rules', source: 'PDF:d', page: 14, line: 0, score: 0.5 };
    const parsed = KbAskEventSchema.parse({ type: 1, data: { citations: [wire] } }) as Extract<
      KbAskEvent,
      { type: 1 }
    >;

    expect(parsed.data.citations[0]?.page).toBe(14);
  });
});
