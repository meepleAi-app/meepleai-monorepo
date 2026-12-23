/**
 * house-rule-errors — what the two editors of the house rules say when the server refuses a write (#5419).
 *
 * The cap of #5386 answers 400 with the code `house_rules_limit`, and a rule too long answers 422 from the validator.
 * The texts of the server are in English: the app recognizes the refusal by its code and says it in its own words, with
 * the numbers of `HouseRuleLimits.cs`, read here from the source so that the two cannot drift.
 */

import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { describe, expect, it } from 'vitest';

import { ApiError, NotFoundError, ServerError, ValidationError } from '@/lib/api/core/errors';

import {
  HOUSE_RULE_MAX_LENGTH,
  HOUSE_RULES_LIMIT_CODE,
  HOUSE_RULES_MAX_COUNT,
  HOUSE_RULES_MAX_TOTAL_LENGTH,
  houseRuleRefusal,
} from '../house-rule-errors';

/** A constant of `HouseRuleLimits` (`public const int Name = n;`), read from the source of the backend. */
function backendLimit(name: string): number {
  // The tests run with cwd = apps/web.
  const source = readFileSync(
    resolve(process.cwd(), '../api/src/Api/SharedKernel/Domain/Validation/HouseRuleLimits.cs'),
    'utf8'
  );
  const match = source.match(new RegExp(`public const int ${name} = (\\d+);`));
  if (!match) throw new Error(`HouseRuleLimits.${name} not found`);
  return Number(match[1]);
}

const limitRefusal = () =>
  new ApiError({
    message: 'A game\u2019s memory cannot hold more than 20 house rules.',
    statusCode: 400,
    code: HOUSE_RULES_LIMIT_CODE,
  });

describe('house-rule-errors (#5419)', () => {
  it('the limits are the ones of HouseRuleLimits.cs', () => {
    expect(HOUSE_RULES_MAX_COUNT).toBe(backendLimit('MaxCount'));
    expect(HOUSE_RULES_MAX_TOTAL_LENGTH).toBe(backendLimit('MaxTotalLength'));
    expect(HOUSE_RULE_MAX_LENGTH).toBe(backendLimit('MaxLength'));
  });

  it('the code is the one of HouseRuleLimitExceededException', () => {
    const source = readFileSync(
      resolve(
        process.cwd(),
        '../api/src/Api/BoundedContexts/AgentMemory/Domain/Exceptions/HouseRuleLimitExceededException.cs'
      ),
      'utf8'
    );
    expect(source).toContain(`public const string Code = "${HOUSE_RULES_LIMIT_CODE}";`);
  });

  it('the cap, on an add or an edit, says the limits in Italian, not the English of the server', () => {
    for (const action of ['add', 'update'] as const) {
      const message = houseRuleRefusal(limitRefusal(), action);
      expect(message).toContain(`${HOUSE_RULES_MAX_COUNT} regole`);
      expect(message).toContain(`${HOUSE_RULES_MAX_TOTAL_LENGTH} caratteri`);
      expect(message).not.toContain('memory');
    }
  });

  it('a 422 of the validator, on an add or an edit, says the length of one rule', () => {
    const tooLong = new ValidationError({ message: 'Description cannot exceed 2000 characters' });
    expect(houseRuleRefusal(tooLong, 'add')).toContain(`${HOUSE_RULE_MAX_LENGTH} caratteri`);
    expect(houseRuleRefusal(tooLong, 'update')).toContain(`${HOUSE_RULE_MAX_LENGTH} caratteri`);
  });

  it('any other refusal keeps the generic message of its action', () => {
    const down = new ServerError({ message: 'Internal server error' });
    expect(houseRuleRefusal(down, 'add')).toBe(
      'Non è stato possibile aggiungere la regola. Riprova.'
    );
    expect(houseRuleRefusal(down, 'update')).toBe(
      'Non è stato possibile salvare la regola. Riprova.'
    );
    expect(houseRuleRefusal(down, 'delete')).toBe(
      'Non è stato possibile eliminare la regola. Riprova.'
    );
    expect(houseRuleRefusal(new Error('boom'), 'add')).toBe(
      'Non è stato possibile aggiungere la regola. Riprova.'
    );
  });

  it('a rule gone meanwhile (404), on an edit or a deletion, says that it is no longer there', () => {
    const gone = new NotFoundError({ message: 'House rule not found' });
    expect(houseRuleRefusal(gone, 'update')).toBe('Questa regola non c’è più: è stata eliminata.');
    expect(houseRuleRefusal(gone, 'delete')).toBe('Questa regola non c’è più: è stata eliminata.');
    // A 404 on an add is not a rule gone: the game is.
    expect(houseRuleRefusal(gone, 'add')).toBe(
      'Non è stato possibile aggiungere la regola. Riprova.'
    );
  });

  it('another 400 is not the cap: the code decides, not the status', () => {
    const other = new ApiError({ message: 'nope', statusCode: 400, code: 'domain_error' });
    expect(houseRuleRefusal(other, 'add')).toBe(
      'Non è stato possibile aggiungere la regola. Riprova.'
    );
  });
});
