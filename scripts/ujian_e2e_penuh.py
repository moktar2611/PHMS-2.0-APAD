#!/usr/bin/env python3
"""Full end-to-end check across every PMHS 2.0 module (standard library only).

Run after the demo data scripts (data_demo_pdp, _bas_brg, _dana_pel, _teksi_eh, _jp_apl) on a running stack:
  1. Portal: signs pentadbir, bppp1 and operator1 in through Keycloak (TOTP) and opens every portal page,
     including detail pages found through the API. Any 5xx fails the run. Each page is opened again in English
     (BM | EN switch) and must not show a BM text that has an English version.
  2. Company isolation: an operator1 (SYK001) token must not read or change another company's records.
  3. Token scope: a token issued to the driver-app client carries only the driver role, whoever signs in.
  4. Pembantu AI: a chat question streamed through the portal relay, and role checks. Needs a model server on
     localhost:11434 (CI starts scripts/llm_palsu.py; Ollama works too).

Each user's TOTP is reset through the Keycloak admin API first, so the run does not depend on earlier logins.
Usage: python3 scripts/ujian_e2e_penuh.py
"""
import html as html_, json, os, sys, urllib.error, urllib.parse, urllib.request
from html.parser import HTMLParser

sys.path.insert(0, os.path.dirname(__file__))
from ujian_log_masuk import WEB, Browser, form, totp  # noqa: E402
import token_pemandu_dev  # noqa: E402
import semak_terjemahan  # noqa: E402
from bukti_awam import bukti  # noqa: E402

API = "http://localhost:5100"
KC = "http://localhost:8080"
KATA = "Pmhs#Dev2026!"
gagal: list[str] = []


def semak(syarat, mesej):
    print(("OK   " if syarat else "FAIL ") + mesej)
    if not syarat:
        gagal.append(mesej)


def minta(kaedah, url, token=None, badan=None, borang=None):
    data, kepala = None, {}
    if token:
        kepala["Authorization"] = f"Bearer {token}"
    if badan is not None:
        data, kepala["Content-Type"] = json.dumps(badan).encode(), "application/json"
    if borang is not None:
        data = urllib.parse.urlencode(borang).encode()
    try:
        with urllib.request.urlopen(urllib.request.Request(url, data, kepala, method=kaedah)) as r:
            teks = r.read().decode(errors="replace")
            return r.status, (json.loads(teks) if teks and "json" in (r.headers.get("Content-Type") or "") else teks)
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode(errors="replace")


def token_klien(klien, rahsia):
    _, t = minta("POST", f"{KC}/realms/pmhs/protocol/openid-connect/token",
                 borang={"grant_type": "client_credentials", "client_id": klien, "client_secret": rahsia})
    return t["access_token"]


def set_semula_otp(username):
    """Delete the user's OTP credential and require enrolment again (dev Keycloak admin only)."""
    _, t = minta("POST", f"{KC}/realms/master/protocol/openid-connect/token",
                 borang={"grant_type": "password", "client_id": "admin-cli", "username": "admin", "password": "admin-dev-only"})
    adm = t["access_token"]
    _, u = minta("GET", f"{KC}/admin/realms/pmhs/users?exact=true&username={urllib.parse.quote(username)}", adm)
    uid = u[0]["id"]
    _, kredensial = minta("GET", f"{KC}/admin/realms/pmhs/users/{uid}/credentials", adm)
    for k in kredensial:
        if k["type"] == "otp":
            minta("DELETE", f"{KC}/admin/realms/pmhs/users/{uid}/credentials/{k['id']}", adm)
    minta("PUT", f"{KC}/admin/realms/pmhs/users/{uid}", adm, {"requiredActions": ["CONFIGURE_TOTP"]})
    fail = f"/tmp/pmhs-totp-{username}"
    if os.path.exists(fail):
        os.remove(fail)


def log_masuk_portal(username):
    set_semula_otp(username)
    b = Browser()
    _, page = b.get(WEB + "/")
    action, _ = form(page, "kc-form-login")
    _, page = b.post(action, {"username": username, "password": KATA, "credentialId": ""})
    action, hidden = form(page, "kc-totp-settings-form")
    with open(f"/tmp/pmhs-totp-{username}", "w") as f:
        f.write(hidden["totpSecret"])
    _, page = b.post(action, {**hidden, "totp": totp(hidden["totpSecret"]), "userLabel": "e2e"})
    b.finish_oidc(page)
    return b


def buka(b, laluan):
    try:
        with b.opener.open(WEB + laluan) as r:
            return r.status
    except urllib.error.HTTPError as e:
        return e.code


HALAMAN_STATIK = [
    "/", "/amaran", "/aduan", "/aplikasi-pemandu", "/barangan/pematuhan", "/barangan/penghantaran", "/bas/gtfs", "/bas/hentian",
    "/bas/laluan", "/bas/pematuhan", "/bas/perjalanan", "/dana/kontrak", "/dana/laporan", "/dana/tuntutan", "/ehailing",
    "/karbon", "/karbon/kenderaan", "/karbon/kredit", "/pentadbiran/karbon",
    "/ehailing/perjalanan", "/ehailing/platform", "/pelancongan", "/pelancongan/notifikasi", "/pelancongan/tobtab", "/pemandu",
    "/pengendali/aduan", "/pengendali/bil", "/pengendali/carian", "/pengendali/pemandu", "/pentadbiran/audit", "/pentadbiran/bil",
    "/pentadbiran/integrasi", "/pentadbiran/kategori-permit", "/pentadbiran/kenderaan", "/pentadbiran/log-masuk",
    "/pentadbiran/mod-kenderaan", "/pentadbiran/parameter", "/pentadbiran/pengguna", "/pentadbiran/pengguna/baru",
    "/pentadbiran/pengumuman", "/pentadbiran/penyedia", "/pentadbiran/senarai-kod", "/pentadbiran/status", "/pentadbiran/syarikat",
    "/pentadbiran/zon", "/perancang/urus", "/teksi", "/teksi/kawasan", "/teksi/notifikasi", "/teksi/perjalanan", "/teksi/tarif",
    "/telematik/main-semula", "/telematik/peta-langsung", "/telematik/rakaman", "/pembantu-ai", "/pentadbiran/pembantu-ai",
    "/pentadbiran/chatbot-awam", "/pentadbiran/log-eksport", "/pentadbiran/import", "/kualiti-data", "/carian", "/notifikasi/tetapan", "/pentadbiran/cuti-umum",
    "/notifikasi", "/pentadbiran/notifikasi", "/pentadbiran/maklumat-awam", "/pentadbiran/maklumat-awam/soalan-lazim",
    "/pentadbiran/maklumat-awam/talian", "/perancang/rangkaian",
]
HALAMAN_AWAM = ["/awam", "/awam/aduan", "/awam/aduan/status", "/perancang", "/perancang/hentian", "/awam/sembang"]


class TeksHalaman(HTMLParser):
    """Texts a person reads on a page: text nodes, plus titles, labels and placeholders."""

    LANGKAU = ("script", "style", "textarea", "code", "pre")

    def __init__(self, html):
        super().__init__()
        self.teks, self._dalam = set(), 0
        self.feed(html)

    def handle_starttag(self, tag, attrs):
        self._dalam += tag in self.LANGKAU
        self.teks |= {html_.unescape(v) for k, v in attrs if v and k in ("title", "aria-label", "placeholder", "alt", "data-sahkan")}

    def handle_endtag(self, tag):
        self._dalam -= tag in self.LANGKAU and self._dalam > 0

    def handle_data(self, data):
        if not self._dalam and (t := " ".join(data.split())):
            self.teks.add(t)


# The language switch label is bilingual on purpose; the others are demo data (a name, a document title) equal to a BM page text.
BUKAN_TERJEMAHAN = {"Bahasa / Language", "Pegawai BPPP", "Portal Awam PMHS 2.0"}


def semak_inggeris(b, user, halaman):
    """Opens each page in English: no text that has an English version may still be shown in BM."""
    kamus = {k: v for k, v in semak_terjemahan.kamus("TerjemahanEn*.cs", r"^\s*\[" + semak_terjemahan.STR + r"\]\s*=\s*" + semak_terjemahan.STR).items()
             if k != v and " " in k and k not in BUKAN_TERJEMAHAN}
    bahasa_inggeris = set(kamus.values())
    with b.opener.open(WEB + "/bahasa/en?kembali=/awam") as r:
        r.read()
    for h in halaman:
        try:
            with b.opener.open(WEB + h) as r:
                status, html = r.status, r.read().decode(errors="replace")
        except urllib.error.HTTPError as e:
            status, html = e.code, e.read().decode(errors="replace")
        if status >= 500:
            semak(False, f"EN {user} {h} -> {status}")
            continue
        sisa = sorted(t for t in TeksHalaman(html).teks if t in kamus and t not in bahasa_inggeris)
        semak('<html lang="en"' in html and not sisa, f"EN {user} {h}: all texts in English" + (f", still BM: {sisa[:5]}" if sisa else ""))
    with b.opener.open(WEB + "/bahasa/ms?kembali=/awam") as r:
        r.read()


def pertama(senarai, *kunci):
    for x in senarai if isinstance(senarai, list) else []:
        for k in kunci:
            if x.get(k) is not None:
                return x[k]
    return None


def main():
    pemantau = token_klien("pmhs-pemantau-ujian", "pmhs-pemantau-dev-secret")

    # Detail pages: pick real ids from the demo data.
    _, laluan = minta("GET", f"{API}/api/bas/laluan", pemantau)
    _, perjalanan = minta("GET", f"{API}/api/bas/perjalanan", pemantau)
    _, tuntutan = minta("GET", f"{API}/api/dana/tuntutan", pemantau)
    _, pemandu = minta("GET", f"{API}/api/pemandu", pemantau)
    _, aduan = minta("GET", f"{API}/api/aduan", token_klien("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret"))
    pemandu = pemandu.get("pemandu", []) if isinstance(pemandu, dict) else pemandu
    aduan = aduan.get("aduan", []) if isinstance(aduan, dict) else aduan
    butiran = []
    if (i := pertama(laluan, "id")) is not None:
        butiran.append(f"/bas/laluan/{i}")
    if (i := pertama(perjalanan, "id")) is not None:
        butiran += [f"/bas/perjalanan/{i}", f"/perancang/perjalanan/{i}"]
    if (i := pertama(tuntutan, "id")) is not None:
        butiran.append(f"/dana/tuntutan/{i}")
    if (i := pertama(pemandu, "id")) is not None:
        butiran += [f"/pemandu/{i}", f"/pemandu/{i}/kad"]
    if (i := pertama(aduan, "id")) is not None:
        butiran.append(f"/aduan/{i}")
    _, amaran = minta("GET", f"{API}/api/amaran?semua=true&had=5", pemantau)
    if (i := pertama(amaran, "id")) is not None:
        butiran.append(f"/pembantu-ai/insiden/{i}")
    semak(len(butiran) >= 6, f"detail pages found from demo data: {len(butiran)}")
    semak(any(b.startswith("/pembantu-ai/insiden/") for b in butiran), "an alert exists for the AI incident page")

    print("--- public pages")
    awam = Browser()
    for h in HALAMAN_AWAM:
        s = buka(awam, h)
        semak(s == 200, f"anonymous {h} -> {s}")

    print("--- content security policy")
    with urllib.request.urlopen(WEB + "/awam") as r:
        csp = r.headers.get("Content-Security-Policy", "")
        html = r.read().decode(errors="replace")
    semak("script-src 'self'" in csp and "unsafe-inline" not in csp.split("script-src")[1].split(";")[0], f"portal sends a strict script CSP: {csp[:80]}")
    semak("<script>" not in html and 'type="importmap"' not in html, "public page has no inline script")

    print("--- English portal (BM | EN switch)")
    import http.cookiejar
    balang = http.cookiejar.CookieJar()
    pembuka = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(balang))
    with pembuka.open(WEB + "/bahasa/en?kembali=/awam") as r:
        html = r.read().decode(errors="replace")
    semak('<html lang="en"' in html and "Public Portal" in html and "Make a complaint" in html, "EN switch shows the public portal in English")
    for h in ["/awam/aduan", "/awam/hubungi", "/awam/kategori-lesen"]:
        with pembuka.open(WEB + h) as r:
            semak(r.status == 200 and '<html lang="en"' in r.read().decode(errors="replace"), f"EN {h}")
    with pembuka.open(WEB + "/bahasa/ms?kembali=/awam") as r:
        html = r.read().decode(errors="replace")
    semak('<html lang="ms"' in html and "Buat aduan" in html, "BM switch returns to Malay")

    class TanpaUbahHala(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, *a, **k):
            return None

    try:
        urllib.request.build_opener(TanpaUbahHala).open(WEB + "/bahasa/en?kembali=//contoh.invalid/")
        ke = None
    except urllib.error.HTTPError as e:
        ke = e.headers.get("Location")
    semak(ke == "/", f"language switch never redirects off-site (Location: {ke})")

    print("--- anti-robot check on public forms")
    s, c = minta("GET", f"{WEB}/awam/cabaran")
    semak(s == 200 and c.get("aktif") is True and c.get("algorithm") == "SHA-256", f"portal relays the challenge ({s})")
    aduan = {"noPendaftaran": "BKK9", "kategori": "KELAKUAN", "keterangan": "Pemandu tidak menunggu penumpang warga emas duduk."}
    s, _ = minta("POST", f"{API}/api/awam/aduan", badan=aduan)
    semak(s == 400, f"complaint without the anti-robot proof is refused ({s})")
    b = bukti(API)
    s, r = minta("POST", f"{API}/api/awam/aduan", badan={**aduan, "bukti": b})
    semak(s == 201, f"complaint with a solved challenge is accepted ({s})")
    s, _ = minta("POST", f"{API}/api/awam/aduan", badan={**aduan, "bukti": b})
    semak(s == 400, f"the same proof cannot be used twice ({s})")

    print("--- portal pages per role")
    pelayar = {}
    for user in ["pentadbir", "bppp1", "operator1"]:
        b = pelayar[user] = log_masuk_portal(user)
        for h in HALAMAN_STATIK + butiran:
            s = buka(b, h)
            semak(s < 500, f"{user} {h} -> {s}")
        semak_inggeris(b, user, HALAMAN_STATIK + butiran)

    print("--- English exports and map data")
    b = pelayar["pentadbir"]
    b.opener.open(WEB + "/bahasa/en?kembali=/awam").read()
    kepala = b.opener.open(WEB + "/eksport?sumber=api/bas/laluan&format=csv&tajuk=Bus+routes").read().decode("utf-8-sig").splitlines()[0]
    semak("Company id" in kepala and "Number of stops" in kepala, f"EN export has English column headings: {kepala[:80]}")
    peta = json.loads(b.opener.open(WEB + "/peta-langsung/data").read())
    nama_mod = [m["nama"] for m in peta["mod"]]
    semak("Express bus" in nama_mod, f"EN live map data has English mode names: {nama_mod[:3]}")
    b.opener.open(WEB + "/bahasa/ms?kembali=/awam").read()
    peta = json.loads(b.opener.open(WEB + "/peta-langsung/data").read())
    semak("Bas ekspres" in [m["nama"] for m in peta["mod"]], "BM live map data keeps the Malay mode names")

    print("--- malformed input (400 from the API, portal drops bad query values)")
    adm = token_klien("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
    s, _ = minta("POST", f"{API}/api/pentadbiran/syarikat", adm, badan=None, borang=None)
    semak(s in (400, 415), f"API: POST without a body is refused, not a server error ({s})")
    s, _ = minta("GET", f"{API}/api/pemandu?carian=a%00b", adm)
    semak(s == 400, f"API: NUL character in a query value -> 400 ({s})")
    s, _ = minta("GET", f"{API}/api/teksi/perjalanan?dari=0001-01-01&hingga=0001-01-01", adm)
    semak(s == 400, f"API: date outside 1900-2199 -> 400 ({s})")
    s, _ = minta("GET", f"{API}/api/pentadbiran/log-eksport?halaman=2147483647", adm)
    semak(s == 200, f"API: very large page number is clamped ({s})")
    b = pelayar["pentadbir"]
    for h in ["/pemandu?halaman=abc", "/dana/laporan?tahun=x", "/amaran?semua=x", "/perancang/hentian?lat=NaN"]:
        try:
            with b.opener.open(WEB + h) as r:
                semak(r.status == 200 and "?" + h.split("?")[1] not in r.url, f"portal {h} opens without the bad value ({r.status} {r.url})")
        except urllib.error.HTTPError as e:
            semak(False, f"portal {h} -> {e.code}")
    s, halaman = minta("GET", f"{WEB}/tiada-halaman-ini")
    semak(s == 404 and "Halaman tidak dijumpai" in halaman, f"portal 404 page is in Bahasa Melayu ({s})")

    print("--- bulk CSV import through the portal (check, then import)")
    import re, uuid
    b = pelayar["pentadbir"]
    _, halaman = b.get(WEB + "/pentadbiran/import")
    token_af = re.search(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"', halaman).group(1)
    syk = "E2E-" + uuid.uuid4().hex[:6].upper()
    sempadan = "----pmhs" + uuid.uuid4().hex
    medan = {"__RequestVerificationToken": token_af, "jenis": "syarikat", "sedia": "LANGKAU"}
    badan = b"".join(f'--{sempadan}\r\nContent-Disposition: form-data; name="{k}"\r\n\r\n{v}\r\n'.encode() for k, v in medan.items())
    badan += (f'--{sempadan}\r\nContent-Disposition: form-data; name="fail"; filename="syarikat.csv"\r\nContent-Type: text/csv\r\n\r\n'
              f'id,nama,no_lesen\r\n{syk},Syarikat Import E2E,L-E2E\r\n\r\n--{sempadan}--\r\n').encode()
    with b.opener.open(urllib.request.Request(WEB + "/pentadbiran/data/import", badan,
                                              {"Content-Type": f"multipart/form-data; boundary={sempadan}"})) as r:
        url, halaman = r.geturl(), r.read().decode()
    semak("/pentadbiran/import?t=" in url and 'data-testid="hasil-semakan"' in halaman, f"portal check of a CSV shows the result ({url})")
    tok_admin = token_klien("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
    ada = lambda: any(x["id"] == syk for x in minta("GET", f"{API}/api/pentadbiran/syarikat", tok_admin)[1])  # noqa: E731
    semak(not ada(), "checking a file writes nothing")
    tindakan, tersembunyi = form(halaman[halaman.find('data-testid="hasil-semakan"'):])
    url, halaman = b.post(WEB + tindakan if tindakan.startswith("/") else tindakan, tersembunyi)
    semak("1 baharu" in urllib.parse.unquote(url) or "1 baharu" in halaman, f"portal import writes the checked file ({urllib.parse.unquote(url)[-80:]})")
    semak(ada(), "imported company exists in the API")

    print("--- saving forms and refusals (as a browser posts them)")
    b = pelayar["pentadbir"]

    def hantar_borang(laluan, nama, medan):
        """Opens a page and posts one of its forms with these fields added: (status, final address, page)."""
        with b.opener.open(WEB + laluan) as r:
            hal = r.read().decode()
        penanda = hal.find(f'name="_handler" value="{nama}"')
        mula = hal.rfind("<form", 0, penanda)
        _, tersembunyi = form(hal[mula:])
        try:
            with b.opener.open(WEB + laluan, urllib.parse.urlencode({**tersembunyi, **medan}).encode()) as r:
                return r.status, r.geturl(), r.read().decode()
        except urllib.error.HTTPError as e:
            return e.code, laluan, e.read().decode(errors="replace")

    kod = uuid.uuid4().hex[:6]
    pengguna = {"Borang.NamaPengguna": f"e2e.{kod}", "Borang.NamaPertama": "Ujian", "Borang.Emel": f"e2e.{kod}@pmhs.invalid",
                "Borang.PengendaliSyarikat": "true", "Borang.Aktif": "true"}
    s, _, hal = hantar_borang("/pentadbiran/pengguna/baru", "pengguna", pengguna)
    semak(s == 200 and 'data-testid="kata-laluan-sementara"' not in hal and 'class="notis ralat' in hal, f"user form: an operator without a company is refused with a message ({s})")
    s, _, hal = hantar_borang("/pentadbiran/pengguna/baru", "pengguna", {**pengguna, "Borang.SyarikatId": "SYK001"})
    semak(s == 200 and 'data-testid="kata-laluan-sementara"' in hal, f"user form creates an account and shows the temporary password ({s})")
    segi = json.dumps({"type": "Polygon", "coordinates": [[[101.6, 3.1], [101.7, 3.1], [101.7, 3.2], [101.6, 3.1]]]})
    s, url, _ = hantar_borang("/pentadbiran/zon", "zon", {"Borang.Nama": f"Zon E2E {kod}", "Borang.Jenis": "PEMANTAUAN", "Borang.GeoJson": segi})
    semak(s == 200 and "mesej=" in url, f"zone form saves with no mode and no day ticked, meaning all ({s} {url})")
    s, _, _ = hantar_borang("/pentadbiran/pengumuman", "pengumuman", {"Borang.Tajuk": f"Notis {kod}", "Borang.Isi": "Ujian E2E", "Borang.Aktif": "true"})
    with awam.opener.open(WEB + "/awam/hubungi") as r:
        semak(f"Notis {kod}" in r.read().decode(), "a new announcement is in the public strip at once")
    try:
        with pelayar["bppp1"].opener.open(WEB + "/pentadbiran/pengguna") as r:
            s, hal = r.status, r.read().decode()
    except urllib.error.HTTPError as e:
        s, hal = e.code, e.read().decode()
    semak(s == 403 and "Tiada kebenaran" in hal, f"a page outside the user's role answers 403 and says so ({s})")

    print("--- self-hosted basemap")
    s, gaya = minta("GET", f"{WEB}/peta/gaya.json")
    sumber = gaya.get("sources", {}) if isinstance(gaya, dict) else {}
    semak(s == 200 and gaya.get("version") == 8 and sumber, f"map style /peta/gaya.json loads without sign-in (status {s})")
    pmtiles = os.path.join(os.path.dirname(__file__), "..", "data", "peta", "malaysia.pmtiles")
    if os.path.exists(pmtiles):
        url = sumber.get("pmhs", {}).get("url", "")
        semak(url.startswith("pmtiles://"), f"style uses the local vector tiles when data/peta/malaysia.pmtiles exists ({url})")
        req = urllib.request.Request(url[len("pmtiles://"):], headers={"Range": "bytes=0-126"})
        with urllib.request.urlopen(req) as r:
            semak(r.status == 206 and r.read(7) == b"PMTiles", "portal serves the PMTiles file with range requests")
        s, _ = minta("GET", f"{WEB}/peta/fon/Noto%20Sans%20Regular/0-255.pbf")
        semak(s == 200, f"map font glyphs are served ({s})")
    else:
        semak("osm" in sumber, "without data/peta/malaysia.pmtiles the style falls back to raster tiles")

    print("--- export (CSV/Excel) and export log")
    b = pelayar["bppp1"]
    with b.opener.open(WEB + "/eksport?sumber=api/pemandu&format=csv&tajuk=Ujian%20e2e") as r:
        csv = r.read().decode("utf-8-sig")
        semak(r.status == 200 and "text/csv" in r.headers.get("Content-Type", ""), "officer downloads the driver list as CSV")
        semak(len(csv.splitlines()) >= 2, f"CSV has a header and rows ({len(csv.splitlines())} lines)")
    with b.opener.open(WEB + "/eksport?sumber=api/aduan&format=xlsx&tajuk=Ujian%20e2e") as r:
        semak(r.status == 200 and r.read(2) == b"PK", "officer downloads complaints as Excel (XLSX)")
    s = buka(b, "/eksport?sumber=https://contoh.com/x")
    semak(s == 400, f"export refuses a source outside the API ({s})")
    pentadbir = token_klien("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
    _, log = minta("GET", f"{API}/api/pentadbiran/log-eksport", pentadbir)
    rekod = log.get("rekod", []) if isinstance(log, dict) else []
    semak(any(r.get("tajuk") == "Ujian e2e" and r.get("format") == "CSV" for r in rekod), "export log records the CSV download")
    semak(any(r.get("tajuk") == "Ujian e2e" and r.get("format") == "XLSX" for r in rekod), "export log records the Excel download")

    print("--- read-access audit and job status")
    _, audit = minta("GET", f"{API}/api/pentadbiran/audit?tindakan=PEMANDU_DILIHAT", pentadbir)
    audit = audit.get("rekod", audit) if isinstance(audit, dict) else audit
    semak(isinstance(audit, list) and len(audit) > 0, "officer viewing a driver profile is in the audit trail")
    _, status = minta("GET", f"{API}/api/pentadbiran/status", pentadbir)
    kerja = status.get("kerja", []) if isinstance(status, dict) else []
    semak(len(kerja) >= 5, f"background jobs report their status ({len(kerja)} jobs)")
    terkini = {}
    for k in kerja:  # one row per job and process; judge each job by its most recent run
        if k["kod"] not in terkini or (k.get("mulaTerakhir") or "") > (terkini[k["kod"]].get("mulaTerakhir") or ""):
            terkini[k["kod"]] = k
    kerja_gagal = [k for k, v in terkini.items() if (v.get("gagalTerakhir") or "") > (v.get("berjayaTerakhir") or "")]
    semak(not kerja_gagal, f"no background job failing on its latest run: {kerja_gagal}")

    print("--- Pembantu AI (on-premise LLM)")
    b = pelayar["bppp1"]
    req = urllib.request.Request(WEB + "/pembantu-ai/data/sembang", json.dumps({"mesej": "Bagaimana rakaman hentaman berfungsi?"}).encode(),
                                 {"Content-Type": "application/json", "X-Pmhs-Ai": "1"})
    try:
        with b.opener.open(req, timeout=120) as r:
            jenis, badan = r.headers.get("Content-Type", ""), r.read().decode()
    except urllib.error.HTTPError as e:
        jenis, badan = "", f"HTTP {e.code}: {e.read().decode()[:300]}"
    semak(jenis.startswith("text/event-stream") and "event: tamat" in badan and "event: token" in badan,
          f"bppp1 chat answer streamed through the portal ({jenis}): {badan[:200]}")
    semak("Panduan ringkas modul PMHS 2.0 (bahagian " in badan, "chat answer cites the starter knowledge-base document")
    req = urllib.request.Request(WEB + "/pembantu-ai/data/sembang", json.dumps({"mesej": "tanpa pengepala"}).encode(), {"Content-Type": "application/json"})
    try:
        with b.opener.open(req) as r:
            s = r.status
    except urllib.error.HTTPError as e:
        s = e.code
    semak(s == 400, f"chat relay refuses a post without the X-Pmhs-Ai header ({s})")
    op = token_pemandu_dev.token_web("operator1", KATA)  # also used by the company isolation checks below
    s, st = minta("GET", f"{API}/api/ai/status", op)
    semak(s == 200 and st.get("kegunaan") == [], f"operator has no AI features by default: {st}")
    s, _ = minta("POST", f"{API}/api/ai/sembang", op, {"mesej": "Hai"})
    semak(s == 403, f"operator cannot use the officer chat by default ({s})")
    s, model = minta("GET", f"{API}/api/pentadbiran/ai/model", token_klien("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret"))
    semak(s == 200 and model.get("sedia"), f"admin sees the model server as ready: {model}")

    print("--- Tanya APAD (public chatbot)")
    awam = Browser()
    _, halaman = awam.get(WEB + "/awam")
    semak('id="tanya-apad"' in halaman, "public pages show the Tanya APAD button")
    req = urllib.request.Request(WEB + "/awam/sembang/data", json.dumps({"mesej": "Bila bas seterusnya di Hentian Bukit Bintang?", "bahasa": "ms"}).encode(),
                                 {"Content-Type": "application/json", "X-Pmhs-Sembang": "1"})
    try:
        with awam.opener.open(req, timeout=120) as r:
            jenis, badan = r.headers.get("Content-Type", ""), r.read().decode()
    except urllib.error.HTTPError as e:
        jenis, badan = "", f"HTTP {e.code}: {e.read().decode()[:300]}"
    semak(jenis.startswith("text/event-stream") and "event: tamat" in badan, f"anonymous chatbot answer streamed through the portal: {badan[:200]}")
    semak('"jenis":"KETIBAAN"' in badan, "chatbot used the live departure board for the named stop")
    req = urllib.request.Request(WEB + "/awam/sembang/data", json.dumps({"mesej": "tanpa pengepala"}).encode(), {"Content-Type": "application/json"})
    try:
        with awam.opener.open(req, timeout=30) as r:
            s = r.status
    except urllib.error.HTTPError as e:
        s = e.code
    semak(s == 400, f"public chatbot relay refuses requests without its header ({s})")

    print("--- company isolation (operator1 = SYK001)")
    # Reuse the operator1 token from the Pembantu AI checks: a second TOTP login seconds later would replay used codes and trip Keycloak's lockout.
    _, saya = minta("GET", f"{API}/api/saya", op)
    semak(saya.get("syarikatId") == "SYK001", f"operator1 token carries syarikat_id SYK001: {saya}")
    lain = lambda xs, k="syarikatId": [x for x in (xs if isinstance(xs, list) else []) if x.get(k) not in (None, "SYK001")]  # noqa: E731

    _, kenderaan = minta("GET", f"{API}/api/telematik/kedudukan-terkini", op)
    semak(not lain(kenderaan), "operator sees only own vehicles on the live map")
    s, peta = minta("GET", f"{API}/api/peta-langsung", op)
    semak(s == 200 and not lain(peta.get("kenderaan", []), "syarikat") and [x["kod"] for x in peta.get("syarikat", [])] == ["SYK001"],
          f"live tracking map snapshot holds only SYK001 (status {s})")
    # Fresh officer token: the one from the start may have expired during the page crawl.
    _, semua = minta("GET", f"{API}/api/telematik/kedudukan-terkini", token_klien("pmhs-pemantau-ujian", "pmhs-pemantau-dev-secret"))
    asing = [k["noPendaftaran"] for k in (semua if isinstance(semua, list) else []) if k.get("syarikatId") != "SYK001"]
    semak(bool(asing), "demo data has vehicles of other companies to probe the live map with")
    if asing:
        s, _ = minta("GET", f"{API}/api/peta-langsung/kenderaan/{asing[0]}", op)
        semak(s == 404, f"operator cannot open another company's vehicle {asing[0]} on the live map ({s})")
    for url in ["/api/bas/perjalanan", "/api/dana/tuntutan", "/api/aplikasi-pemandu/urus/sos", "/api/aplikasi-pemandu/urus/kesediaan",
                "/api/barangan/penghantaran", "/api/teksi/perjalanan", "/api/amaran?syarikat=SYK002",
                "/api/karbon/kenderaan?syarikat=SYK002", "/api/karbon/penyata?syarikat=SYK002"]:
        s, d = minta("GET", API + url, op)
        d = next((v for v in d.values() if isinstance(v, list)), []) if isinstance(d, dict) else d
        semak(s == 200 and not lain(d), f"operator list {url} has no other company's rows (status {s})")

    lain_perjalanan = lain(perjalanan)
    if lain_perjalanan:
        i = lain_perjalanan[0]["id"]
        s, _ = minta("GET", f"{API}/api/bas/perjalanan/{i}", op)
        semak(s in (403, 404), f"operator cannot open another company's bus trip {i} ({s})")
        s, _ = minta("POST", f"{API}/api/bas/perjalanan/{i}/batal", op, {"sebab": "ujian e2e"})
        semak(s in (403, 404), f"operator cannot cancel another company's bus trip {i} ({s})")
    lain_tuntutan = lain(tuntutan)
    if lain_tuntutan:
        i = lain_tuntutan[0]["id"]
        for kaedah, url in [("GET", f"/api/dana/tuntutan/{i}"), ("GET", f"/api/dana/tuntutan/{i}/csv"), ("POST", f"/api/dana/tuntutan/{i}/kira"),
                            ("POST", f"/api/dana/tuntutan/{i}/hantar")]:
            s, _ = minta(kaedah, API + url, op, {} if kaedah == "POST" else None)
            semak(s in (403, 404), f"operator {kaedah} {url} of another company -> {s}")
    lain_pemandu = lain(pemandu)
    if lain_pemandu:
        i = lain_pemandu[0]["id"]
        for url in [f"/api/pemandu/{i}/kad-qr.svg", f"/api/pengendali/pemandu/{i}", f"/api/aplikasi-pemandu/urus/mesej/{i}"]:
            s, d = minta("GET", API + url, op)
            semak(s in (403, 404) or d == [], f"operator GET {url} of another company's driver -> {s}")
    if asing:
        # Global search: the other company's vehicle is found by an officer but not by the operator.
        s, d = minta("GET", f"{API}/api/carian?q={asing[0]}", token_klien("pmhs-pemantau-ujian", "pmhs-pemantau-dev-secret"))
        semak(s == 200 and any(h["rujukan"] == asing[0] for k in d["kumpulan"] for h in k["hasil"]), f"officer search finds vehicle {asing[0]} ({s})")
        s, d = minta("GET", f"{API}/api/carian?q={asing[0]}", op)
        semak(s == 200 and not [h for k in d["kumpulan"] for h in k["hasil"] if h.get("syarikatId") not in (None, "SYK001")],
              f"operator search for {asing[0]} shows no other company's records ({s})")
    for url in ["/api/pentadbiran/ping", "/api/pemandu", "/api/aduan", "/api/luaran/v1/syarikat/SYK002/prestasi"]:
        s, _ = minta("GET", API + url, op)
        semak(s == 403, f"operator forbidden on {url} ({s})")

    print("--- driver-app client tokens")
    t = token_pemandu_dev.token("pentadbir", KATA)["access_token"]
    s, saya = minta("GET", f"{API}/api/saya", t)
    semak(s == 200 and saya.get("peranan") == [], f"admin signing in through the driver-app client gets no staff roles: {saya}")
    s, _ = minta("GET", f"{API}/api/pentadbiran/ping", t)
    semak(s == 403, f"driver-app client token cannot call the admin API ({s})")

    print()
    if gagal:
        print(f"{len(gagal)} check(s) failed:")
        for g in gagal:
            print("  - " + g)
        sys.exit(1)
    print("Full end-to-end test passed")


if __name__ == "__main__":
    main()
