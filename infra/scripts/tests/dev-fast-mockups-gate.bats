#!/usr/bin/env bats
# Il gate BGG su una PR che tocca solo i mockup — #5394.
#
# `lint:bgg-mockups:gate` scandisce anche admin-mockups/design_files e gira in `frontend-static` di
# dev-fast.yml. Perché una PR che tocca solo i mockup lo veda servono quattro cose nello stesso
# file, e nessuna tiene insieme le altre:
#   - il percorso nei `paths` del trigger, altrimenti il workflow non parte nemmeno;
#   - un filtro di `changes` che lo riconosca;
#   - `frontend-static` che parta su quel filtro;
#   - l'aggregatore «Frontend Fast» che ne legga l'esito: prima usciva 0 su ogni PR senza cambi del
#     front-end, qualunque fosse l'esito dei job a monte.
# Se ne manca una, la crescita la trova la prima PR front-end successiva, che non c'entra: con il
# tetto alla misura esatta basta un colpo. Questi test leggono dev-fast.yml, ed eseguono lo script
# dell'aggregatore così com'è scritto, con gli esiti dei job a monte al posto delle espressioni.

setup() {
    ROOT="$BATS_TEST_DIRNAME/../../.."
    DF="$ROOT/.github/workflows/dev-fast.yml"
}

# Le righe di un job di primo livello, dalla sua intestazione alla successiva.
job_block() {
    awk -v j="$1" '
      $0 == "  " j ":"                 { p = 1; print; next }
      p && /^  [A-Za-z0-9_-]+:[[:space:]]*$/ { exit }
      p                                { print }
    ' "$DF"
}

# I `paths` del trigger `pull_request`, uno per riga, senza virgolette.
trigger_paths() {
    awk '
      /^  pull_request:/               { t = 1; next }
      t && /^    paths:/               { p = 1; next }
      p && /^      - /                 { s = $0; sub(/^      - /, "", s); gsub(/\047/, "", s); print s; next }
      p && /^  [A-Za-z_]+:/            { exit }
    ' "$DF"
}

# Le voci di un filtro di `dorny/paths-filter` nel job `changes`, una per riga.
filter_paths() {
    job_block changes | awk -v f="$1" '
      $0 == "            " f ":"       { p = 1; next }
      p && /^            [a-z-]+:/     { exit }
      p && /^              - /         { s = $0; sub(/^              - /, "", s); gsub(/\047/, "", s); print s }
    '
}

# Lo script del passo «Verify upstream results» di `frontend-fast`, con le espressioni di GitHub
# sostituite da variabili che il test imposta.
aggregator_script() {
    job_block frontend-fast | awk '
      /- name: Verify upstream results/ { s = 1; next }
      s && /^        run: \|/          { r = 1; next }
      r && /^          /               { sub(/^          /, ""); print; next }
      r && /^[[:space:]]*$/            { print ""; next }
      r                                { exit }
    ' | sed \
        -e 's/\${{ needs\.changes\.result }}/$T_CHANGES/' \
        -e 's/\${{ needs\.frontend-static\.result }}/$T_STATIC/' \
        -e 's/\${{ needs\.frontend-tests\.result }}/$T_TESTS/' \
        -e 's/\${{ needs\.changes\.outputs\.frontend }}/$T_FRONTEND/' \
        -e 's/\${{ needs\.changes\.outputs\.mockups }}/$T_MOCKUPS/' \
        -e 's/\${{ github\.event_name }}/$T_EVENT/'
}

# Esegue lo script come lo esegue GitHub (bash -eo pipefail), con un `gh` che fallisce: il
# rapporto degli shard è informativo e il verdetto non deve dipenderne.
run_aggregator() {
    local static=$1 tests=$2 frontend=$3 mockups=$4 event=${5:-pull_request} changes=${6:-success}
    mkdir -p "$BATS_TEST_TMPDIR/bin"
    printf '#!/usr/bin/env bash\nexit 1\n' > "$BATS_TEST_TMPDIR/bin/gh"
    chmod +x "$BATS_TEST_TMPDIR/bin/gh"
    aggregator_script > "$BATS_TEST_TMPDIR/aggregator.sh"
    run env T_CHANGES="$changes" T_STATIC="$static" T_TESTS="$tests" T_FRONTEND="$frontend" T_MOCKUPS="$mockups" \
        T_EVENT="$event" BUDGET_MINUTES=15 PATH="$BATS_TEST_TMPDIR/bin:$PATH" \
        bash -eo pipefail "$BATS_TEST_TMPDIR/aggregator.sh"
}

@test "il workflow parte su una PR che tocca solo i mockup" {
    run trigger_paths
    [ "$status" -eq 0 ]
    # Un'ancora che c'è da sempre: se il parser non la vede, è il parser a sbagliare.
    printf '%s\n' "${lines[@]}" | grep -qx 'apps/web/\*\*'
    printf '%s\n' "${lines[@]}" | grep -qx 'admin-mockups/\*\*'
}

@test "changes espone il filtro mockups, e frontend-static parte su di lui" {
    run filter_paths mockups
    [ "$status" -eq 0 ]
    printf '%s\n' "${lines[@]}" | grep -qx 'admin-mockups/\*\*'
    job_block changes | grep -qF 'mockups: ${{ steps.filter.outputs.mockups }}'
    job_block frontend-static | grep -E '^    if:' | grep -qF "needs.changes.outputs.mockups == 'true'"
}

@test "il filtro frontend non comprende i mockup: una PR di soli mockup non sveglia gli shard" {
    run filter_paths frontend
    [ "$status" -eq 0 ]
    printf '%s\n' "${lines[@]}" | grep -qx 'apps/web/\*\*'
    run grep -qx 'admin-mockups/\*\*' <<< "$(filter_paths frontend)"
    [ "$status" -eq 1 ]
}

@test "frontend-static esegue il gate BGG col tetto dello script" {
    job_block frontend-static | grep -qE '^        run: pnpm lint:bgg-mockups:gate$'
}

@test "lo script dell'aggregatore si estrae intero, senza espressioni rimaste" {
    run aggregator_script
    [ "$status" -eq 0 ]
    [[ "$output" == *'STATIC="$T_STATIC"'* ]]
    [[ "$output" == *'echo "All frontend checks passed."'* ]]
    [[ "$output" != *'${{'* ]]
}

@test "aggregatore: PR di soli mockup con frontend-static rosso → rosso" {
    run_aggregator failure skipped false true
    [ "$status" -eq 1 ]
    [[ "$output" == *"frontend-static did not succeed (result=failure)"* ]]
}

@test "aggregatore: PR di soli mockup con frontend-static verde → verde, shard saltati" {
    run_aggregator success skipped false true
    [ "$status" -eq 0 ]
}

@test "aggregatore: PR senza front-end né mockup → verde, a monte tutto saltato" {
    run_aggregator skipped skipped false false
    [ "$status" -eq 0 ]
}

@test "aggregatore: PR del front-end con frontend-static rosso → rosso" {
    run_aggregator failure success true false
    [ "$status" -eq 1 ]
}

# #5451: se `changes` fallisce i suoi output sono vuoti, cioè «nessun cambio del front-end», e i job a
# monte risultano saltati. Prima l'aggregatore usciva 0 proprio su quel ramo, senza che niente fosse girato.
@test "aggregatore: changes fallito → rosso, anche se a monte risulta tutto saltato" {
    run_aggregator skipped skipped '' '' pull_request failure
    [ "$status" -eq 1 ]
    [[ "$output" == *"changes did not succeed (result=failure)"* ]]
}

@test "aggregatore: changes annullato → rosso, con il messaggio di changes" {
    run_aggregator skipped skipped '' '' pull_request cancelled
    [ "$status" -eq 1 ]
    [[ "$output" == *"changes did not succeed (result=cancelled)"* ]]
}

@test "aggregatore: PR del front-end tutta verde → verde, anche se il rapporto degli shard manca" {
    run_aggregator success success true false
    [ "$status" -eq 0 ]
    [[ "$output" == *"All frontend checks passed."* ]]
}
