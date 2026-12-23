#!/usr/bin/env bats
# #5476 D5: the key of the pseudonyms in the LLM logs is a secret, Gdpr__LogPseudonymization__Salt in gdpr.secret.
#
# Run with: bats infra/scripts/tests/gdpr-secret-template.bats
#
# `make secrets-setup` (secrets/setup-secrets.ps1) copies each *.secret.example to *.secret VERBATIM, so whatever the
# template holds becomes the value. A textual placeholder long enough would pass the startup check of the API and become
# the key of every pseudonym on a server. The value stays EMPTY: in Development, Testing and CI the API then uses its
# development key, and on a server it refuses to start until the owner writes one: an empty value, one shorter than
# 32 characters and the two keys written in the code are refused, anything else passes.
#
# The key is in the `__` form: a bash identifier (validate.sh sources the template, secrets-sops.sh check accepts it),
# and .NET reads it as the section Gdpr:LogPseudonymization:Salt. compose gives it to the api container through
# env_file; SecretLoader would not do, because it registers the key with a literal `__`.

setup() {
    REPO_ROOT="$BATS_TEST_DIRNAME/../../.."
    TEMPLATE="$REPO_ROOT/infra/secrets/gdpr.secret.example"
}

# Prints the block of the `api` service of a compose file: from `  api:` to the next service or top-level key.
# A list line elsewhere (cloudflared, orchestration-service and grafana also have env_file) does not deliver the key
# to the api.
api_block() {
    awk '/^  api:[[:space:]]*$/ { inside = 1; next }
         inside && /^(  )?[A-Za-z0-9_.-]+:/ { exit }
         inside { print }' "$1"
}

@test "il template di gdpr esiste (è la sola fonte di gdpr.secret)" {
    [ -f "$TEMPLATE" ]
}

@test "Gdpr__LogPseudonymization__Salt è dichiarata una volta, nella forma con __" {
    run grep -cE '^Gdpr__LogPseudonymization__Salt=' "$TEMPLATE"
    [ "$status" -eq 0 ]
    [ "$output" = "1" ]
}

@test "il valore è VUOTO: un placeholder diventerebbe la chiave degli pseudonimi" {
    line=$(grep -E '^Gdpr__LogPseudonymization__Salt=' "$TEMPLATE" | head -1)
    # Senza la riga il valore risulterebbe vuoto per niente.
    [ -n "$line" ]
    [ -z "${line#*=}" ]
}

@test "il template non ha altre assegnazioni" {
    # Una seconda chiave non arriverebbe a nessuna opzione: env_file la consegna, ma nessun codice la legge.
    run grep -cE '^[A-Za-z_][A-Za-z0-9_]*=' "$TEMPLATE"
    [ "$output" = "1" ]
}

@test "api_block legge il blocco dell'api e si ferma al servizio dopo" {
    # Controllo dell'aiuto stesso. Se non si fermasse al servizio dopo, i test sotto conterebbero anche le righe di
    # cloudflared, orchestration-service o grafana, e passerebbero per il motivo sbagliato.
    run api_block "$REPO_ROOT/infra/compose.staging.yml"
    [ "$status" -eq 0 ]
    echo "$output" | grep -qE '^\s+ASPNETCORE_ENVIRONMENT: Staging\s*$'
    # `! cmd` non fa fallire un test bats: si conta.
    [ "$(echo "$output" | grep -cE '^  [A-Za-z0-9_.-]+:')" = "0" ]
}

@test "compose.staging.yml passa gdpr.secret all'api" {
    api_block "$REPO_ROOT/infra/compose.staging.yml" | grep -qE '^\s+- \./secrets/gdpr\.secret\s*$'
}

@test "compose.prod.yml passa secrets/prod/gdpr.secret all'api" {
    api_block "$REPO_ROOT/infra/compose.prod.yml" | grep -qE '^\s+- \./secrets/prod/gdpr\.secret\s*$'
}

@test "compose.integration.yml passa gdpr.secret all'api (Integration non è esente)" {
    api_block "$REPO_ROOT/infra/compose.integration.yml" | grep -qE '^\s+- \./secrets/gdpr\.secret\s*$'
}

@test "il .secret reale non è tracciato da git" {
    cd "$REPO_ROOT"
    run git check-ignore -q infra/secrets/gdpr.secret
    [ "$status" -eq 0 ]
    run git check-ignore -q infra/secrets/prod/gdpr.secret
    [ "$status" -eq 0 ]
}
