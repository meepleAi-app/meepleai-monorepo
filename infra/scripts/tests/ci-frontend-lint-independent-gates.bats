#!/usr/bin/env bats
# I gate di «Frontend - Lint» danno ciascuno il proprio verdetto — #5450.
#
# Senza un `if:`, uno step parte solo se tutti quelli prima sono riusciti. Il gate delle annotazioni
# @mockup (DS-17-1), rosso da #4048, faceva così saltare i sette gate che lo seguono nel job, e cinque
# di loro non girano in nessun altro workflow: finché restava rosso, non giravano da nessuna parte.
# Non era la prima volta: il commento di `lint:storybook-states` in ci.yml racconta un gap del
# 2026-07-16 «masked by the catan-palette lint failure in this same job».
#
# Ogni step con `run:` dopo «Setup Frontend» porta quindi `if: ${{ !cancelled() && …setup riuscito }}`.
# Questi test leggono ci.yml e lo chiedono anche a un gate aggiunto domani. La seconda metà fissa
# la soglia della copertura in un solo posto, lo script `mockup-annotations:gate`, che chiamano
# sia ci.yml sia dev-fast.yml (#5360).

setup() {
    ROOT="$BATS_TEST_DIRNAME/../../.."
    CI="$ROOT/.github/workflows/ci.yml"
    DF="$ROOT/.github/workflows/dev-fast.yml"
    PKG="$ROOT/apps/web/package.json"
}

# Le righe di un job di primo livello di un workflow, dalla sua intestazione alla successiva.
job_block() {
    awk -v j="$2" '
      $0 == "  " j ":"                       { p = 1; print; next }
      p && /^  [A-Za-z0-9_-]+:[[:space:]]*$/ { exit }
      p                                      { print }
    ' "$1"
}

# Uno step per riga: «nome<TAB>if<TAB>run», con `-` dove la chiave manca. Solo gli step dopo
# «Setup Frontend». Il nome è letto da `- name:`, le chiavi a 8 spazi dentro lo step.
steps_after_setup() {
    job_block "$CI" frontend-lint | awk '
      function flush() { if (name != "" && after) printf "%s\t%s\t%s\n", name, (cond == "" ? "-" : cond), (run == "" ? "-" : run) }
      /^      - name: / {
        flush()
        name = $0; sub(/^      - name: /, "", name); cond = ""; run = ""
        if (name == "Setup Frontend") { seen = 1; name = ""; after = 0; next }
        after = seen
        next
      }
      /^        if: /  { cond = $0; sub(/^        if: /, "", cond) }
      /^        run: / { run = $0; sub(/^        run: /, "", run) }
      END { flush() }
    '
}

@test "il parser vede gli step dopo il setup, fra cui i sette gate di #5450" {
    run steps_after_setup
    [ "$status" -eq 0 ]
    for g in 'Mockup annotation coverage gate (DS-17-1)' 'Storybook canonical-states coverage gate (DEC-A5 / #2342)' \
             'Designer signoff + fidelity gate (ADR-077 / #2997)' 'BGG ToS compliance gate (#2123)' \
             'SSR/PDF boundary gate (#4058)' 'Cover R2-strict fixme gate (#3498)' \
             'Cross-language constants drift (ADR-075)' 'BGG mockup + FE copy gate (#2151)'; do
        printf '%s\n' "${lines[@]}" | cut -f1 | grep -qxF "$g" || { echo "manca: $g"; false; }
    done
}

@test "Setup Frontend ha l'id che le condizioni leggono" {
    job_block "$CI" frontend-lint | grep -A1 -E '^      - name: Setup Frontend$' | grep -qx '        id: setup-frontend'
}

@test "ogni step con run: dopo il setup gira anche se un gate prima è rosso, e solo a setup riuscito" {
    bad=""
    while IFS= read -r line; do
        name=$(cut -f1 <<< "$line"); cond=$(cut -f2 <<< "$line"); runcmd=$(cut -f3 <<< "$line")
        [ "$runcmd" = "-" ] && continue
        case "$cond" in
            *'!cancelled()'*"steps.setup-frontend.outcome == 'success'"*) ;;
            *) bad="$bad"$'\n'"$name → if: $cond" ;;
        esac
    done < <(steps_after_setup)
    [ -z "$bad" ] || { echo "step senza la condizione:$bad"; false; }
}

@test "la soglia della copertura @mockup sta solo nello script mockup-annotations:gate" {
    grep -qF '"mockup-annotations:gate": "node scripts/mockup-annotations/audit-coverage.mjs --denominator mappable --threshold 80"' "$PKG"
    job_block "$CI" frontend-lint | grep -qx '        run: pnpm mockup-annotations:gate'
    run grep -n -- '--threshold' "$CI" "$DF"
    [ "$status" -eq 1 ]
}

@test "dev-fast esegue lo stesso gate sulle PR verso main-dev (#5360), nel job che parte anche coi soli mockup" {
    block=$(job_block "$DF" frontend-static)
    printf '%s\n' "$block" | grep -qx '        run: pnpm mockup-annotations:gate'
    printf '%s\n' "$block" | grep -E '^    if:' | grep -qF "needs.changes.outputs.mockups == 'true'"
}
