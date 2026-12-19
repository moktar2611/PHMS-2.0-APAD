#!/usr/bin/env python3
"""DEV ONLY: sign a driver into the driver-app client (pmhs-aplikasi-pemandu) the way the app does
(authorization code + PKCE through the Keycloak login page, with TOTP) and print an access token.

Used by scripts/data_demo_jp_apl.py and to run the Flutter driver app in a browser for demos/screenshots:
  flutter run -d web-server --dart-define=PMHS_TOKEN_UJIAN=$(python3 scripts/token_pemandu_dev.py)

The first run enrols TOTP (fresh realm) and keeps the shared secret in /tmp/pmhs-totp-<user> for later runs.
Standard library only. Usage: python3 scripts/token_pemandu_dev.py [username] [password]
"""
import base64, hashlib, http.cookiejar, json, os, secrets, sys, urllib.parse, urllib.request

sys.path.insert(0, os.path.dirname(__file__))
from ujian_log_masuk import Browser, LocalhostSecurePolicy, form, totp  # noqa: E402

KC = "http://localhost:8080/realms/pmhs/protocol/openid-connect"
KLIEN = "pmhs-aplikasi-pemandu"
KEMBALI = "http://localhost:5300/"


class TanpaUbahHala(urllib.request.HTTPRedirectHandler):
    def __init__(self, kembali):
        self.kembali = kembali

    def redirect_request(self, req, fp, code, msg, headers, newurl):
        if newurl.startswith(self.kembali):
            raise Ditangkap(newurl)
        return super().redirect_request(req, fp, code, msg, headers, newurl)


class Ditangkap(Exception):
    def __init__(self, url):
        self.url = url


def _token(klien, kembali, username, password, rahsia_klien=None):
    fail = f"/tmp/pmhs-totp-{username}"
    pengesah = secrets.token_urlsafe(48)
    cabaran = base64.urlsafe_b64encode(hashlib.sha256(pengesah.encode()).digest()).rstrip(b"=").decode()
    url = f"{KC}/auth?" + urllib.parse.urlencode({"client_id": klien, "response_type": "code", "scope": "openid profile",
                                                   "redirect_uri": kembali, "code_challenge": cabaran, "code_challenge_method": "S256"})
    b = Browser()
    jar = http.cookiejar.CookieJar(LocalhostSecurePolicy())
    b.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar), TanpaUbahHala(kembali))
    try:
        _, page = b.get(url)
        action, _ = form(page, "kc-form-login")
        u, page = b.post(action, {"username": username, "password": password, "credentialId": ""})
        if "execution=CONFIGURE_TOTP" in u:
            action, hidden = form(page, "kc-totp-settings-form")
            with open(fail, "w") as f:
                f.write(hidden["totpSecret"])
            b.post(action, {**hidden, "totp": totp(hidden["totpSecret"]), "userLabel": "dev"})
        else:
            rahsia = open(fail).read().strip()
            for langkah in (0, 1, 2):  # Keycloak refuses a code already used in this window: try the next ones
                action, _ = form(page, "kc-otp-login-form")
                _, page = b.post(action, {"otp": totp(rahsia, langkah)})
        raise SystemExit("login did not redirect back to the app")
    except Ditangkap as d:
        kod = urllib.parse.parse_qs(urllib.parse.urlsplit(d.url).query)["code"][0]
    borang = {"grant_type": "authorization_code", "client_id": klien, "code": kod, "redirect_uri": kembali, "code_verifier": pengesah}
    if rahsia_klien:
        borang["client_secret"] = rahsia_klien
    with urllib.request.urlopen(f"{KC}/token", urllib.parse.urlencode(borang).encode()) as r:
        return json.load(r)


def token(username="880512145523", password="Pmhs#Dev2026!"):
    """Token from the driver-app public client, as the Flutter app gets it."""
    return _token(KLIEN, KEMBALI, username, password)


def token_web(username, password="Pmhs#Dev2026!"):
    """Access token from the portal's confidential client (pmhs-web), for API tests that need a human user's token."""
    return _token("pmhs-web", "http://localhost:5200/signin-oidc", username, password, "pmhs-web-dev-secret")["access_token"]


if __name__ == "__main__":
    print(token(*sys.argv[1:3])["access_token"])
