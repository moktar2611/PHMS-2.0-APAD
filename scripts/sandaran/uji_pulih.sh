#!/usr/bin/env bash
# Restore drill (proposal: DR tested, RTO < 4 h). Restores the latest backup plus archived WAL into a scratch data
# directory, starts a throwaway PostgreSQL on it, checks that PMHS data is there and how recent it is, then removes it.
# The production database is never touched. The result (duration = measured restore time, data age = effective RPO)
# goes to tadbir.log_sandaran as UJI_PULIH. Run it monthly.
#
# Environment: as sandaran.sh (PMHS_STANZA, PMHS_DB_URL, PMHS_SANDARAN_DOCKER=1 for development), plus
#   PMHS_PG_PENGGUNA   superuser for the checks (default postgres; pmhs in the compose dev database).
set -euo pipefail

stanza="${PMHS_STANZA:-pmhs}"
db_url="${PMHS_DB_URL:-postgresql://pmhs:pmhs-dev-only@localhost:5432/pmhs}"
sasaran="/tmp/pmhs-uji-pulih"
port=5499
pengguna="${PMHS_PG_PENGGUNA:-postgres}"   # database superuser (the compose dev database uses pmhs)

jalan() {
  if [[ "${PMHS_SANDARAN_DOCKER:-0}" == "1" ]]; then
    docker compose exec -T -u postgres postgres bash -c "$1"
  else
    bash -c "$1"
  fi
}

mula="$(date -u +%Y-%m-%dT%H:%M:%SZ)"
mula_s=$(date +%s)
berjaya=true
mesej=""

if ! keluaran="$(jalan "
  set -e
  rm -rf $sasaran && mkdir -p $sasaran && chmod 700 $sasaran
  pgbackrest --stanza=$stanza --pg1-path=$sasaran --type=default --archive-mode=off restore >/dev/null
  # A separate port, no archiving, so the drill never writes into the real WAL archive.
  pg_ctl -D $sasaran -o \"-p $port -c archive_mode=off -c listen_addresses=''\" -w -t 600 start >/dev/null
  psql -p $port -U $pengguna -d pmhs -At -c \"
    SELECT (SELECT count(*) FROM information_schema.tables WHERE table_schema IN ('teras','telematik','pemandu','tadbir'))
      || ' jadual; migrasi ' || (SELECT max(scriptname) FROM public.schemaversions)
      || '; data terkini ' || COALESCE((SELECT to_char(max(masa) AT TIME ZONE 'Asia/Kuala_Lumpur', 'YYYY-MM-DD HH24:MI') FROM tadbir.log_audit), '-')
  \"
  pg_ctl -D $sasaran -m fast stop >/dev/null
  rm -rf $sasaran
" 2>&1)"; then
  berjaya=false
  mesej="$(echo "$keluaran" | tail -5 | tr '\n' ' ' | cut -c1-480)"
  jalan "pg_ctl -D $sasaran -m immediate stop >/dev/null 2>&1; rm -rf $sasaran" || true
else
  mesej="$(echo "$keluaran" | tail -1 | cut -c1-400); tempoh pemulihan $(( $(date +%s) - mula_s )) s"
fi
tamat="$(date -u +%Y-%m-%dT%H:%M:%SZ)"

psql "$db_url" -v ON_ERROR_STOP=1 -q -v mula="$mula" -v tamat="$tamat" -v berjaya="$berjaya" -v mesej="$mesej" <<'SQL'
INSERT INTO tadbir.log_sandaran (jenis, mula, tamat, berjaya, mesej)
VALUES ('UJI_PULIH', :'mula', :'tamat', :'berjaya'::boolean, NULLIF(:'mesej', ''));
SQL

echo "Ujian pemulihan: berjaya=$berjaya; $mesej"
[[ "$berjaya" == "true" ]]
