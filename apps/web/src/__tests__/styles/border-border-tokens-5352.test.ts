import { describe, expect, it } from 'vitest';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';

// #5352: in Tailwind 4 an utility exists only for a variable of @theme. `--border-strong` and `--border-light` existed,
// `--color-border-strong` and `--color-border-light` did not, so `border-border-strong` and `border-border-light`
// produced no CSS — measured in the compiled CSS of a build of main-dev: rules for `.border-border`, none for either —
// and the border fell back to the base `* { border-color: var(--border) }`. `hover:border-border-strong` did nothing.
const SRC = resolve(__dirname, '..', '..');
const STYLES = join(SRC, 'styles');
const withoutComments = (text: string) => text.replace(/\/\*[\s\S]*?\*\//g, '');
const GLOBALS = withoutComments(readFileSync(join(STYLES, 'globals.css'), 'utf8'));
const CANONICAL = withoutComments(
  readFileSync(join(STYLES, 'design-tokens-canonical.css'), 'utf8')
);

function files(dir: string, keep: (path: string) => boolean): string[] {
  return readdirSync(dir).flatMap(name => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) return name === 'node_modules' ? [] : files(path, keep);
    return keep(path) ? [path] : [];
  });
}

/** The `@theme inline { … }` block of globals.css: the variables Tailwind turns into utilities. */
function themeInline(): string {
  const start = GLOBALS.indexOf('@theme inline {');
  if (start === -1) throw new Error('@theme inline not found in globals.css');
  const end = GLOBALS.indexOf('\n}', start);
  return GLOBALS.slice(start, end);
}

/** The names X of every `border-border-X` class written in the sources, variants and opacity included. */
function borderBorderNames(): Map<string, string[]> {
  const names = new Map<string, string[]>();
  const sources = files(
    SRC,
    path => /\.(tsx?|mdx)$/.test(path) && resolve(path) !== resolve(__filename)
  );
  for (const path of sources) {
    // No variant prefix in the pattern: in `hover:border-border-strong` the `:` already satisfies the lookbehind, and a
    // `(?:[\w-]+:)*` prefix backtracks on every long run of word characters (the first draft hung the worker).
    for (const [, name] of readFileSync(path, 'utf8').matchAll(
      /(?<![\w-])border-border-([a-z]+)(?:\/\d+)?(?![\w-])/g
    )) {
      const where = relative(SRC, path).replace(/\\/g, '/');
      names.set(name, [...(names.get(name) ?? []), where]);
    }
  }
  return names;
}

describe('border-border-* utilities (#5352)', () => {
  const used = borderBorderNames();

  it('the scan finds the two families the issue is about, so the next test is not green for nothing', () => {
    expect([...used.keys()]).toEqual(expect.arrayContaining(['strong', 'light']));
  });

  it('every border-border-X written in the sources has --color-border-X in @theme', () => {
    const theme = themeInline();
    const missing = [...used.keys()]
      .filter(name => !new RegExp(`\\n\\s*--color-border-${name}\\s*:`).test(theme))
      .map(name => `border-border-${name} (${used.get(name)?.[0]}, …)`);
    expect(missing).toEqual([]);
  });

  it('the utility reads the canonical rgba() directly, not as an HSL triplet (#4570)', () => {
    const theme = themeInline();
    for (const name of ['strong', 'light']) {
      expect(theme).toMatch(
        new RegExp(`\\n\\s*--color-border-${name}:\\s*var\\(--border-${name}\\);`)
      );
    }
  });

  it('no brace inside @theme inline but the opening one, comments included', () => {
    // `components/ui/entity-tokens.test.ts` ends the block at its first `}`: the comment of #5352 quoted the base rule
    // `* { border-color: … }`, and that test stopped seeing every --color-entity-* after it (shard 3/4 of PR #5572).
    // On the file as it is: GLOBALS has its comments taken out, and a guard on it would see nothing.
    const raw = readFileSync(join(STYLES, 'globals.css'), 'utf8');
    const start = raw.indexOf('@theme inline {');
    const body = raw.slice(raw.indexOf('{', start) + 1, raw.indexOf('\n}', start));
    expect(body).toContain('--color-entity-game:');
    expect(body).not.toMatch(/[{}]/);
  });

  it('--border-strong and --border-light are the canonical ones, in both themes, and globals.css does not redefine them', () => {
    // A redefinition in globals.css loses on <html> (`:root[data-theme=…]` is more specific) but wins inside a nested
    // dark scope such as the admin shell, where `[data-theme="dark"]` ties and globals.css comes later: there the
    // border would be a grey the mockups do not have.
    for (const name of ['--border-strong', '--border-light']) {
      expect(CANONICAL.match(new RegExp(`\\n\\s*${name}:\\s*rgba\\(`, 'g'))?.length).toBe(2);
      expect(GLOBALS).not.toMatch(new RegExp(`\\n\\s*${name}\\s*:`));
    }
  });
});
