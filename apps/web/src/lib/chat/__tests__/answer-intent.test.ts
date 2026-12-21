/**
 * Answer intents — #4404 (ADR-098 §5).
 *
 * The chat selector stops choosing an «agent» and chooses the SHAPE of the answer the single agent gives. The list
 * lives in one place on each side, and a test compares them: a list that drifts silently is how the selector came
 * to offer `stratega` and `narratore` while the backend refused both.
 */

import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';

import { describe, expect, it } from 'vitest';

import {
  ANSWER_INTENTS,
  ANSWER_INTENT_DESCRIPTIONS,
  ANSWER_INTENT_LABELS,
  intentOf,
} from '../answer-intent';

describe('ANSWER_INTENTS', () => {
  it('are auto, tutor and secca, in the order the selector shows them', () => {
    expect([...ANSWER_INTENTS]).toEqual(['auto', 'tutor', 'secca']);
  });

  it('each has a label and a description', () => {
    for (const intent of ANSWER_INTENTS) {
      expect(ANSWER_INTENT_LABELS[intent].trim().length).toBeGreaterThan(0);
      expect(ANSWER_INTENT_DESCRIPTIONS[intent].trim().length).toBeGreaterThan(0);
    }
  });

  it('call the third one «Risposta secca», not by its id', () => {
    expect(ANSWER_INTENT_LABELS.secca).toBe('Risposta secca');
  });

  it('promise the page of the manual in «Risposta secca», not just a citation (#5367, D16)', () => {
    expect(ANSWER_INTENT_DESCRIPTIONS.secca).toBe(
      'Una sola frase, con la pagina del manuale. Se il manuale non risponde, lo dice e basta'
    );
  });
});

describe('intentOf', () => {
  it.each([
    ['auto', 'auto'],
    ['tutor', 'tutor'],
    ['secca', 'secca'],
    ['Tutor', 'tutor'],
    ['  SECCA ', 'secca'],
  ])('reads the stored %j as %j', (stored, expected) => {
    expect(intentOf(stored)).toBe(expected);
  });

  it.each([null, undefined, '', '   ', 'arbitro', 'decisore', 'stratega', 'narratore', 'whatever'])(
    'reads %j as auto, so the selector is never left empty',
    stored => {
      expect(intentOf(stored)).toBe('auto');
    }
  );
});

describe('the two lists', () => {
  // The backend list is read from its source: there is no endpoint to ask, and the test must fail the moment
  // one side changes without the other.
  const source = readFileSync(
    resolve(
      process.cwd(),
      '../api/src/Api/BoundedContexts/KnowledgeBase/Domain/ValueObjects/AnswerIntent.cs'
    ),
    'utf8'
  );

  const constants = new Map(
    [...source.matchAll(/public const string (\w+) = "([^"]+)";/g)].map(m => [m[1], m[2]])
  );

  it('the backend names its intents with the same ids', () => {
    const all = /public static IReadOnlyList<string> All \{ get; \} = \[([^\]]+)\];/.exec(source);
    expect(all, 'the All list of AnswerIntent.cs').not.toBeNull();

    const names = all![1].split(',').map(name => name.trim());
    // A name the constants regex cannot resolve (an `internal const`, a `static readonly`) must fail here, not
    // drop out of the comparison and leave it green.
    const unresolved = names.filter(name => !constants.has(name));
    expect(unresolved, 'names in All that the test could not resolve to an id').toEqual([]);
    expect(names.length).toBeGreaterThan(0);

    const backend = names.map(name => constants.get(name)!);

    expect(backend).toEqual([...ANSWER_INTENTS]);
  });
});
