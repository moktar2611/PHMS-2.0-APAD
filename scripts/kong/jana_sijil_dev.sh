#!/usr/bin/env bash
# Development certificates for the Kong gateway (docker compose --profile gateway). NOT for production: there the
# partner CA lives in OpenBao PKI and each agency / provider / platform gets its own client certificate.
#   deploy/kong/sijil-dev/ca-rakan.pem          partner CA that Kong trusts for client certificates
#   deploy/kong/sijil-dev/rakan-ujian.{pem,key} a partner client certificate (curl --cert ... --key ...)
#   deploy/kong/sijil-dev/gateway{,-kunci}.pem  Kong's own TLS certificate for localhost
set -euo pipefail
d="$(cd "$(dirname "$0")/../.." && pwd)/deploy/kong/sijil-dev"
mkdir -p "$d" && cd "$d"
openssl req -x509 -newkey rsa:2048 -nodes -days 365 -subj "/CN=PMHS Rakan Kongsi CA (DEV)" -keyout ca-rakan.key -out ca-rakan.pem 2>/dev/null
openssl req -newkey rsa:2048 -nodes -subj "/CN=rakan-ujian/O=Agensi Ujian" -keyout rakan-ujian.key -out rakan-ujian.csr 2>/dev/null
openssl x509 -req -in rakan-ujian.csr -CA ca-rakan.pem -CAkey ca-rakan.key -CAcreateserial -days 365 -out rakan-ujian.pem 2>/dev/null
openssl req -x509 -newkey rsa:2048 -nodes -days 365 -subj "/CN=localhost" -addext "subjectAltName=DNS:localhost" \
  -keyout gateway-kunci.pem -out gateway.pem 2>/dev/null
chmod 644 ./*.pem ./*.key
rm -f rakan-ujian.csr
echo "Sijil dev dalam $d"
