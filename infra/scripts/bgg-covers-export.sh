#!/usr/bin/env bash
# #5452 — aggiunge al pacchetto locale delle copertine BGG quelle già ri-ospitate nello stack locale
# che il manifest non ha ancora. Spec: docs/for-developers/specs/2026-12-20-bgg-cover-package-seed.md
#
# Non contatta BGG. Il download da BGG resta il comando admin esistente
# (POST /api/v1/admin/shared-games/{id}/bgg-cover): questo script copia nel pacchetto ciò che quel
# comando ha già messo in MinIO, e scrive la riga del manifest con dimensione e sha256.
#
# Il pacchetto sta FUORI dal repository e non va mai in git, in un contesto di build o in un'immagine
# pubblicata (ADR-059 §7.3).
#
# Uso: cd infra && make bgg-covers-export   (BGG_COVERS_DIR per un pacchetto non accanto al checkout)
set -euo pipefail

cd "$(dirname "$0")/.."

PKG="${BGG_COVERS_DIR:-../../meepleai-bgg-covers-package}"
MANIFEST="$PKG/manifest.csv"
PG_CONTAINER="${PG_CONTAINER:-meepleai-postgres}"

if [[ ! -f "$MANIFEST" ]]; then
  echo "bgg-covers-export: manifest assente: $MANIFEST (imposta BGG_COVERS_DIR)" >&2
  exit 1
fi

# Le credenziali MinIO di sviluppo sono quelle che usa l'API in compose.dev.yml. Si leggono solo
# queste quattro chiavi: il file non va eseguito.
env_value() {
  grep -E "^$1=" env/api.env.dev | head -1 | cut -d= -f2- | tr -d '\r'
}
S3_ACCESS_KEY="$(env_value S3_ACCESS_KEY)"
S3_SECRET_KEY="$(env_value S3_SECRET_KEY)"
S3_BUCKET_NAME="$(env_value S3_BUCKET_NAME)"
S3_REGION="$(env_value S3_REGION)"
S3_HOST_ENDPOINT="${S3_HOST_ENDPOINT:-http://127.0.0.1:9000}"

# Il manifest scritto il 2026-11-05 ha righe CRLF: le righe nuove seguono la stessa convenzione.
if grep -q $'\r' "$MANIFEST"; then EOL=$'\r\n'; else EOL=$'\n'; fi
if [[ -n "$(tail -c1 "$MANIFEST")" ]]; then printf '%s' "$EOL" >>"$MANIFEST"; fi

known="$(tail -n +2 "$MANIFEST" | cut -d, -f1 | tr -d '\r' | sort -u)"

rows="$(docker exec "$PG_CONTAINER" sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -At -F "|" -c "
  SELECT bgg_id, id, title, bgg_cover_r2_key
  FROM shared_games
  WHERE NOT is_deleted AND bgg_id IS NOT NULL AND bgg_cover_r2_key IS NOT NULL
  ORDER BY bgg_id"')"

added=0
failed=0
while IFS='|' read -r bgg id title key; do
  [[ -z "$bgg" ]] && continue
  if grep -qx "$bgg" <<<"$known"; then continue; fi

  # La stessa regola del seed (CoverKeyBuilder.ForBgg): una chiave diversa non entra nel pacchetto.
  if [[ ! "$key" =~ ^bgg-covers/${bgg}/cover\.(jpg|jpeg|png|gif|webp)$ ]]; then
    echo "bgg-covers-export: bggId $bgg ha una chiave non canonica ($key), saltato" >&2
    failed=$((failed + 1))
    continue
  fi

  dest="$PKG/$key"
  mkdir -p "$(dirname "$dest")"
  if ! curl -fsS --aws-sigv4 "aws:amz:${S3_REGION}:s3" --user "$S3_ACCESS_KEY:$S3_SECRET_KEY" \
      -o "$dest.part" "$S3_HOST_ENDPOINT/$S3_BUCKET_NAME/$key"; then
    echo "bgg-covers-export: bggId $bgg non letto da MinIO ($key), saltato" >&2
    rm -f "$dest.part"
    failed=$((failed + 1))
    continue
  fi
  mv "$dest.part" "$dest"

  bytes="$(wc -c <"$dest" | tr -d ' ')"
  sha="$(sha256sum "$dest" | cut -d' ' -f1)"
  # Il seed legge i campi dai due estremi, quindi una virgola nel titolo non sposta niente; un a capo sì.
  title="${title//$'\n'/ }"
  printf '%s,%s,%s,%s,%s,%s%s' "$bgg" "$id" "$title" "$key" "$bytes" "$sha" "$EOL" >>"$MANIFEST"
  echo "bgg-covers-export: aggiunto bggId $bgg ($title), $bytes byte"
  added=$((added + 1))
done <<<"$rows"

echo "bgg-covers-export: aggiunte $added, saltate $failed. Pacchetto: $PKG"
[[ "$failed" -eq 0 ]]
