import { describe, expect, it } from 'vitest';

import { GamebookCampaignSpineSchema } from '../../gamebook-campaigns';
import { RecalcJobStatusDtoSchema } from '../admin-mechanic-extractor-validation.schemas';
import { RuleSpecCommentSchema } from '../chat.schemas';
import { ConfigurationHistoryDtoSchema } from '../config.schemas';
import { GameNightDtoSchema, GameNightPhotoDtoSchema } from '../game-nights.schemas';
import { EvaluationDetailDtoSchema } from '../kb-quality.schemas';
import { LiveSessionDiaryEntryDtoSchema, LiveSessionDtoSchema } from '../live-sessions.schemas';
import {
  PlayRecordDtoSchema,
  PlayRecordPhotoSchema,
  PlayRecordVersionSchema,
} from '../play-records.schemas';
import { PlaygroundTestScenarioSchema } from '../playground-scenarios.schemas';
import { SessionDtoSchema } from '../session-tracking.schemas';
import {
  DeleteRequestSchema,
  RulebookAnalysisDtoSchema,
  SharedGameDetailSchema,
  SharedGameDocumentSchema,
} from '../shared-games.schemas';

/**
 * #5369 — deleting an account no longer stops on the foreign keys to `users`: the games, comments
 * and admin traces it leaves behind stay, with the author set to `null`. These fields now arrive as
 * `null`, and a schema that refused it would fail the whole response for everyone else who reads it.
 * The field must still refuse anything that is neither a UUID nor `null`.
 */
const AUTHOR_ID = '0f9c1b8e-3a52-4d7e-9a61-2c4b5d6e7f80';

describe.each([
  ['LiveSessionDto.createdByUserId', LiveSessionDtoSchema.shape.createdByUserId],
  ['PlayRecordDto.createdByUserId', PlayRecordDtoSchema.shape.createdByUserId],
  ['SessionDto.userId', SessionDtoSchema.shape.userId],
  ['ConfigurationHistoryDto.changedByUserId', ConfigurationHistoryDtoSchema.shape.changedByUserId],
  ['RecalcJobStatusDto.triggeredByUserId', RecalcJobStatusDtoSchema.shape.triggeredByUserId],
  // #5515 2/3: the photos of nights and records, and the record's versions, stay with the others.
  ['GameNightPhotoDto.uploadedByUserId', GameNightPhotoDtoSchema.shape.uploadedByUserId],
  ['PlayRecordPhoto.uploadedByUserId', PlayRecordPhotoSchema.shape.uploadedByUserId],
  ['PlayRecordVersion.createdByUserId', PlayRecordVersionSchema.shape.createdByUserId],
  // #5515 2/3: the live session's diary entries stay with the other players.
  ['LiveSessionDiaryEntryDto.authorId', LiveSessionDiaryEntryDtoSchema.shape.authorId],
  // #5515 2/3: the admin traces stay, without the admin or editor who left them.
  ['EvaluationDetailDto.triggeredByAdminId', EvaluationDetailDtoSchema.shape.triggeredByAdminId],
  ['SharedGameDocument.createdBy', SharedGameDocumentSchema.shape.createdBy],
  ['DeleteRequest.requestedBy', DeleteRequestSchema.shape.requestedBy],
  ['RulebookAnalysisDto.createdBy', RulebookAnalysisDtoSchema.shape.createdBy],
  // #5515 2/3: the catalog game stays, without whoever created or proposed it. The system (the seed, the BGG import
  // of an admin who is gone) also writes null.
  ['SharedGameDetail.createdBy', SharedGameDetailSchema.shape.createdBy],
  // #5515 G: the night stays, without the organizer who deleted the account; the page says «Account eliminato».
  ['GameNightDto.organizerId', GameNightDtoSchema.shape.organizerId],
  ['GamebookCampaignSpine.organizerId', GamebookCampaignSpineSchema.shape.organizerId],
])('%s (#5369)', (_name, field) => {
  it('accepts null: the author deleted the account', () => {
    expect(field.safeParse(null).success).toBe(true);
  });

  it('accepts the id of an author who still has an account', () => {
    expect(field.safeParse(AUTHOR_ID).success).toBe(true);
  });

  it.each(['', 'not-a-uuid', undefined])('refuses %s', value => {
    expect(field.safeParse(value).success).toBe(false);
  });
});

describe('RuleSpecComment.userId (#5369)', () => {
  const comment = {
    id: '6b1d2c3e-4f50-4a6b-8c7d-9e0f1a2b3c4d',
    gameId: '7c2e3d4f-5a61-4b7c-9d8e-0f1a2b3c4d5e',
    version: '1.0',
    atomId: null,
    lineNumber: 12,
    lineContext: null,
    parentCommentId: null,
    replies: [],
    userId: AUTHOR_ID,
    userDisplayName: 'Unknown',
    commentText: 'Il setup va prima del turno.',
    isResolved: false,
    resolvedByUserId: null,
    resolvedByDisplayName: null,
    resolvedAt: null,
    mentionedUserIds: [],
    createdAt: '2026-12-21T10:00:00+00:00',
    updatedAt: null,
  };

  it('keeps a comment, and its replies, whose author deleted the account', () => {
    const orphan = { ...comment, userId: null };
    const result = RuleSpecCommentSchema.safeParse({ ...comment, replies: [orphan] });

    expect(result.success).toBe(true);
    expect(RuleSpecCommentSchema.safeParse(orphan).success).toBe(true);
  });

  it('still refuses an author id that is not a UUID', () => {
    expect(RuleSpecCommentSchema.safeParse({ ...comment, userId: 'not-a-uuid' }).success).toBe(
      false
    );
  });
});

/**
 * #5515 2/3: the playground scenario's author was never checked as a UUID (`z.string()`), and this
 * change does not tighten it: it only lets the scenario of a deleted admin through.
 */
describe('PlaygroundTestScenario.createdBy (#5515)', () => {
  const field = PlaygroundTestScenarioSchema.shape.createdBy;

  it('accepts null: the admin who created the scenario deleted the account', () => {
    expect(field.safeParse(null).success).toBe(true);
  });

  it('accepts the id of an admin who still has an account', () => {
    expect(field.safeParse(AUTHOR_ID).success).toBe(true);
  });

  it.each([undefined, 42])('refuses %s', value => {
    expect(field.safeParse(value).success).toBe(false);
  });
});

describe('GameNightDto.organizerName (#5515)', () => {
  const field = GameNightDtoSchema.shape.organizerName;

  it('accepts null: the organizer deleted the account', () => {
    expect(field.safeParse(null).success).toBe(true);
  });

  it('accepts the name of an organizer who still has an account', () => {
    expect(field.safeParse('Marco').success).toBe(true);
  });

  it('refuses a missing name', () => {
    expect(field.safeParse(undefined).success).toBe(false);
  });
});
