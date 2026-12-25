/**
 * #5357: every page of the app says its title in the tab (WCAG 2.4.2), and a screen reader hears it on arrival.
 *
 * Without one the tab says the generic title of the root layout, the same on every page, and the route announcer has
 * nothing to tell apart. A page has a title when one of these says it:
 * - the page: `export const metadata`, `generateMetadata`, or `useDocumentTitle(` (a client page cannot export
 *   metadata);
 * - a module the page imports from its own folder or below (`./_components/GameDetailView`), with `useDocumentTitle(`;
 * - a layout above the page, the root layout excepted.
 *
 * A page that only sends the user elsewhere needs none, and says so in its type: its default export returns `never`
 * (`redirect()` returns `never`, so the compiler checks it renders nothing).
 *
 * The source is read, as the architecture gates do; vitest runs from apps/web.
 */

import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { dirname, join, relative, resolve, sep } from 'node:path';

import { describe, expect, it } from 'vitest';

const APP = join(process.cwd(), 'src', 'app');
const ROOT_LAYOUT = join(APP, 'layout.tsx');

const SAYS_A_TITLE =
  /export\s+const\s+metadata\b|export\s+(async\s+)?function\s+generateMetadata\b|\buseDocumentTitle\(/;
const DECLARES_A_TITLE =
  /export\s+const\s+metadata\b|export\s+(async\s+)?function\s+generateMetadata\b/;
const LOCAL_IMPORT = /from\s+['"](\.\/[^'"]+)['"]/g;
const ONLY_REDIRECTS =
  /export\s+default\s+(async\s+)?function\s+\w*\s*\([^)]*\)\s*:\s*(Promise<never>|never)\s*\{/;

function pages(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap(entry => {
    if (entry.isDirectory()) return entry.name === '__tests__' ? [] : pages(join(dir, entry.name));
    return entry.name === 'page.tsx' ? [join(dir, entry.name)] : [];
  });
}

function read(path: string): string {
  return readFileSync(path, 'utf8');
}

function moduleAt(from: string, specifier: string): string | null {
  const base = resolve(dirname(from), specifier);
  for (const candidate of [
    `${base}.tsx`,
    `${base}.ts`,
    join(base, 'index.tsx'),
    join(base, 'index.ts'),
  ]) {
    if (existsSync(candidate)) return candidate;
  }
  return null;
}

/** Where the title of the page is said, or `null`. */
function titleOf(page: string): string | null {
  const source = read(page);
  if (SAYS_A_TITLE.test(source)) return page;
  for (const [, specifier] of source.matchAll(LOCAL_IMPORT)) {
    const module = moduleAt(page, specifier);
    if (module && /\buseDocumentTitle\(/.test(read(module))) return module;
  }
  for (let dir = dirname(page); dir.startsWith(APP); dir = dirname(dir)) {
    const layout = join(dir, 'layout.tsx');
    if (layout !== ROOT_LAYOUT && existsSync(layout) && SAYS_A_TITLE.test(read(layout)))
      return layout;
    if (dir === APP) break;
  }
  return null;
}

const ALL = pages(APP);
const name = (path: string) => relative(APP, path).split(sep).join('/');

describe('the title of every page (#5357)', () => {
  it('finds the pages of the app', () => {
    expect(ALL.length).toBeGreaterThan(100);
    expect(ALL.map(name)).toContain('(authenticated)/library/page.tsx');
  });

  it('every page that shows something says its title', () => {
    const untitled = ALL.filter(page => !ONLY_REDIRECTS.test(read(page)) && titleOf(page) === null);

    expect(
      untitled.map(name),
      'pages without a title of their own: the tab says the generic one'
    ).toEqual([]);
  });

  it('a page that only redirects says nothing in its tab, and declares no title', () => {
    const redirects = ALL.filter(page => ONLY_REDIRECTS.test(read(page)));

    expect(redirects.map(name)).toContain('(authenticated)/sessions/new/page.tsx');
    for (const page of redirects) {
      expect(
        DECLARES_A_TITLE.test(read(page)),
        `${name(page)} declares a title it never shows`
      ).toBe(false);
    }
  });

  it('a client page does not export metadata: Next refuses it there, the page uses useDocumentTitle', () => {
    const client = ALL.filter(page => /^\s*['"]use client['"];?\s*$/m.test(read(page)));

    expect(client.filter(page => DECLARES_A_TITLE.test(read(page))).map(name)).toEqual([]);
  });

  it('the root layout does not count: its title is the generic one of the app', () => {
    expect(titleOf(join(APP, '(authenticated)', 'sessions', 'new', 'page.tsx'))).toBeNull();
  });
});
