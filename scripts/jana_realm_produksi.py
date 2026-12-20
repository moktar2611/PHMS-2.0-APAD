#!/usr/bin/env python3
"""Builds keycloak/realm-pmhs-produksi.json from the development realm keycloak/realm-pmhs.json.

Security review 2026-12-19 (open item 1) and audit 2026-12-20: the development realm must never reach production. It
has seeded users with a known password, *-ujian service clients (one is an administrator without 2FA), localhost
redirects and dev secrets. This script keeps the realm settings, roles, flows (mandatory TOTP), user profile and
the two real clients, and replaces everything environment-specific with Keycloak placeholders resolved from
environment variables at import time:

    PMHS_URL_PORTAL                 e.g. https://pmhs.apad.gov.my
    PMHS_RAHSIA_KLIEN_WEB           secret of client pmhs-web
    PMHS_RAHSIA_KLIEN_PENTADBIRAN   secret of client pmhs-api-pentadbiran

Provider, agency and e-hailing platform clients are created per organisation by an administrator (or by Terraform),
never from a file.

    python3 scripts/jana_realm_produksi.py           # write the file
    python3 scripts/jana_realm_produksi.py --semak   # CI: fail if the file is stale or unsafe
"""
import copy
import json
import pathlib
import sys

AKAR = pathlib.Path(__file__).resolve().parent.parent
SUMBER = AKAR / "keycloak" / "realm-pmhs.json"
SASARAN = AKAR / "keycloak" / "realm-pmhs-produksi.json"

KLIEN_DISIMPAN = {"pmhs-web", "pmhs-aplikasi-pemandu", "pmhs-api-pentadbiran"}


def jana(dev: dict) -> dict:
    r = copy.deepcopy(dev)
    r["sslRequired"] = "all"
    r["registrationAllowed"] = False
    r["clients"] = [c for c in r["clients"] if c["clientId"] in KLIEN_DISIMPAN]
    for c in r["clients"]:
        cid = c["clientId"]
        if cid == "pmhs-web":
            c["secret"] = "${PMHS_RAHSIA_KLIEN_WEB}"
            c["redirectUris"] = ["${PMHS_URL_PORTAL}/signin-oidc"]
            c["webOrigins"] = ["${PMHS_URL_PORTAL}"]
            c.setdefault("attributes", {})["post.logout.redirect.uris"] = "${PMHS_URL_PORTAL}/signout-callback-oidc"
        elif cid == "pmhs-aplikasi-pemandu":
            c["redirectUris"] = [u for u in c.get("redirectUris", []) if "localhost" not in u]
            c["webOrigins"] = []
            c.setdefault("attributes", {})["post.logout.redirect.uris"] = "my.gov.apad.pmhs.pemandu:/logout"
        elif cid == "pmhs-api-pentadbiran":
            c["secret"] = "${PMHS_RAHSIA_KLIEN_PENTADBIRAN}"
    # Only the API's own service account; people are created through Pentadbiran > Pengguna with 2FA enrolment.
    r["users"] = [u for u in r.get("users", []) if u["username"] == "service-account-pmhs-api-pentadbiran"]
    for u in r["users"]:
        u.pop("credentials", None)
    r["clientScopeMappings"] = {
        k: [m for m in v if m.get("client") in KLIEN_DISIMPAN] for k, v in (r.get("clientScopeMappings") or {}).items()
    }
    return r


def tidak_selamat(realm: dict) -> list[str]:
    teks = json.dumps(realm)
    masalah = []
    for c in realm["clients"]:
        if c["clientId"].endswith("-ujian"):
            masalah.append(f"klien ujian {c['clientId']}")
        if "dev-secret" in str(c.get("secret")):
            masalah.append(f"rahsia dev pada {c['clientId']}")
    if "localhost" in teks:
        masalah.append("URL localhost")
    if realm.get("sslRequired") != "all":
        masalah.append("sslRequired bukan all")
    if any(not u["username"].startswith("service-account-") for u in realm.get("users", [])):
        masalah.append("pengguna manusia disemai")
    if "Pmhs#Dev2026!" in teks:
        masalah.append("kata laluan dev")
    return masalah


def main() -> int:
    hasil = jana(json.loads(SUMBER.read_text(encoding="utf-8")))
    teks = json.dumps(hasil, indent=2, ensure_ascii=False) + "\n"
    masalah = tidak_selamat(hasil)
    if masalah:
        print("Realm produksi tidak selamat: " + "; ".join(masalah), file=sys.stderr)
        return 1
    if "--semak" in sys.argv:
        if not SASARAN.exists() or SASARAN.read_text(encoding="utf-8") != teks:
            print(f"{SASARAN.relative_to(AKAR)} lapuk: jalankan python3 scripts/jana_realm_produksi.py", file=sys.stderr)
            return 1
        print("Realm produksi terkini dan selamat.")
        return 0
    SASARAN.write_text(teks, encoding="utf-8")
    print(f"Ditulis {SASARAN.relative_to(AKAR)} ({len(hasil['clients'])} klien, {len(hasil['users'])} akaun perkhidmatan)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
