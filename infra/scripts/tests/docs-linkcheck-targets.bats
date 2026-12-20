#!/usr/bin/env bats
# Quali documenti controlla Lychee — #5412.
#
# Il job di docs-linkcheck.yml guardava solo i documenti che la PR aggiunge o modifica, e partiva
# solo se la PR toccava docs/. Una PR che cancella un file non tocca i documenti che lo linkano:
# il link rotto restava lì finché una PR estranea modificava quel documento e ne ereditava il
# rosso (#5364). Lo script infra/scripts/docs-linkcheck-targets.sh passa alla scansione completa
# quando la PR cancella o rinomina un file qualsiasi; il workflow parte su ogni PR.
#
# Un errore nello script farebbe saltare il controllo in silenzio (zero file, passo «Skip»): questi
# test lo eseguono su un repository finto, caso per caso, e controllano che il workflow lo chiami.

setup() {
    ROOT="$(cd "$BATS_TEST_DIRNAME/../../.." && pwd)"
    SCRIPT="$ROOT/infra/scripts/docs-linkcheck-targets.sh"
    WF="$ROOT/.github/workflows/docs-linkcheck.yml"
    REPO="$BATS_TEST_TMPDIR/repo"
    mkdir -p "$REPO"
    cd "$REPO"
    git init -q -b main
    git config user.email t@example.invalid
    git config user.name t
    git config commit.gpgsign false
    mkdir -p docs/sub .docs-archive docs/superpowers/specs/archive src
    echo a > docs/a.md
    echo b > docs/sub/b.md
    echo c > CLAUDE.md
    echo x > src/x.cs
    echo old > .docs-archive/old.md
    echo z > docs/superpowers/specs/archive/z.md
    echo n > docs/notes.txt
    git add -A && git commit -q -m base
    BASE=$(git rev-parse HEAD)
    git checkout -q -b pr
}

# Esegue lo script come il passo del workflow su una PR: BASE_SHA = punta della base.
targets() {
    run env EVENT_NAME=pull_request FULL_SCAN=false BASE_SHA="$1" HEAD_SHA="$(git rev-parse HEAD)" bash "$SCRIPT"
}

full_list() { printf '%s\n' CLAUDE.md docs/a.md docs/sub/b.md; }

@test "una PR che modifica un documento controlla solo quello" {
    echo more >> docs/a.md && git commit -qam mod
    targets "$BASE"
    [ "$status" -eq 0 ]
    [ "${lines[-1]}" = "count=1" ]
    [ "$(cat .lychee-targets.txt)" = "docs/a.md" ]
}

@test "una PR che cancella un file, anche non di docs/, fa la scansione completa" {
    git rm -q src/x.cs && git commit -qm del
    targets "$BASE"
    [ "$status" -eq 0 ]
    [ "${lines[-1]}" = "count=3" ]
    [ "$(sort .lychee-targets.txt)" = "$(full_list)" ]
}

@test "una PR che rinomina un documento fa la scansione completa" {
    git mv docs/sub/b.md docs/sub/c.md && git commit -qm ren
    targets "$BASE"
    [ "$status" -eq 0 ]
    [ "${lines[-1]}" = "count=3" ]
    grep -qx 'docs/sub/c.md' .lychee-targets.txt
    run grep -qx 'docs/sub/b.md' .lychee-targets.txt
    [ "$status" -eq 1 ]
}

@test "una PR che non tocca documenti e non cancella nulla controlla zero file" {
    echo y > src/y.cs && git add src/y.cs && git commit -qm add
    targets "$BASE"
    [ "$status" -eq 0 ]
    [ "${lines[-1]}" = "count=0" ]
}

@test "un file aggiunto alla base dopo il punto di diramazione non sembra cancellato dalla PR" {
    echo more >> docs/a.md && git commit -qam mod
    git checkout -q main
    echo late > src/late.cs && git add src/late.cs && git commit -qm late
    late_base=$(git rev-parse HEAD)
    git checkout -q pr
    targets "$late_base"
    [ "$status" -eq 0 ]
    [ "${lines[-1]}" = "count=1" ]
}

@test "le cartelle di archivio restano escluse anche nella scansione completa" {
    run env EVENT_NAME=workflow_dispatch FULL_SCAN=false bash "$SCRIPT"
    [ "$status" -eq 0 ]
    [ "${lines[-1]}" = "count=3" ]
    run grep -q 'archive' .lychee-targets.txt
    [ "$status" -eq 1 ]
}

@test "full_scan=true fa la scansione completa anche su una PR" {
    run env EVENT_NAME=pull_request FULL_SCAN=true bash "$SCRIPT"
    [ "$status" -eq 0 ]
    [ "${lines[-1]}" = "count=3" ]
}

@test "un diff che non si può calcolare fa fallire lo script, non lo fa saltare" {
    run env EVENT_NAME=pull_request FULL_SCAN=false BASE_SHA=0000000000000000000000000000000000000000 HEAD_SHA="$(git rev-parse HEAD)" bash "$SCRIPT"
    [ "$status" -ne 0 ]
    [[ "$output" != *"count=0"* ]]
}

@test "il workflow parte su ogni PR e sceglie i file con questo script" {
    # Il trigger pull_request non ha più il filtro paths: una PR che cancella un file fuori da
    # docs/ deve far partire il job. Né paths né paths-ignore.
    # Un `! comando` che non è l'ultima riga di un test bats non lo fa fallire (set -e ignora i
    # comandi negati): qui si usa `run` e si legge lo stato, 1 = nessuna corrispondenza.
    trigger=$(awk '/^on:/ { p = 1; next } p && /^[a-z]/ { exit } p' "$WF")
    printf '%s\n' "$trigger" | grep -q '^  pull_request:'
    run grep -E 'paths(-ignore)?:' <<< "$trigger"
    [ "$status" -eq 1 ]
    grep -q 'bash infra/scripts/docs-linkcheck-targets.sh >> "\$GITHUB_OUTPUT"' "$WF"
    grep -q 'cat .lychee-targets.txt' "$WF"
}
