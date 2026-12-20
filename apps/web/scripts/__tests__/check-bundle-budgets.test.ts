/**
 * check-bundle-budgets.test.ts — the per-route First Load JS gate (#5414).
 *
 * Run: pnpm vitest run scripts/__tests__/check-bundle-budgets.test.ts
 *
 * Two halves:
 *   - the committed `.bundle-budgets.json`: the documents it cites exist, and no
 *     file-wide date can drift from the per-route notes (the gate was off from
 *     2026-07-21 to #5414 while the file still cited a deleted document and an
 *     `updatedAt` seven months older than its newest note);
 *   - the script itself, run as CI runs it (`node scripts/check-bundle-budgets.mjs`
 *     from apps/web) against a fake build in a temporary folder: exit codes,
 *     Windows and POSIX chunk paths, and the report CI uploads.
 *
 * The CI wiring of the job (needs, ci-success, cost tracker, notify) is checked
 * by infra/scripts/tests/ci-success-required-jobs.bats: a vitest file here would
 * not run on a PR that touches only ci.yml.
 *
 * Refs:
 *   - Issue: #5414 (gate back on), #629 (gate introduced)
 *   - Pattern: scripts/__tests__/check-pnpm-settings-location.test.ts
 */

import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { gzipSync } from 'node:zlib';

import { afterEach, beforeEach, describe, expect, it } from 'vitest';

const WEB_ROOT = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const REPO_ROOT = resolve(WEB_ROOT, '..', '..');
const SCRIPT = join(WEB_ROOT, 'scripts', 'check-bundle-budgets.mjs');

interface RouteBudget {
  gzippedBytes: number;
  note?: string;
}
interface BudgetsFile {
  description: string;
  tolerance: number;
  routes: Record<string, RouteBudget>;
  [key: string]: unknown;
}

const budgets = JSON.parse(
  readFileSync(join(WEB_ROOT, '.bundle-budgets.json'), 'utf8')
) as BudgetsFile;

describe('.bundle-budgets.json', () => {
  const text = readFileSync(join(WEB_ROOT, '.bundle-budgets.json'), 'utf8');
  const citedDocs = [...new Set(text.match(/docs\/[\w./-]+\.md/g) ?? [])];

  it('cites at least one document', () => {
    expect(citedDocs.length).toBeGreaterThan(0);
  });

  it.each(citedDocs)('cites %s, which exists from the repository root', doc => {
    expect(existsSync(join(REPO_ROOT, doc)), `${doc} does not exist`).toBe(true);
  });

  it('has no file-wide updatedAt: each note carries its own date', () => {
    expect(budgets).not.toHaveProperty('updatedAt');
  });

  it.each(Object.entries(budgets.routes))('%s has a dated note', (_route, entry) => {
    expect(entry.note ?? '').toMatch(/\b20\d\d-\d\d-\d\d\b/);
  });

  it.each(['/library/[gameId]', '/library/[gameId]/agent', '/knowledge-base/global'])(
    'budgets %s',
    route => {
      expect(budgets.routes).toHaveProperty([route]);
    }
  );

  // The document's table is what a reader takes for the budgeted routes: an entry
  // deleted from the JSON alone would leave the gate green on that route.
  it('budgets exactly the routes of the table in the document', () => {
    const doc = readFileSync(
      join(REPO_ROOT, 'docs/for-developers/frontend/bundle-size-budget.md'),
      'utf8'
    );
    const section = doc.split('## Budgeted routes')[1]?.split('\n## ')[0] ?? '';
    const tableRoutes = [...section.matchAll(/^\| `([^`]+)` \|/gm)].map(m => m[1]).sort();
    expect(tableRoutes.length).toBeGreaterThan(0);
    expect(Object.keys(budgets.routes).sort()).toEqual(tableRoutes);
  });

  it('keeps the 5% tolerance decided in #5414', () => {
    expect(budgets.tolerance).toBe(0.05);
  });
});

// ---------------------------------------------------------------------------
// The script, against a fake build.
// ---------------------------------------------------------------------------

/** Deterministic bytes that gzip to a stable, non-trivial size. */
function chunkBytes(seed: number, length: number): Buffer {
  const out = Buffer.alloc(length);
  let x = seed * 2654435761;
  for (let i = 0; i < length; i++) {
    x = (x * 1103515245 + 12345) >>> 0;
    out[i] = 97 + (x % 26);
  }
  return out;
}

interface FakeRoute {
  route: string;
  chunks: string[];
}

interface Run {
  status: number | null;
  stdout: string;
  stderr: string;
  report: {
    failingRoutes: number;
    warningRoutes: number;
    results: Array<Record<string, unknown>>;
  } | null;
}

describe('check-bundle-budgets.mjs', () => {
  let tmp: string;

  beforeEach(() => {
    tmp = mkdtempSync(join(tmpdir(), 'bundle-budgets-'));
    mkdirSync(join(tmp, '.next', 'static', 'chunks'), { recursive: true });
    mkdirSync(join(tmp, '.next', 'diagnostics'), { recursive: true });
  });

  afterEach(() => {
    rmSync(tmp, { recursive: true, force: true });
  });

  /** Writes a chunk and returns its gzipped size as the script measures it. */
  function chunk(name: string, seed: number, length = 4000): number {
    const bytes = chunkBytes(seed, length);
    writeFileSync(join(tmp, '.next', 'static', 'chunks', name), bytes);
    return gzipSync(bytes, { level: 9 }).length;
  }

  function build(
    routes: FakeRoute[],
    routeBudgets: Record<string, number>,
    tolerance = 0.05
  ): void {
    writeFileSync(
      join(tmp, '.next', 'diagnostics', 'route-bundle-stats.json'),
      JSON.stringify(
        routes.map(r => ({
          route: r.route,
          firstLoadUncompressedJsBytes: 0,
          firstLoadChunkPaths: r.chunks,
        }))
      )
    );
    const config = {
      description: 'test',
      tolerance,
      routes: Object.fromEntries(
        Object.entries(routeBudgets).map(([route, bytes]) => [
          route,
          { gzippedBytes: bytes, note: '2026-12-20 test' },
        ])
      ),
    };
    writeFileSync(join(tmp, '.bundle-budgets.json'), JSON.stringify(config));
  }

  function run(): Run {
    const result = spawnSync(process.execPath, [SCRIPT], { cwd: tmp, encoding: 'utf8' });
    const reportPath = join(tmp, '.next', 'diagnostics', 'bundle-budget-report.json');
    return {
      status: result.status,
      stdout: result.stdout,
      stderr: result.stderr,
      report: existsSync(reportPath) ? JSON.parse(readFileSync(reportPath, 'utf8')) : null,
    };
  }

  it('exits 0 when every route is within budget, and writes the report', () => {
    const size = chunk('a.js', 1);
    build([{ route: '/a', chunks: ['.next/static/chunks/a.js'] }], { '/a': size });

    const r = run();

    expect(r.status, r.stderr).toBe(0);
    expect(r.stdout).toContain('All 1 routes within budget');
    expect(r.report?.failingRoutes).toBe(0);
    expect(r.report?.results[0]).toMatchObject({
      route: '/a',
      measured: size,
      budget: size,
      exceeds: false,
    });
  });

  it('exits 0 with a warning between the budget and budget × (1 + tolerance)', () => {
    const size = chunk('a.js', 2);
    const budget = Math.ceil(size / 1.03); // measured ≈ +3%: over budget, under +5%
    build([{ route: '/a', chunks: ['.next/static/chunks/a.js'] }], { '/a': budget });

    const r = run();

    expect(r.status, r.stderr).toBe(0);
    expect(r.stdout).toContain('⚠️ /a');
    expect(r.report?.warningRoutes).toBe(1);
    expect(r.report?.failingRoutes).toBe(0);
  });

  it('exits 1 when a route exceeds budget × (1 + tolerance)', () => {
    const size = chunk('a.js', 3);
    const budget = Math.floor(size / 1.06); // measured ≈ +6%
    build([{ route: '/a', chunks: ['.next/static/chunks/a.js'] }], { '/a': budget });

    const r = run();

    expect(r.status).toBe(1);
    expect(r.stdout).toContain('❌ /a');
    expect(r.stderr).toContain('Bundle budget violation');
    expect(r.report?.failingRoutes).toBe(1);
  });

  it('exits 1 at one byte over the maximum, and 0 exactly at it', () => {
    const size = chunk('a.js', 4);
    // maxAllowed = floor(budget × 1.05). Find the smallest budget whose max is
    // the measured size, then step one below it.
    let budget = Math.floor(size / 1.05);
    while (Math.floor(budget * 1.05) < size) budget++;
    build([{ route: '/a', chunks: ['.next/static/chunks/a.js'] }], { '/a': budget });
    expect(run().status).toBe(0);

    build([{ route: '/a', chunks: ['.next/static/chunks/a.js'] }], { '/a': budget - 1 });
    expect(Math.floor((budget - 1) * 1.05)).toBeLessThan(size);
    expect(run().status).toBe(1);
  });

  it('exits 2 when a budgeted route is missing from the build (renamed or removed)', () => {
    const size = chunk('a.js', 5);
    build([{ route: '/a', chunks: ['.next/static/chunks/a.js'] }], { '/a': size, '/gone': 1000 });

    const r = run();

    expect(r.status).toBe(2);
    expect(r.stderr).toContain('/gone: not found');
  });

  it('exits 2 when the build output is absent', () => {
    writeFileSync(
      join(tmp, '.bundle-budgets.json'),
      JSON.stringify({ tolerance: 0.05, routes: { '/a': { gzippedBytes: 1 } } })
    );

    const r = run();

    expect(r.status).toBe(2);
    expect(r.stderr).toContain('route-bundle-stats.json');
  });

  // Bites on Linux only, where CI runs it: Windows reads `\` paths natively, so
  // dropping the normalisation still passes there. Checked in a node:24-bookworm
  // container (#5414): without it the script exits 2, «chunk missing on disk».
  it('measures Windows (\\) and POSIX (/) chunk paths the same way', () => {
    const a = chunk('a.js', 6);
    const b = chunk('b.js', 7);
    build(
      [
        { route: '/posix', chunks: ['.next/static/chunks/a.js', '.next/static/chunks/b.js'] },
        {
          route: '/windows',
          chunks: ['.next\\static\\chunks\\a.js', '.next\\static\\chunks\\b.js'],
        },
      ],
      { '/posix': a + b, '/windows': a + b }
    );

    const r = run();

    expect(r.status, r.stderr).toBe(0);
    const measured = Object.fromEntries((r.report?.results ?? []).map(x => [x.route, x.measured]));
    expect(measured).toEqual({ '/posix': a + b, '/windows': a + b });
  });
});
