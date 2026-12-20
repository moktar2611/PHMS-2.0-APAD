#!/usr/bin/env bash
# Takes a pgBackRest backup of the PMHS database and records the outcome in tadbir.log_sandaran, which Pentadbiran >
# Status sistem shows. Schedule it (cron / Kubernetes CronJob): full weekly, differential daily, e.g.
#   0 1 * * 0   scripts/sandaran/sandaran.sh penuh
#   0 1 * * 1-6 scripts/sandaran/sandaran.sh berbeza
#
# Usage: sandaran.sh penuh|berbeza|inkremen
# Environment:
#   PMHS_STANZA       pgBackRest stanza (default pmhs)
#   PMHS_DB_URL       psql URL used to record the result (default: the local dev database)
#   PMHS_SANDARAN_DOCKER=1   run pgBackRest inside the docker compose "postgres" service (development)
set -euo pipefail

jenis="${1:-}"
case "$jenis" in
  penuh)    pbr_jenis=full;  log_jenis=PENUH ;;
  berbeza)  pbr_jenis=diff;  log_jenis=BERBEZA ;;
  inkremen) pbr_jenis=incr;  log_jenis=INKREMEN ;;
  *) echo "Guna: $0 penuh|berbeza|inkremen" >&2; exit 2 ;;
esac

stanza="${PMHS_STANZA:-pmhs}"
db_url="${PMHS_DB_URL:-postgresql://pmhs:pmhs-dev-only@localhost:5432/pmhs}"

pbr() {
  if [[ "${PMHS_SANDARAN_DOCKER:-0}" == "1" ]]; then
    docker compose exec -T -u postgres postgres pgbackrest "$@"
  else
    pgbackrest "$@"
  fi
}

# The first run creates the stanza (idempotent).
pbr --stanza="$stanza" stanza-create > /tmp/pmhs-stanza.log 2>&1 || { echo "stanza-create gagal:" >&2; tail -5 /tmp/pmhs-stanza.log >&2; }

mula="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
mesej=""
if pbr --stanza="$stanza" --type="$pbr_jenis" backup > /tmp/pmhs-sandaran.log 2>&1; then
  berjaya=true
else
  berjaya=false
  mesej="$(tail -5 /tmp/pmhs-sandaran.log | tr '\n' ' ' | cut -c1-480)"
fi
tamat="$(date -u +%Y-%m-%dT%H:%M:%SZ)"

# Label and size of the newest backup from pgBackRest's JSON info.
label=""; saiz=""
if info="$(pbr --stanza="$stanza" --output=json info 2>/dev/null)"; then
  read -r label saiz < <(python3 -c '
import json, sys
d = json.load(sys.stdin)
b = (d[0].get("backup") or [{}])[-1] if d else {}
print(b.get("label", ""), (b.get("info") or {}).get("repository", {}).get("delta", ""))
' <<<"$info") || true
fi

psql "$db_url" -v ON_ERROR_STOP=1 -q \
  -v jenis="$log_jenis" -v mula="$mula" -v tamat="$tamat" -v berjaya="$berjaya" \
  -v saiz="${saiz:-}" -v label="${label:-}" -v mesej="$mesej" <<'SQL'
INSERT INTO tadbir.log_sandaran (jenis, mula, tamat, berjaya, saiz_bait, label, mesej)
VALUES (:'jenis', :'mula', :'tamat', :'berjaya'::boolean, NULLIF(:'saiz', '')::bigint, NULLIF(:'label', ''), NULLIF(:'mesej', ''));
SQL

echo "Sandaran $log_jenis: berjaya=$berjaya label=${label:-?} saiz=${saiz:-?} bait"
[[ "$berjaya" == "true" ]]
