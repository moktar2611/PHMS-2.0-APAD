#!/usr/bin/env bash
# Checks the Kong gateway (docker compose --profile gateway) does what deploy/kong/kong.yml says:
# public routes limited per IP, internal API paths not exposed, partner routes need HTTPS and a client certificate
# from the partner CA. Needs something listening on :5100 (the API, or any HTTP server in CI).
set -uo pipefail
S="$(cd "$(dirname "$0")/../.." && pwd)/deploy/kong/sijil-dev"
gagal=0
semak() { # name expected actual
  if [[ "$3" == "$2" ]]; then echo "OK   $1 ($3)"; else echo "GAGAL $1: jangka $2, dapat $3"; gagal=1; fi
}
for i in $(seq 30); do curl -s -o /dev/null http://localhost:8000/ && break; sleep 2; done

semak "laluan awam ada had kadar" "120" "$(curl -s -o /dev/null -w '%header{x-ratelimit-limit-minute}' http://localhost:8000/api/jp/v1/status)"
semak "laluan dalaman tidak didedahkan" "404" "$(curl -s -o /tmp/kong-badan -w '%{http_code}' http://localhost:8000/api/pentadbiran/syarikat)"
grep -q "no Route matched" /tmp/kong-badan && echo "OK   404 datang daripada Kong" || { echo "GAGAL 404 bukan daripada Kong"; gagal=1; }
semak "rakan kongsi perlu HTTPS" "426" "$(curl -s -o /dev/null -w '%{http_code}' http://localhost:8000/api/luaran/v1/pemandu)"
semak "rakan kongsi tanpa sijil" "401" "$(curl -sk -o /dev/null -w '%{http_code}' https://localhost:8443/api/luaran/v1/pemandu)"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj "/CN=palsu" -keyout /tmp/kong-palsu.key -out /tmp/kong-palsu.pem 2>/dev/null
semak "sijil CA lain ditolak" "400" "$(curl -sk --cert /tmp/kong-palsu.pem --key /tmp/kong-palsu.key -o /dev/null -w '%{http_code}' https://localhost:8443/api/luaran/v1/pemandu)"
kod=$(curl -sk --cert "$S/rakan-ujian.pem" --key "$S/rakan-ujian.key" -o /tmp/kong-badan -w '%{http_code}' https://localhost:8443/api/luaran/v1/pemandu)
if grep -q "no Route matched\|mTLS" /tmp/kong-badan; then echo "GAGAL sijil sah tidak sampai ke API ($kod)"; gagal=1; else echo "OK   sijil sah diteruskan ke API ($kod)"; fi
semak "penyedia telematik hanya POST" "404" "$(curl -sk --cert "$S/rakan-ujian.pem" --key "$S/rakan-ujian.key" -o /dev/null -w '%{http_code}' https://localhost:8443/api/telematik/kedudukan)"
semak "ID permintaan dipulangkan" "1" "$(curl -s -D - -o /dev/null http://localhost:8000/api/jp/v1/status | grep -ci '^x-request-id')"
[[ $gagal == 0 ]] && echo "Ujian gateway lulus" || { echo "Ujian gateway GAGAL"; exit 1; }
