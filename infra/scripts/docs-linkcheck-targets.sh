#!/usr/bin/env bash
# docs-linkcheck-targets.sh — which Markdown files the Lychee job of
# .github/workflows/docs-linkcheck.yml checks (#5412).
#
# Writes .lychee-targets.txt (one path per line) in the current directory, logs
# the mode on stderr, and prints `count=<n>` on stdout for $GITHUB_OUTPUT.
#
# Modes:
#   - full scan: every tracked docs/**/*.md and CLAUDE.md. On workflow_dispatch,
#     with FULL_SCAN=true, and on a PR that DELETES or RENAMES any file;
#   - PR diff: the docs the PR adds or modifies.
#
# Why a deletion forces a full scan: a link breaks when its target goes away,
# and the link lives in a document the PR does not touch. Checking only the
# changed documents let such links sit in docs/ for months, until an unrelated
# PR edited the document and inherited the red (#5364, run 49202186169).
#
# Env: EVENT_NAME, FULL_SCAN, BASE_SHA, HEAD_SHA (the last two on pull_request).
# The diffs are three-dot (from the merge base): a two-dot diff against the
# base tip would also list what landed on the base after the branch point —
# a file added there looks deleted by the PR.
set -euo pipefail

out=.lychee-targets.txt

# `:(glob)` makes `**/` match zero directories too. Without it git's pathspec
# needs a `/` after `docs/`, and docs/README.md and docs/MIGRATION-PLAN.md were
# never checked, not even by a full scan.
all_docs() { git ls-files ':(glob)docs/**/*.md' 'CLAUDE.md'; }

if [[ "${FULL_SCAN:-false}" == "true" || "${EVENT_NAME:-}" == "workflow_dispatch" ]]; then
  echo "Mode: full scan (requested)" >&2
  all_docs > "$out"
else
  : "${BASE_SHA:?BASE_SHA is required on pull_request}"
  : "${HEAD_SHA:?HEAD_SHA is required on pull_request}"
  # No `|| true`: if the diff cannot run, the job must go red, not skip.
  gone=$(git diff --name-only -M --diff-filter=DR "$BASE_SHA...$HEAD_SHA")
  if [[ -n "$gone" ]]; then
    echo "Mode: full scan — the PR deletes or renames:" >&2
    printf '  %s\n' "$gone" >&2
    all_docs > "$out"
  else
    echo "Mode: PR-diff scan (base=$BASE_SHA head=$HEAD_SHA)" >&2
    git diff --name-only --diff-filter=AM "$BASE_SHA...$HEAD_SHA" -- ':(glob)docs/**/*.md' 'CLAUDE.md' > "$out"
  fi
fi

# Archive trees are dead by definition (#1014 retired the wider exclusions).
grep -vE '^\.docs-archive/|^docs/superpowers/.*archive/' "$out" > "$out.filtered" || true
mv "$out.filtered" "$out"

echo "count=$(wc -l < "$out" | tr -d ' ')"
