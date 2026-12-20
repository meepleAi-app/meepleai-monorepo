/**
 * The labels of the game-night-new stories (#5413).
 *
 * The stories pass MOCK_SP7_CREATE_LABELS to the whole wizard. Until #5413
 * its step labels were `{} as never`, and every story from step 3 on died on
 * `labels.inviteeCount is not a function`. The fixture is now typed as
 * GameNightCreateWizardLabels, but the typecheck excludes __tests__, so
 * nothing checked it against the contract: a label added to the wizard and to
 * buildWizardLabels would be missing from the stories in silence (a missing
 * string renders as nothing). This test holds the fixture to the labels the
 * page builds, key by key, with functions where the page has functions.
 */
import { describe, expect, it } from 'vitest';

import { MOCK_SP7_CREATE_LABELS } from '@/__tests__/fixtures/mockup-pilots/sp6-7-nano/sp7-game-night-new';

import { buildWizardLabels } from '../_content';

/** The keys of a labels object, with `string` or `function` at each leaf. */
function shapeOf(value: unknown): unknown {
  if (typeof value === 'function') return 'function';
  if (value !== null && typeof value === 'object') {
    return Object.fromEntries(Object.entries(value).map(([key, v]) => [key, shapeOf(v)]));
  }
  return typeof value;
}

describe('MOCK_SP7_CREATE_LABELS', () => {
  it('has the labels the page builds, key by key', () => {
    const built = buildWizardLabels(key => key);
    expect(shapeOf(MOCK_SP7_CREATE_LABELS)).toEqual(shapeOf(built));
  });

  it('is not compared against an empty object', () => {
    const built = buildWizardLabels(key => key) as unknown as Record<string, unknown>;
    expect(Object.keys(built).length).toBeGreaterThan(5);
    expect(typeof (built.step3 as Record<string, unknown>).inviteeCount).toBe('function');
  });
});
