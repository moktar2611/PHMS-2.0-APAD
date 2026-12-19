#!/usr/bin/env python3
"""End-to-end login check for PMHS 2.0 (standard library only).

Logs a seeded dev user into the Blazor portal through Keycloak, proving that:
  1. first login forces TOTP enrolment (2FA is mandatory),
  2. a later login asks for the OTP again and rejects a wrong code,
  3. the dashboard shows the user's roles and only the data their role allows.

Usage: python3 scripts/ujian_log_masuk.py <username> <password> <expected text> [<text that must NOT appear> ...]
Needs docker compose (Keycloak) plus Pmhs.Api and Pmhs.Web running on their default ports.
"""
import hashlib, hmac, html, http.cookiejar, re, struct, sys, time, urllib.parse, urllib.request

WEB = "http://localhost:5200"


def totp(secret: str, offset_steps: int = 0) -> str:
    # Keycloak's hidden totpSecret field holds the raw shared secret (the QR code carries its base32 form).
    key = secret.encode()
    counter = int(time.time()) // 30 + offset_steps
    digest = hmac.new(key, struct.pack(">Q", counter), hashlib.sha1).digest()
    o = digest[-1] & 0x0F
    return f"{(struct.unpack('>I', digest[o:o + 4])[0] & 0x7FFFFFFF) % 1_000_000:06d}"


def form(page: str, form_id: str | None = None):
    pattern = rf'<form[^>]*id="{form_id}"[^>]*>' if form_id else r"<form[^>]*>"
    m = re.search(pattern, page, re.I)
    if not m:
        raise AssertionError(f"form {form_id!r} not found in page:\n{page[:2000]}")
    action = html.unescape(re.search(r'action="([^"]*)"', m.group(0), re.I).group(1))
    end = page.lower().find("</form>", m.end())
    hidden = dict(
        (html.unescape(n), html.unescape(v))
        for n, v in re.findall(r'<input[^>]*type="hidden"[^>]*name="([^"]*)"[^>]*value="([^"]*)"', page[m.end():end], re.I)
    )
    return action, hidden


class LocalhostSecurePolicy(http.cookiejar.DefaultCookiePolicy):
    """Browsers treat http://localhost as a secure context; Python does not. Keycloak's cookies are Secure."""

    def return_ok_secure(self, cookie, request):
        return urllib.parse.urlsplit(request.get_full_url()).hostname == "localhost" or super().return_ok_secure(cookie, request)


class Browser:
    def __init__(self):
        jar = http.cookiejar.CookieJar(LocalhostSecurePolicy())
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar))

    def get(self, url):
        with self.opener.open(url) as r:
            return r.geturl(), r.read().decode()

    def post(self, url, data):
        body = urllib.parse.urlencode(data).encode()
        with self.opener.open(urllib.request.Request(url, body)) as r:
            return r.geturl(), r.read().decode()

    def finish_oidc(self, page):
        # ASP.NET Core uses response_mode=form_post: Keycloak returns an auto-submit form to /signin-oidc.
        action, hidden = form(page)
        assert action.startswith(WEB + "/signin-oidc"), action
        return self.post(action, hidden)


def log_masuk(username, password, secret=None, otp_offset=0, salah_otp=False):
    b = Browser()
    url, page = b.get(WEB + "/")
    assert "/realms/pmhs/" in url, f"expected redirect to Keycloak, got {url}"
    action, _ = form(page, "kc-form-login")
    url, page = b.post(action, {"username": username, "password": password, "credentialId": ""})

    if secret is None:
        assert "execution=CONFIGURE_TOTP" in url, f"first login must force TOTP enrolment, got {url}"
        action, hidden = form(page, "kc-totp-settings-form")
        secret = hidden["totpSecret"]
        url, page = b.post(action, {**hidden, "totp": totp(secret), "userLabel": "ujian"})
    else:
        assert 'name="otp"' in page, "login with an enrolled user must ask for the OTP"
        action, _ = form(page, "kc-otp-login-form")
        if salah_otp:
            url, page = b.post(action, {"otp": "000000"})
            assert 'name="otp"' in page and "/signin-oidc" not in page, "wrong OTP must be rejected"
            return None, secret
        url, page = b.post(action, {"otp": totp(secret, otp_offset)})

    url, page = b.finish_oidc(page)
    assert url.rstrip("/") == WEB, f"expected to land on the dashboard, got {url}"
    return page, secret


def main():
    username, password, expected, *forbidden = sys.argv[1:]
    page, secret = log_masuk(username, password)
    for text in [expected, "Papan Pemuka"]:
        assert text in page, f"{text!r} missing from dashboard:\n{page}"
    for text in forbidden:
        assert text not in page, f"{text!r} must not be visible to {username}"
    print(f"OK {username}: enrolled TOTP and reached the dashboard")

    log_masuk(username, password, secret, salah_otp=True)
    print(f"OK {username}: wrong OTP rejected")

    page, _ = log_masuk(username, password, secret, otp_offset=1)  # next window: Keycloak blocks code reuse
    assert expected in page
    print(f"OK {username}: second login asked for OTP and succeeded")


if __name__ == "__main__":
    main()
