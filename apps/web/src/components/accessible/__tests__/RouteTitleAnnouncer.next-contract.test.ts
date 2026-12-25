/**
 * #5357: what `RouteTitleAnnouncer` takes from Next's route announcer, read in the Next that is installed.
 *
 * - The element and the id of Next's live region: without them the announcer could not see what Next has just said,
 *   and a screen reader would hear the same title twice (Next reads it again at every change of its tree).
 * - What Next reads, and when: the title, or the first `<h1>` without one, in an effect of the change of the router's
 *   tree only. The announcer starts from what Next read and says only a title that arrives later.
 *
 * If one of these fails after an upgrade of Next, read `app-router-announcer.js` again before changing the announcer.
 */

import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

const ANNOUNCER = join(
  process.cwd(),
  'node_modules',
  'next',
  'dist',
  'client',
  'components',
  'app-router-announcer.js'
);

const source = readFileSync(ANNOUNCER, 'utf8');

describe("Next's route announcer, as RouteTitleAnnouncer reads it (#5357)", () => {
  it('keeps its live region in the shadow root of a <next-route-announcer>, with the id __next-route-announcer__', () => {
    expect(source).toContain("const ANNOUNCER_TYPE = 'next-route-announcer';");
    expect(source).toContain("const ANNOUNCER_ID = '__next-route-announcer__';");
    expect(source).toMatch(/document\.createElement\(ANNOUNCER_TYPE\)/);
    expect(source).toMatch(/announcer\.id = ANNOUNCER_ID;/);
    expect(source).toMatch(/attachShadow\(/);
  });

  it('reads document.title, or the text of the first <h1> when the title is empty', () => {
    expect(source).toMatch(/if \(document\.title\) \{\s*currentTitle = document\.title;/);
    expect(source).toContain("document.querySelector('h1')");
  });

  it('reads it in an effect of the change of the router tree, and nowhere else', () => {
    expect(source.match(/document\.title/g)).toHaveLength(2);
    expect(source).toMatch(/previousTitle\.current = currentTitle;\s*\}, \[\s*tree\s*\]\);/);
  });
});
