#!/usr/bin/env bash
# API smoke test against the running stack (docker compose + Pmhs.Api on :5100).
# Uses the DEV/CI-only service-account clients from keycloak/realm-pmhs.json.
set -euo pipefail

KC=${KC:-http://localhost:8080/realms/pmhs}
API=${API:-http://localhost:5100}

token() {
  curl -fsS -d grant_type=client_credentials -d "client_id=$1" -d "client_secret=$2" \
    "$KC/protocol/openid-connect/token" | python3 -c 'import sys, json; print(json.load(sys.stdin)["access_token"])'
}

expect() { # expect <status> <description> <curl args...>
  local want=$1 desc=$2; shift 2
  local got
  got=$(curl -s -o /tmp/pmhs-smoke-body -w '%{http_code}' "$@")
  if [[ "$got" != "$want" ]]; then
    echo "FAIL $desc: expected $want, got $got"; cat /tmp/pmhs-smoke-body; echo; exit 1
  fi
  echo "OK   $desc ($got)"
}

TELEMATIK=$(token pmhs-telematik-ujian pmhs-telematik-dev-secret)
PEMANTAU=$(token pmhs-pemantau-ujian pmhs-pemantau-dev-secret)
NOW=$(date -u +%Y-%m-%dT%H:%M:%SZ)

expect 200 "health ready"                         "$API/health/ready"
expect 401 "no token is rejected"                 "$API/api/saya"
expect 200 "service account can read its profile" -H "Authorization: Bearer $PEMANTAU" "$API/api/saya"
expect 202 "telematics provider can push data"    -H "Authorization: Bearer $TELEMATIK" -H 'Content-Type: application/json' \
  -d "[{\"masa\":\"$NOW\",\"noPendaftaran\":\"WXY1234\",\"syarikatId\":\"SYK001\",\"latitud\":3.139,\"longitud\":101.6869,\"kelajuanKmj\":42.5},
       {\"masa\":\"$NOW\",\"noPendaftaran\":\"BKK9\",\"syarikatId\":\"SYK002\",\"latitud\":5.41,\"longitud\":100.33}]" \
  "$API/api/telematik/kedudukan"
expect 403 "officer cannot push telematics"       -H "Authorization: Bearer $PEMANTAU" -H 'Content-Type: application/json' -d '[]' "$API/api/telematik/kedudukan"
expect 200 "officer sees latest positions"        -H "Authorization: Bearer $PEMANTAU" "$API/api/telematik/kedudukan-terkini"
grep -q WXY1234 /tmp/pmhs-smoke-body || { echo "FAIL latest positions missing WXY1234"; exit 1; }
expect 403 "telematics provider cannot read"      -H "Authorization: Bearer $TELEMATIK" "$API/api/telematik/kedudukan-terkini"
expect 403 "officer is not an administrator"      -H "Authorization: Bearer $PEMANTAU" "$API/api/pentadbiran/ping"
echo "API smoke test passed"
