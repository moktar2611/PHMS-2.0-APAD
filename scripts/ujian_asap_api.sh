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
PENTADBIR=$(token pmhs-pentadbir-ujian pmhs-pentadbir-dev-secret)
UNIK=$(date +%s)
NOW=$(date -u +%Y-%m-%dT%H:%M:%SZ)
AWAL=$(date -u -d '-15 seconds' +%Y-%m-%dT%H:%M:%SZ)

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

# ---- Modul Pentadbiran (SF-ADM) against the real Keycloak Admin API ----
ADMIN=(-H "Authorization: Bearer $PENTADBIR" -H 'Content-Type: application/json')
expect 200 "admin: system status"                 "${ADMIN[@]}" "$API/api/pentadbiran/status"
grep -q '"keycloak":true' /tmp/pmhs-smoke-body || { echo "FAIL Keycloak Admin API not reachable by pmhs-api-pentadbiran"; exit 1; }
expect 201 "admin: register company"              "${ADMIN[@]}" -d "{\"id\":\"ASAP$UNIK\",\"nama\":\"Syarikat Ujian Asap\"}" "$API/api/pentadbiran/syarikat"
expect 201 "admin: register vehicle (limit 80)"   "${ADMIN[@]}" -d "{\"noPendaftaran\":\"AS$UNIK\",\"syarikatId\":\"ASAP$UNIK\",\"modKod\":\"BAS_EKSPRES\",\"hadLajuKmj\":80}" "$API/api/pentadbiran/kenderaan"
expect 201 "admin: create company user in Keycloak" "${ADMIN[@]}" \
  -d "{\"namaPengguna\":\"asap$UNIK\",\"namaPertama\":\"Ujian\",\"namaAkhir\":\"Asap\",\"emel\":\"asap$UNIK@pmhs.invalid\",\"syarikatId\":\"ASAP$UNIK\",\"peranan\":[\"pengendali-syarikat\"]}" \
  "$API/api/pentadbiran/pengguna"
UID_BARU=$(python3 -c 'import json; print(json.load(open("/tmp/pmhs-smoke-body"))["id"])')
expect 200 "admin: new user has role and company" "${ADMIN[@]}" "$API/api/pentadbiran/pengguna/$UID_BARU"
python3 - <<'PY' || { echo "FAIL new user's role or company not stored in Keycloak"; cat /tmp/pmhs-smoke-body; exit 1; }
import json
u = json.load(open("/tmp/pmhs-smoke-body"))
assert u["peranan"] == ["pengendali-syarikat"], u
assert u["syarikatId"].startswith("ASAP"), u
assert "CONFIGURE_TOTP" in u["tindakanWajib"] and "UPDATE_PASSWORD" in u["tindakanWajib"], u
PY
expect 204 "admin: change roles and disable user" "${ADMIN[@]}" -X PUT \
  -d "{\"namaPengguna\":\"asap$UNIK\",\"namaPertama\":\"Ujian\",\"namaAkhir\":\"Asap\",\"emel\":\"asap$UNIK@pmhs.invalid\",\"peranan\":[\"pegawai-uppl\"],\"aktif\":false}" \
  "$API/api/pentadbiran/pengguna/$UID_BARU"
expect 200 "admin: role change stored"            "${ADMIN[@]}" "$API/api/pentadbiran/pengguna/$UID_BARU"
grep -q '"peranan":\["pegawai-uppl"\]' /tmp/pmhs-smoke-body && grep -q '"aktif":false' /tmp/pmhs-smoke-body && grep -q '"syarikatId":null' /tmp/pmhs-smoke-body \
  || { echo "FAIL role change not stored"; cat /tmp/pmhs-smoke-body; exit 1; }
expect 204 "admin: reset 2FA"                     "${ADMIN[@]}" -X POST "$API/api/pentadbiran/pengguna/$UID_BARU/set-semula-2fa"
expect 200 "admin: reset password"                "${ADMIN[@]}" -X POST "$API/api/pentadbiran/pengguna/$UID_BARU/set-semula-kata-laluan"
expect 200 "admin: Keycloak login events"         "${ADMIN[@]}" "$API/api/pentadbiran/log-masuk"
expect 200 "admin: audit trail"                   "${ADMIN[@]}" "$API/api/pentadbiran/audit?sasaran=asap$UNIK"
grep -q PENGGUNA_DICIPTA /tmp/pmhs-smoke-body && grep -q 2FA_DISET_SEMULA /tmp/pmhs-smoke-body || { echo "FAIL audit rows missing"; exit 1; }
expect 403 "officer cannot manage users"          -H "Authorization: Bearer $PEMANTAU" "$API/api/pentadbiran/pengguna"

# ---- Dashboard (SF-DASH) ----
# Overspeed must last amaran.tempoh_laju_berterusan_saat (10 s by default): two fixes 15 s apart.
expect 202 "sustained overspeed is accepted"      -H "Authorization: Bearer $TELEMATIK" -H 'Content-Type: application/json' \
  -d "[{\"masa\":\"$AWAL\",\"noPendaftaran\":\"AS$UNIK\",\"syarikatId\":\"ASAP$UNIK\",\"latitud\":3.05,\"longitud\":101.6,\"kelajuanKmj\":95},
       {\"masa\":\"$NOW\",\"noPendaftaran\":\"AS$UNIK\",\"syarikatId\":\"ASAP$UNIK\",\"latitud\":3.051,\"longitud\":101.6,\"kelajuanKmj\":97}]" \
  "$API/api/telematik/kedudukan"
grep -q '"amaran":1' /tmp/pmhs-smoke-body || { echo "FAIL overspeed alert not raised"; cat /tmp/pmhs-smoke-body; exit 1; }
expect 200 "officer sees dashboard"               -H "Authorization: Bearer $PEMANTAU" "$API/api/papan-pemuka?syarikat=ASAP$UNIK"
grep -q '"amaranBelumDiakui":1' /tmp/pmhs-smoke-body || { echo "FAIL dashboard alert count"; cat /tmp/pmhs-smoke-body; exit 1; }

# ---- Telematik Berpusat (SF-TB) ----
expect 201 "admin: geofence zone"                 "${ADMIN[@]}" \
  -d "{\"nama\":\"Zon Asap $UNIK\",\"jenis\":\"LARANGAN\",\"modKod\":[\"BARANGAN\"],\"geoJson\":\"{\\\"type\\\":\\\"Polygon\\\",\\\"coordinates\\\":[[[101.70,3.07],[101.72,3.07],[101.72,3.09],[101.70,3.09],[101.70,3.07]]]}\"}" \
  "$API/api/pentadbiran/zon"
expect 200 "officer sees zones as GeoJSON"        -H "Authorization: Bearer $PEMANTAU" "$API/api/telematik/zon"
grep -q "Zon Asap $UNIK" /tmp/pmhs-smoke-body || { echo "FAIL zone missing from GeoJSON"; exit 1; }
expect 202 "provider pushes a collision event"    -H "Authorization: Bearer $TELEMATIK" -H 'Content-Type: application/json' \
  -d "[{\"rujukanPeristiwa\":\"ASAP-$UNIK\",\"noPendaftaran\":\"AS$UNIK\",\"syarikatId\":\"ASAP$UNIK\",\"jenis\":\"COLLISION\",\"masa\":\"$NOW\",\"latitud\":3.051,\"longitud\":101.6,\"adaRakaman\":true}]" \
  "$API/api/telematik/peristiwa"
grep -q '"amaran":1' /tmp/pmhs-smoke-body || { echo "FAIL collision alert not raised"; cat /tmp/pmhs-smoke-body; exit 1; }
expect 200 "officer lists crash recordings"       -H "Authorization: Bearer $PEMANTAU" "$API/api/telematik/rakaman?syarikat=ASAP$UNIK"
RAKAMAN=$(python3 -c 'import json; print(json.load(open("/tmp/pmhs-smoke-body"))[0]["id"])')
expect 200 "officer opens 3-minute playback"      -H "Authorization: Bearer $PEMANTAU" "$API/api/telematik/rakaman/$RAKAMAN"
grep -q '"sumberSampel":"GPS_HUB"' /tmp/pmhs-smoke-body || { echo "FAIL playback"; cat /tmp/pmhs-smoke-body; exit 1; }
expect 201 "admin: register MQTT provider"        "${ADMIN[@]}" -d "{\"kod\":\"asap-$UNIK\",\"nama\":\"Penyedia Asap\"}" "$API/api/pentadbiran/penyedia"
if command -v docker > /dev/null && docker compose ps mosquitto --status running -q | grep -q .; then
  sleep 1
  docker compose exec -T mosquitto mosquitto_pub -q 1 -t "pmhs/telematik/asap-$UNIK/AS$UNIK" \
    -m "{\"masa\":\"$(date -u +%Y-%m-%dT%H:%M:%SZ)\",\"latitud\":3.06,\"longitud\":101.6,\"kelajuanKmj\":20}"
  for i in $(seq 20); do
    curl -s -H "Authorization: Bearer $PENTADBIR" "$API/api/pentadbiran/penyedia" | grep -q "\"kod\":\"asap-$UNIK\"[^}]*\"rekodSejamLepas\":1" && break
    sleep 0.5
  done
  curl -s -H "Authorization: Bearer $PENTADBIR" "$API/api/pentadbiran/penyedia" | grep -q "\"kod\":\"asap-$UNIK\"[^}]*\"rekodSejamLepas\":1" \
    || { echo "FAIL MQTT fix not ingested"; exit 1; }
  echo "OK   MQTT fix ingested through the broker"
fi
# SF-PDP: driver repository with agency stubs, public QR check without personal data, external API v1.
AGENSI=$(token pmhs-agensi-ujian pmhs-agensi-dev-secret)
KP="99$(date +%s | tail -c 10)3"
expect 201 "admin registers a driver (agency stubs fill licences)" -H "Authorization: Bearer $PENTADBIR" -H 'Content-Type: application/json' \
  -d "{\"noKp\":\"$KP\",\"nama\":\"Pemandu Asap\",\"noTelefon\":null,\"syarikatId\":null,\"status\":\"AKTIF\"}" "$API/api/pemandu"
PID=$(python3 -c 'import json; print(json.load(open("/tmp/pmhs-smoke-body"))["id"])')
expect 200 "officer reads the driver profile"     -H "Authorization: Bearer $PEMANTAU" "$API/api/pemandu/$PID"
KOD=$(python3 -c 'import json; print(json.load(open("/tmp/pmhs-smoke-body"))["kodQr"])')
expect 200 "public QR check needs no token"       "$API/api/awam/pemandu/$KOD"
grep -q "$KP" /tmp/pmhs-smoke-body && { echo "FAIL public QR check leaks the IC number"; exit 1; }
expect 200 "agency system reads driver status (API luaran v1)" -H "Authorization: Bearer $AGENSI" "$API/api/luaran/v1/pemandu/$KP"
grep -q '"lesenPsv":{"status":"SAH"' /tmp/pmhs-smoke-body || { echo "FAIL licence status from MySIKAP stub"; cat /tmp/pmhs-smoke-body; exit 1; }
expect 403 "officer cannot use the agency API"    -H "Authorization: Bearer $PEMANTAU" "$API/api/luaran/v1/pemandu/$KP"
expect 200 "OpenAPI document for API luaran v1"   "$API/api/openapi/luaran-v1.json"

echo "API smoke test passed"
