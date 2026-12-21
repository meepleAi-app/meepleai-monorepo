# Bundle-size budget enforcement

> Introduced by #629 (Wave A closeout, 2026-04-29). Removed from CI on 2026-07-21
> (72862f7104, pre-prod) and back as a **required** job since #5414.
> CI gate: `frontend-bundle-size` job in `.github/workflows/ci.yml`.

The frontend has a per-route **First Load JS** budget gate. It fails when a
budgeted route exceeds its budget by more than the tolerance (**5%**). This page
explains what is measured, where the gate runs, how to measure on Linux, and
how to change a budget when a bigger bundle is justified.

## What is measured

Next.js 16 (Turbopack) writes `.next/diagnostics/route-bundle-stats.json` during
`pnpm build`. For each app-router route the file lists:

- `route` — route path (e.g. `/shared-games/[id]`);
- `firstLoadUncompressedJsBytes` — uncompressed JS the browser downloads on a
  first visit (framework + shared + page);
- `firstLoadChunkPaths` — the `.next/static/chunks/*.js` files of that First Load.

`apps/web/scripts/check-bundle-budgets.mjs` gzips each chunk (level 9), sums the
compressed bytes, and compares the sum to the budget in
`apps/web/.bundle-budgets.json`. Chunk paths with `\` (a Windows build) and with
`/` are read the same way.

## Source of truth

`apps/web/.bundle-budgets.json` is the **only** place where budgets live:

```json
{
  "description": "...",
  "tolerance": 0.05,
  "routes": {
    "/route/path": {
      "gzippedBytes": 123000,
      "note": "YYYY-MM-DD: measured 122345 on Linux, main-dev <commit> plus the PR of #<issue>; why"
    }
  }
}
```

- `tolerance`: fraction over budget that still passes (`0.05` = 5%).
- `gzippedBytes`: the budget. The gate fails when the measure exceeds
  `floor(gzippedBytes × (1 + tolerance))`.
- `note`: **dated**, with the measure, the commit and the reason. The commit is
  the `main-dev` commit the measured branch starts from, with the PR's issue: a
  commit of the branch itself disappears when the PR is squash-merged. There is no
  file-wide date: until #5414 an `updatedAt` stayed at 2026-05-17 while the notes
  moved on, and nobody could tell which one was true.

`apps/web/scripts/__tests__/check-bundle-budgets.test.ts` checks the file (the
documents it cites exist, every note has a date, the JSON budgets exactly the
routes of the table below)
and the script (exit codes, path separators, report).

## Budgeted routes

The table names the routes, not their sizes: the sizes are in the JSON, with
their dates.

| Route | Why it is budgeted |
|-------|--------------------|
| `/shared-games` | public catalog (Wave A.3b, #600) |
| `/shared-games/[id]` | public game detail (Wave A.4, #605) |
| `/discover` | the 7-row Discover hub (#1160) |
| `/library` | personal library |
| `/library/[gameId]` | the game hub of #5297 (tappa 2), the entry to every game page |
| `/library/[gameId]/agent` | the game chat, moved here from `/chat/[threadId]` by #5367 |
| `/knowledge-base/global` | the global KB viewer (#1482) |

## Where the gate runs

`frontend-bundle-size` is a **required** job of `ci.yml`:

- `ci.yml` runs on PRs to `main` and `main-staging`, and on manual dispatch. A
  PR to `main-dev` does not run it: the gate bites at the promotion
  `main-dev → main-staging`, where CI is read by test name
  ([release-promotion.md](../workflows/release-promotion.md)).
- It does not build: it downloads the `.next` that `build-frontend` packages
  (`pnpm build` with `NEXT_PUBLIC_API_BASE=http://localhost:8080`, Node from
  `.nvmrc`) and runs `pnpm bundle:check`. About a minute.
- `ci-success` reads it in its required loop, so a red blocks. The five places
  that wire a required job (its own `needs`, `ci-success.needs`, the loop and its
  `case`, `ci-cost-tracker.needs`, `notify-end.needs`) are checked by
  `infra/scripts/tests/ci-success-required-jobs.bats`.
- It uploads `.next/diagnostics/bundle-budget-report.json` as the
  `bundle-budget-report-<run number>` artifact (30 days): the `measured` field of
  each route is what to compare. The script writes the report whenever it can
  read the build and the budgets, even when a route or a chunk is missing; with
  no build, or no budgets file, it stops before, and the job log says why.

To try the gate on a branch: `gh workflow run ci.yml --ref <branch>`.

## Local check

```bash
cd apps/web
pnpm build           # writes .next/diagnostics/route-bundle-stats.json
pnpm bundle:check    # compares with .bundle-budgets.json
```

Glyphs: ✅ measure ≤ budget · ⚠️ over budget but within the tolerance (passes) ·
❌ over `budget × 1.05` (exit 1). Exit 2 is a configuration error: a budgeted
route missing from the build (renamed or removed), a chunk missing on disk, or
no build at all.

A Windows build measures within about a hundred bytes of the Linux one: fine for
a local check, **not** for the values in the file.

## Measuring on Linux (to set a budget)

Budgets are set from a Linux build made **the way `build-frontend` makes it**:
same committed files, the Node major of `.nvmrc` (the image tag is read from it,
as `build-frontend` reads its Node from it), only `NEXT_PUBLIC_API_BASE` defined.

⚠️ Do not measure with the web image (`apps/web/Dockerfile`, target `builder`).
It defines more `NEXT_PUBLIC_*` variables (for example
`NEXT_PUBLIC_ENABLE_PROGRESS_UI=false`). A `NEXT_PUBLIC_*` variable is inlined
only when it is defined at build time, and an inlined `false` lets the minifier
drop the code behind it, so that image measures a different bundle from the one
the gate checks.

From the repository root, in Git Bash or any POSIX shell with Docker:

```bash
git archive HEAD apps/web \
  | docker run --rm -i -e CI=true "node:$(git show HEAD:.nvmrc)-bookworm" bash -c '
      set -e; mkdir /src && tar -x -C /src && cd /src/apps/web
      corepack enable && corepack prepare pnpm@10 --activate >/dev/null
      pnpm install --frozen-lockfile >/dev/null
      NEXT_PUBLIC_API_BASE=http://localhost:8080 pnpm build >/dev/null
      pnpm bundle:check || true
      node -e "
        const z=require(\"zlib\"),f=require(\"fs\");
        for (const r of JSON.parse(f.readFileSync(\".next/diagnostics/route-bundle-stats.json\")))
          console.log(r.route, r.firstLoadChunkPaths.reduce((s,p)=>s+z.gzipSync(f.readFileSync(p.replace(/\\\\/g,\"/\")),{level:9}).length,0));
      " | sort -k2 -n -r'
```

After the `bundle:check` table, the output lists the gzipped First Load of
**every** route, in bytes, heaviest first: the budgeted ones are among them.
`git archive HEAD` takes the committed tree, as the CI checkout does: commit
first. The measure is then confirmed by the `bundle-budget-report-<run>` artifact
of a `gh workflow run ci.yml --ref <branch>`.

A budget is the Linux measure **rounded up to the next thousand** bytes, with the
5% tolerance on top: about 31-35 KB of headroom per route, roughly one large
dependency.

## When the gate fails

A ❌ means a route now ships more First Load JS than its budget allows. The
default answer is **investigate, do not raise the budget**:

1. Read the ❌ line: it names the route.
2. Look in the diff for new dependencies, new client components, or barrel
   re-exports pulled into a client boundary.
3. Inspect the bundle: `pnpm bundle:analyze` (`next analyze`, Turbopack; add
   `-o` to write the analysis to `.next/diagnostics/analyze` without starting
   the viewer). The webpack `@next/bundle-analyzer` was removed by #5414: under
   Turbopack it produced no report.
4. Fix the regression: `next/dynamic` or lazy imports, drop unused
   dependencies, move client logic behind a server boundary.

A budget goes up only when the growth is **intended** (a feature that needs it),
the diff is reviewed by someone other than the author, and the route's `note`
says date, measure, commit and reason.

## Changing a budget, or adding a route

1. Commit the change that moves the bundle.
2. Measure on Linux as above.
3. In `.bundle-budgets.json`, set `gzippedBytes` to the measure rounded up to
   the thousand, and rewrite the route's `note`: date, measure, commit, reason.
   A new route also goes into the table above: `check-bundle-budgets.test.ts`
   wants the table and the JSON to list the same routes. A route that must
   never lose its budget goes into the test's list of required routes too.
4. Confirm with `gh workflow run ci.yml --ref <branch>`: the job is green and the
   artifact shows the same `measured` values.

A route that disappears from the build gives exit 2 (configuration error), so a
rename cannot silently drop its budget. Deleting a route's entry from the JSON is
seen by the test, because the table still lists it.

## History

- #629 (2026-04-29): gate introduced, budgets from the measured baseline.
- 2026-07-21 (72862f7104): job removed from `ci.yml` before production; the file
  and `pnpm bundle:check` stayed, but nothing ran them.
- #5414 (2026-12): job back as required, budgets re-measured on Linux,
  `/library/[gameId]` added, `updatedAt` removed. Also removed: the global
  `__tests__/bundle-size.test.ts` and its `bundle-size-baseline.json` (skipped
  without a build, and capped at a flat 50 MB since 2026-07-12, so it checked
  nothing), and `build:analyze`, replaced by `bundle:analyze`.
