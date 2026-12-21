#!/usr/bin/env bats
# I job richiesti di ci.yml e il loro cablaggio — #5414, #5413.
#
# Un job di ci.yml blocca il merge solo se `ci-success` lo legge, e per leggerlo servono tre righe
# in tre posti diversi dello stesso job: il nome nei suoi `needs`, il nome nel ciclo `for job in`, e
# un ramo `case` che legge `needs.<nome>.result`. Niente le tiene insieme tranne chi scrive. Se ne
# manca una, nessun job cambia colore:
#   - senza la voce nei `needs`, `needs.<nome>.result` è vuoto: il ciclo lo legge come «non
#     fallito» e il job, rosso o no, non blocca niente;
#   - senza il ramo `case`, `result` resta quello del giro precedente del ciclo;
#   - senza la voce nel ciclo, il ramo non gira mai.
# Il job di stima dei costi e quello di notifica ripetono l'elenco dei `needs`: un job che manca lì
# non compare nel costo, e un suo rosso non manda la notifica.
#
# È successo davvero: il gate del bundle (#629) stava in cinque punti, li ha tolti tutti 72862f7104
# (2026-07-21), e la sua issue di ripristino ne contava tre (#5414, critica al piano). Questi test
# leggono ci.yml e controllano le regole su OGNI job richiesto, poi la forma dei due job che #5413 e
# #5414 aggiungono. Costano secondi e girano col filtro `infra` di dev-fast.yml, che comprende
# ci.yml.

setup() {
    ROOT="$BATS_TEST_DIRNAME/../../.."
    CI="$ROOT/.github/workflows/ci.yml"
}

# Le righe di un job di primo livello, dalla sua intestazione alla successiva.
job_block() {
    awk -v j="$1" '
      $0 == "  " j ":"                 { p = 1; print; next }
      p && /^  [A-Za-z0-9_-]+:[[:space:]]*$/ { exit }
      p                                { print }
    ' "$CI"
}

# I `needs` di un job, uno per riga. Solo la forma in linea `needs: [a, b]` o `needs: a`.
needs_of() {
    job_block "$1" | awk '
      /^    needs:/ {
        s = $0; sub(/^    needs:[[:space:]]*/, "", s); gsub(/[][]/, "", s); gsub(/,/, " ", s)
        n = split(s, a, /[[:space:]]+/)
        for (i = 1; i <= n; i++) if (a[i] != "") print a[i]
        exit
      }'
}

# I nomi del ciclo dei richiesti di ci-success (`for job in …; do`), uno per riga.
required_loop() {
    job_block ci-success | awk '
      /for job in / {
        s = $0; sub(/.*for job in /, "", s); sub(/;.*/, "", s)
        n = split(s, a, /[[:space:]]+/)
        for (i = 1; i <= n; i++) if (a[i] != "") print a[i]
        exit
      }'
}

# "ramo<TAB>job letto" per ogni ramo `case` del ciclo dei richiesti.
required_cases() {
    job_block ci-success | awk '
      /for job in /           { p = 1; next }
      p && /^[[:space:]]*esac/ { exit }
      p && /\) result=/ {
        b = $0; sub(/^[[:space:]]*/, "", b); sub(/\).*/, "", b)
        r = $0; sub(/.*needs\./, "", r); sub(/\.result.*/, "", r)
        print b "\t" r
      }'
}

defined_jobs() { awk '/^jobs:/ { p = 1; next } p && /^  [A-Za-z0-9_-]+:[[:space:]]*$/ { s = $1; sub(/:$/, "", s); print s }' "$CI"; }

@test "il ciclo dei richiesti di ci-success non è vuoto, e il parser lo legge" {
    run required_loop
    [ "$status" -eq 0 ]
    [ "${#lines[@]}" -ge 5 ]
    # Un'ancora che deve esserci da sempre: se il parser non la vede, è il parser a sbagliare.
    printf '%s\n' "${lines[@]}" | grep -qx 'frontend-lint'
}

@test "ogni job del ciclo dei richiesti è nei needs di ci-success" {
    needs=$(needs_of ci-success)
    missing=""
    for j in $(required_loop); do
        printf '%s\n' "$needs" | grep -qx "$j" || missing="$missing $j"
    done
    [ -z "$missing" ] || { echo "nel ciclo ma non nei needs (il loro result è vuoto, quindi mai rosso):$missing"; false; }
}

@test "ogni job del ciclo dei richiesti ha un solo ramo case, che legge il proprio result" {
    cases=$(required_cases)
    bad=""
    for j in $(required_loop); do
        count=$(printf '%s\n' "$cases" | awk -F'\t' -v j="$j" '$1 == j' | wc -l)
        reads=$(printf '%s\n' "$cases" | awk -F'\t' -v j="$j" '$1 == j { print $2 }')
        if [ "$count" -ne 1 ] || [ "$reads" != "$j" ]; then
            bad="$bad $j(rami=$count,legge=${reads:-niente})"
        fi
    done
    [ -z "$bad" ] || { echo "rami case sbagliati:$bad"; false; }
}

@test "nessun ramo case del ciclo dei richiesti è orfano" {
    loop=$(required_loop)
    orphans=""
    while IFS=$'\t' read -r branch _; do
        [ -n "$branch" ] || continue
        printf '%s\n' "$loop" | grep -qx "$branch" || orphans="$orphans $branch"
    done <<< "$(required_cases)"
    [ -z "$orphans" ] || { echo "rami case senza voce nel ciclo:$orphans"; false; }
}

@test "ogni job letto da ci-success esiste, ed è nei needs di ci-cost-tracker e di notify-end" {
    jobs=$(defined_jobs)
    cost=$(needs_of ci-cost-tracker)
    notify=$(needs_of notify-end)
    bad=""
    for j in $(needs_of ci-success); do
        printf '%s\n' "$jobs"   | grep -qx "$j" || bad="$bad $j(non-definito)"
        printf '%s\n' "$cost"   | grep -qx "$j" || bad="$bad $j(manca-in-ci-cost-tracker)"
        printf '%s\n' "$notify" | grep -qx "$j" || bad="$bad $j(manca-in-notify-end)"
    done
    [ -z "$bad" ] || { echo "$bad"; false; }
}

@test "il gate del bundle (#5414) e la spazzata di Storybook (#5413) sono richiesti" {
    loop=$(required_loop)
    for j in frontend-bundle-size storybook-smoke; do
        printf '%s\n' "$loop" | grep -qx "$j" || { echo "$j non è nel ciclo dei richiesti"; false; }
    done
}

@test "frontend-bundle-size: misura la build di build-frontend, col Node di .nvmrc, e carica il report" {
    block=$(job_block frontend-bundle-size)
    [ -n "$block" ]
    needs=$(needs_of frontend-bundle-size)
    printf '%s\n' "$needs" | grep -qx 'build-frontend'
    printf '%s\n' "$needs" | grep -qx 'changes'
    printf '%s\n' "$block" | grep -q 'name: frontend-build-\${{ github.run_id }}'
    printf '%s\n' "$block" | grep -q 'run: pnpm bundle:check'
    printf '%s\n' "$block" | grep -q 'name: bundle-budget-report-'
    printf '%s\n' "$block" | grep -q 'path: apps/web/.next/diagnostics/bundle-budget-report.json'
    # Node viene da .nvmrc (#4430): la versione del job prima di 72862f7104 era fissata a 20.
    # `run` e non `! comando`: una negazione che non è l'ultima riga non fa fallire il test.
    run grep -q 'node-version:' <<< "$block"
    [ "$status" -eq 1 ]
}

@test "storybook-smoke: esegue la diagnostica e la spazzata con la config di Storybook" {
    block=$(job_block storybook-smoke)
    [ -n "$block" ]
    printf '%s\n' "$block" | grep -q 'uses: ./.github/actions/setup-playwright'
    line=$(printf '%s\n' "$block" | grep -E 'playwright test --config playwright\.storybook\.config\.ts')
    [ -n "$line" ]
    printf '%s\n' "$line" | grep -q 'e2e/storybook/diagnostic.snapshot.spec.ts'
    printf '%s\n' "$line" | grep -q 'e2e/storybook/all-stories.render.spec.ts'
    run grep -q 'node-version:' <<< "$block"
    [ "$status" -eq 1 ]
}

# Lo script del passo «Check Status» di ci-success. Ogni `${{ needs.<job>.result }}` diventa
# l'esito passato come `job=esito`, e quelli non passati valgono `skipped`, cioè ciò che produce un
# filtro di percorso che esclude un'area.
check_status_script() {
    local script kv j r
    script=$(job_block ci-success | awk '
      /- name: Check Status/   { s = 1; next }
      s && /^        run: \|/  { r = 1; next }
      r && /^          /       { sub(/^          /, ""); print; next }
      r && /^[[:space:]]*$/    { print ""; next }
      r                        { exit }
    ')
    for kv in "$@"; do
        j=${kv%%=*}; r=${kv#*=}
        script=$(printf '%s\n' "$script" | sed "s/\${{ needs\.$j\.result }}/$r/g")
    done
    printf '%s\n' "$script" | sed -E 's/\$\{\{ needs\.[A-Za-z0-9_-]+\.result \}\}/skipped/g'
}

run_check_status() {
    check_status_script "$@" > "$BATS_TEST_TMPDIR/check-status.sh"
    run bash -eo pipefail "$BATS_TEST_TMPDIR/check-status.sh"
}

@test "lo script di Check Status si estrae intero, senza espressioni rimaste" {
    run check_status_script changes=success
    [ "$status" -eq 0 ]
    [[ "$output" == *'echo "✅ CI Passed"'* ]]
    [[ "$output" != *'${{'* ]]
}

# #5451: ogni job a valle dipende da `changes` e ha un `if:` sui suoi output. Se `changes` fallisce
# risultano tutti `skipped`, che i cicli accettano: prima CI Success era verde senza che nessun gate
# fosse girato.
@test "ci-success: changes fallito → rosso, anche se tutto il resto risulta saltato" {
    needs_of ci-success | grep -qx changes
    run_check_status changes=failure
    [ "$status" -eq 1 ]
    [[ "$output" == *"changes=failure"* ]]
}

@test "ci-success: changes annullato → rosso" {
    run_check_status changes=cancelled
    [ "$status" -eq 1 ]
}

@test "ci-success: changes verde e tutto il resto saltato dai filtri → verde" {
    run_check_status changes=success
    [ "$status" -eq 0 ]
    [[ "$output" == *"CI Passed"* ]]
}

@test "ci-success: changes verde e un richiesto rosso → rosso (lo script letto è quello vero)" {
    run_check_status changes=success frontend-lint=failure
    [ "$status" -eq 1 ]
    [[ "$output" == *"frontend-lint=failure"* ]]
}
