#!/usr/bin/env bash
# Moves the docker compose databases (PMHS and Keycloak) from the PostgreSQL 17 volumes to new PostgreSQL 18 volumes with
# pg_dump and pg_restore, then compares the row count of every table. The old volumes are only read from and are kept, so
# going back is: check out the previous docker-compose.yml. Production servers: see docs/sandaran-dan-pemulihan.md.
#
# Usage: stop the API and portal, then
#   docker compose down                       (keeps the volumes; never add -v)
#   scripts/sandaran/naik_taraf_pg.sh
#   docker compose up -d --wait
#
# Environment:
#   PMHS_PROJEK               compose project name, the prefix of the volume names (default pmhs)
#   PMHS_POSTGRES_IMAGE_LAMA  image that opens the old volumes (default timescale/timescaledb-ha:pg17)
#   PMHS_POSTGRES_IMAGE       new image (default: the one in docker-compose.yml)
set -euo pipefail

akar="$(cd "$(dirname "$0")/../.." && pwd)"
projek="${PMHS_PROJEK:-pmhs}"
imej_lama="${PMHS_POSTGRES_IMAGE_LAMA:-timescale/timescaledb-ha:pg17}"
imej_baru="${PMHS_POSTGRES_IMAGE:-$(sed -n 's/.*PMHS_POSTGRES_IMAGE:-\([^}]*\)}.*/\1/p' "$akar/docker-compose.yml" | head -1)}"
data=/home/postgres/pgdata/data
lama="$projek-naik-taraf-lama"
baru="$projek-naik-taraf-baru"
kerja="$(mktemp -d)"
siap=0
vol_semasa=""

bersih() {
  docker rm -f "$lama" "$baru" > /dev/null 2>&1 || true
  rm -rf "$kerja"
  # A half-filled volume created by this run would block the next attempt.
  if [[ "$siap" == 0 && -n "$vol_semasa" ]]; then
    docker volume rm "$vol_semasa" > /dev/null 2>&1 || true
    echo "Naik taraf gagal. Volume lama tidak diubah; volume baharu $vol_semasa dibuang." >&2
  fi
}
trap bersih EXIT

ada() { docker volume inspect "$1" > /dev/null 2>&1; }

tunggu() { # container, user, database. The entrypoint first runs a temporary server without TCP, so check over TCP.
  for _ in $(seq 90); do
    docker exec "$1" pg_isready -q -h 127.0.0.1 -U "$2" -d "$3" && return 0
    sleep 1
  done
  echo "PostgreSQL dalam $1 tidak bersedia:" >&2
  docker logs --tail 20 "$1" >&2
  return 1
}

kira_baris() { # container, user, database: "schema.table count" for every ordinary table and hypertable
  docker exec "$1" psql -U "$2" -d "$3" -v ON_ERROR_STOP=1 -At -F ' ' -c "
    SELECT format('%I.%I', n.nspname, c.relname),
           (xpath('/row/n/text()', query_to_xml(format('SELECT count(*) AS n FROM %I.%I', n.nspname, c.relname), false, true, '')))[1]
    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE c.relkind IN ('r', 'p') AND n.nspname !~ '^(pg_|_timescaledb|timescaledb|toolkit_|information_schema)'
    ORDER BY 1"
}

pindah() { # old volume, new volume, user, password, database
  local vol_lama="$projek"_"$1" vol_baru="$projek"_"$2" pengguna="$3" kata="$4" db="$5" ts
  ada "$vol_lama" || { echo "$vol_lama tiada, dilangkau."; return 0; }
  if ada "$vol_baru"; then echo "$vol_baru sudah wujud; tiada apa dibuat supaya datanya tidak ditimpa." >&2; return 1; fi
  if [[ -n "$(docker ps -q --filter "volume=$vol_lama")" ]]; then
    echo "$vol_lama masih digunakan. Jalankan 'docker compose down' dahulu (tanpa -v)." >&2; return 1
  fi

  echo "== $db: $vol_lama -> $vol_baru"
  vol_semasa="$vol_baru"
  docker volume create --label "com.docker.compose.project=$projek" --label "com.docker.compose.volume=$2" "$vol_baru" > /dev/null
  docker run -d --name "$lama" -v "$vol_lama:$data" "$imej_lama" > /dev/null
  docker run -d --name "$baru" -v "$vol_baru:$data" -e POSTGRES_USER="$pengguna" -e POSTGRES_PASSWORD="$kata" -e POSTGRES_DB="$db" "$imej_baru" > /dev/null
  tunggu "$lama" "$pengguna" "$db"
  tunggu "$baru" "$pengguna" "$db"

  # Roles first (e.g. pmhs_pengendali for row-level security); the superuser already exists on the new server.
  docker exec "$lama" pg_dumpall -U "$pengguna" --roles-only | sed "/^CREATE ROLE $pengguna;/d" > "$kerja/peranan.sql"
  docker exec -i "$baru" psql -U "$pengguna" -d postgres -v ON_ERROR_STOP=1 -q < "$kerja/peranan.sql" > /dev/null
  docker exec "$lama" pg_dump -U "$pengguna" -d "$db" -Fc > "$kerja/$db.dump"

  # TimescaleDB restores only into the version the dump came from; it is updated afterwards.
  ts="$(docker exec "$lama" psql -U "$pengguna" -d "$db" -Atc "SELECT extversion FROM pg_extension WHERE extname = 'timescaledb'")"
  docker exec "$baru" psql -U "$pengguna" -d postgres -v ON_ERROR_STOP=1 -q \
    -c "DROP DATABASE \"$db\" WITH (FORCE)" -c "CREATE DATABASE \"$db\" TEMPLATE template0"
  if [[ -n "$ts" ]]; then
    docker exec "$baru" psql -X -U "$pengguna" -d "$db" -v ON_ERROR_STOP=1 -q -c "CREATE EXTENSION timescaledb VERSION '$ts'" > /dev/null 2>&1 || {
      echo "Imej baharu tiada TimescaleDB $ts. Pada pangkalan data lama jalankan dahulu: ALTER EXTENSION timescaledb UPDATE;" >&2; return 1; }
    docker exec "$baru" psql -U "$pengguna" -d "$db" -v ON_ERROR_STOP=1 -q -c "SELECT timescaledb_pre_restore()" > /dev/null
  fi
  docker exec -i "$baru" pg_restore -U "$pengguna" -d "$db" --exit-on-error < "$kerja/$db.dump"
  if [[ -n "$ts" ]]; then
    docker exec "$baru" psql -U "$pengguna" -d "$db" -v ON_ERROR_STOP=1 -q -c "SELECT timescaledb_post_restore()" > /dev/null
    docker exec "$baru" psql -X -U "$pengguna" -d "$db" -v ON_ERROR_STOP=1 -q -c "ALTER EXTENSION timescaledb UPDATE" > /dev/null
  fi
  docker exec "$baru" vacuumdb -U "$pengguna" -d "$db" --analyze-only -q

  kira_baris "$lama" "$pengguna" "$db" > "$kerja/lama.txt"
  kira_baris "$baru" "$pengguna" "$db" > "$kerja/baru.txt"
  if ! diff "$kerja/lama.txt" "$kerja/baru.txt"; then
    echo "Bilangan baris berbeza (lama < > baharu)." >&2; return 1
  fi
  echo "   $(wc -l < "$kerja/baru.txt") jadual, $(awk '{s += $2} END {print s}' "$kerja/baru.txt") baris, sama pada kedua-dua pelayan"

  docker stop -t 60 "$lama" "$baru" > /dev/null
  docker rm "$lama" "$baru" > /dev/null
  vol_semasa=""
}

pindah pgdata pgdata18 pmhs pmhs-dev-only pmhs
pindah kcdata kcdata18 keycloak keycloak-dev-only keycloak
siap=1
echo "Siap. Mulakan semula: docker compose up -d --wait. Buang volume lama hanya selepas semuanya disahkan."
