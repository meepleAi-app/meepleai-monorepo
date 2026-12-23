/**
 * house-rule-errors — #5419.
 *
 * What the two editors of the house rules say when the server refuses a write. The cap of #5386 answers 400 with the
 * code `house_rules_limit`, and a rule too long answers 422 from the validator: the texts of the server are in
 * English, so the refusal is recognized by its code, and said in the words of the app. A rule gone meanwhile (404 on
 * an edit or a deletion, say from another device) says so. Any other refusal keeps the generic message of its action.
 *
 * The limits are those of `HouseRuleLimits.cs`; `__tests__/house-rule-errors.test.ts` reads them from that source.
 */

import { ApiError, NotFoundError, ValidationError } from '@/lib/api/core/errors';

/** `HouseRuleLimitExceededException.Code`. */
export const HOUSE_RULES_LIMIT_CODE = 'house_rules_limit';
/** `HouseRuleLimits.MaxCount`: the rules of one game. */
export const HOUSE_RULES_MAX_COUNT = 20;
/** `HouseRuleLimits.MaxTotalLength`: the characters of all the rules of one game. */
export const HOUSE_RULES_MAX_TOTAL_LENGTH = 6000;
/** `HouseRuleLimits.MaxLength`: the characters of one rule. */
export const HOUSE_RULE_MAX_LENGTH = 2000;

export type HouseRuleAction = 'add' | 'update' | 'delete';

const GENERIC: Readonly<Record<HouseRuleAction, string>> = {
  add: 'Non è stato possibile aggiungere la regola. Riprova.',
  update: 'Non è stato possibile salvare la regola. Riprova.',
  delete: 'Non è stato possibile eliminare la regola. Riprova.',
};

const LIMIT_REACHED =
  `Le regole della casa di questo gioco sono al limite: al massimo ${HOUSE_RULES_MAX_COUNT} regole, ` +
  `e ${HOUSE_RULES_MAX_TOTAL_LENGTH} caratteri in tutto. Accorcia o elimina una regola.`;

const RULE_TOO_LONG = `Una regola può essere lunga al massimo ${HOUSE_RULE_MAX_LENGTH} caratteri.`;

const RULE_GONE = 'Questa regola non c’è più: è stata eliminata.';

/** The message for a write of `action` that `error` refused. */
export function houseRuleRefusal(error: unknown, action: HouseRuleAction): string {
  if (error instanceof ApiError && error.code === HOUSE_RULES_LIMIT_CODE) return LIMIT_REACHED;
  if (error instanceof ValidationError && action !== 'delete') return RULE_TOO_LONG;
  if (error instanceof NotFoundError && action !== 'add') return RULE_GONE;
  return GENERIC[action];
}
