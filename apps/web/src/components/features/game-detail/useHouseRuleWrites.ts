/**
 * useHouseRuleWrites — #5419.
 *
 * The writes of the house rules of one game, as the two editors want them (`HouseRulesEditorCallbacks`): the
 * mutations of `useGameMemory`, and a refusal said with its reason (`houseRuleRefusal`), the cap of #5386 included.
 * Adding and editing give back the promise of the write, so a refused rule comes back with its text
 * (`useHouseRulesEditor`). The users: the section of the page of the game (`HouseRulesSection`) and `/games/[id]`
 * (`GameDetailView`), which before #5419 said nothing of a refusal.
 *
 * The message goes in a `catch` of the promise, not in an `onError` passed to the mutation: that one does not run if
 * the component has gone meanwhile, and the user would not know that the rule was not kept.
 */

'use client';

import { toast } from '@/components/layout/Toast';
import {
  useAddHouseRule,
  useRemoveHouseRule,
  useUpdateHouseRule,
} from '@/lib/domain-hooks/useGameMemory';

import { houseRuleRefusal } from './house-rule-errors';

import type { HouseRulesEditorCallbacks } from './useHouseRulesEditor';

export function useHouseRuleWrites(gameId: string): HouseRulesEditorCallbacks {
  const addHouseRule = useAddHouseRule(gameId);
  const updateHouseRule = useUpdateHouseRule(gameId);
  const removeHouseRule = useRemoveHouseRule(gameId);

  return {
    onAdd: description =>
      addHouseRule.mutateAsync(description).catch((error: unknown) => {
        toast.error(houseRuleRefusal(error, 'add'));
        throw error;
      }),
    onUpdate: (ruleId, description) =>
      updateHouseRule.mutateAsync({ ruleId, description }).catch((error: unknown) => {
        toast.error(houseRuleRefusal(error, 'update'));
        throw error;
      }),
    onDelete: ruleId => {
      void removeHouseRule.mutateAsync(ruleId).catch((error: unknown) => {
        toast.error(houseRuleRefusal(error, 'delete'));
      });
    },
  };
}
