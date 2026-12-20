#!/usr/bin/env python3
"""Demo data for the Journey Planner and the driver app (Phase 2 Q3), standard library only.

Adds a second Kuala Lumpur bus route (T200 KL Sentral - Titiwangsa) that meets T100 at Pasar Seni and Masjid Jamek,
extra T100 departures so a transfer journey exists, a live T200 bus running 4 minutes late, wheelchair-accessible
stops, places for search (landmarks) and for drivers (R&R, fuel, food, hospitals), a route diversion notice in
BM and English, and for driver 880512145523 (Ahmad Faizal): a failed vehicle check and a passed health check
(signed), a message thread with APAD, an SOS (one handled, one open) and some earlier points.
Place coordinates are approximate and for demonstration only.

Usage: python3 scripts/data_demo_jp_apl.py   (after data_demo_pdp.py and data_demo_bas_brg.py on a fresh database)
Needs Keycloak (dev realm), Pmhs.Api and the database container running on their default ports.
"""
import base64, datetime as dt, json, math, os, struct, subprocess, sys, urllib.error, urllib.parse, urllib.request, uuid, zlib

sys.path.insert(0, os.path.dirname(__file__))
from token_pemandu_dev import token as token_pemandu  # noqa: E402

API = "http://localhost:5100"
KC = "http://localhost:8080/realms/pmhs/protocol/openid-connect/token"
MYT = dt.timezone(dt.timedelta(hours=8))


def token(client, secret):
    body = urllib.parse.urlencode({"grant_type": "client_credentials", "client_id": client, "client_secret": secret}).encode()
    with urllib.request.urlopen(KC, body) as r:
        return json.load(r)["access_token"]


def call(method, path, tok=None, data=None):
    req = urllib.request.Request(API + path, method=method, data=None if data is None else json.dumps(data).encode())
    req.add_header("Content-Type", "application/json")
    if tok:
        req.add_header("Authorization", f"Bearer {tok}")
    try:
        with urllib.request.urlopen(req) as r:
            text = r.read().decode()
            return r.status, (json.loads(text) if text else None)
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode()


def iso(t):
    return t.astimezone(dt.timezone.utc).isoformat().replace("+00:00", "Z")


admin = token("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
pemantau = token("pmhs-pemantau-ujian", "pmhs-pemantau-dev-secret")
tele = token("pmhs-telematik-ujian", "pmhs-telematik-dev-secret")
kini = dt.datetime.now(dt.timezone.utc).replace(microsecond=0)
hari_ini = kini.astimezone(MYT).date()


def jejak(no, sid, titik, mula):
    """titik: [(lat, lon, minit_dari_mula)]; GPS every 30 s up to now, 1 min dwell at each stop (as data_demo_bas_brg.py)."""
    out, t = [], mula - dt.timedelta(minutes=3)
    while t < mula:
        out.append((t, titik[0][0], titik[0][1], 0.0))
        t += dt.timedelta(seconds=30)
    for (a_lat, a_lon, a_m), (b_lat, b_lon, b_m) in zip(titik, titik[1:]):
        t0, t1 = mula + dt.timedelta(minutes=a_m + 1 if a_m else 0), mula + dt.timedelta(minutes=b_m)
        while t < t1 + dt.timedelta(minutes=1):
            f = min(max((t - t0).total_seconds() / (t1 - t0).total_seconds(), 0), 1)
            out.append((t, a_lat + (b_lat - a_lat) * f, a_lon + (b_lon - a_lon) * f, 0.0 if f in (0, 1) else 24.0))
            t += dt.timedelta(seconds=30)
    data = [{"masa": iso(t), "noPendaftaran": no, "syarikatId": sid, "latitud": round(la, 6), "longitud": round(lo, 6), "kelajuanKmj": v,
             "arahDarjah": None, "statusEnjin": "ON"} for t, la, lo, v in out if t <= kini]
    print("jejak", no, len(data), "titik", call("POST", "/api/telematik/kedudukan", tele, data)[0])


def minit(t):
    return t.replace(second=0)


# ---- vehicle for the live T200 trip ----
d = {"noPendaftaran": "BKK11", "syarikatId": "SYK002", "modKod": "BAS_HENTI", "hadLajuKmj": None, "aktif": True, "kategoriPermit": "BB",
     "noPermit": "BB-0000011", "permitLuput": (hari_ini + dt.timedelta(days=365)).isoformat(), "kapasitiPenumpang": 60, "btmKg": 11000,
     "bdmKg": 16000, "puspakomLuput": (hari_ini + dt.timedelta(days=100)).isoformat(), "puspakomKeputusan": "LULUS"}
print("kenderaan BKK11", call("POST", "/api/pentadbiran/kenderaan", admin, d)[0])

# ---- stops (new ones, and wheelchair access on some) ----
hentian = [
    ("KL-SEN", "Hentian KL Sentral", "TERMINAL", 3.13400, 101.68650, 80, True),
    ("KL-CKT", "Hentian Chow Kit", "HENTIAN", 3.16400, 101.69850, 50, False),
    ("KL-TTW", "Hentian Titiwangsa", "HENTIAN", 3.17350, 101.69550, 50, True),
]
sedia = {h["kod"]: h for h in call("GET", "/api/bas/hentian", admin)[1]}
for kod, nama, jenis, lat, lon, r, oku in hentian:
    d = {"kod": kod, "nama": nama, "jenis": jenis, "latitud": lat, "longitud": lon, "radiusM": r, "aktif": True, "mesraOku": oku}
    s = call("PUT", f"/api/bas/hentian/{sedia[kod]['id']}", admin, d)[0] if kod in sedia else call("POST", "/api/bas/hentian", admin, d)[0]
    print("hentian", kod, s)
for kod in ("KL-MJK", "KL-KLC", "TBS-01"):
    h = sedia[kod]
    d = {"kod": kod, "nama": h["nama"], "jenis": h["jenis"], "latitud": h["latitud"], "longitud": h["longitud"], "radiusM": h["radiusM"],
         "aktif": True, "mesraOku": True}
    print("mesra OKU", kod, call("PUT", f"/api/bas/hentian/{h['id']}", admin, d)[0])
koord = {h["kod"]: (h["latitud"], h["longitud"]) for h in call("GET", "/api/bas/hentian", admin)[1]}


# ---- routes ----
def laluan(sid, kod, nama, kat, urutan, jadual):
    ada = {l["kod"]: l["id"] for l in call("GET", f"/api/bas/laluan?syarikat={sid}", admin)[1]}
    if kod in ada:
        lid = ada[kod]
    else:
        lid = call("POST", "/api/bas/laluan", admin, {"syarikatId": sid, "kod": kod, "nama": nama, "kategoriPermit": kat, "bentukGeoJson": None,
                                                     "aktif": True})[1]["id"]
    if urutan:
        print("laluan", kod, call("PUT", f"/api/bas/laluan/{lid}/hentian", admin, [{"kodHentian": h, "minitDariMula": m} for h, m in urutan])[0])
    sedia_j = {j["kod"]: j["id"] for j in call("GET", f"/api/bas/laluan/{lid}", admin)[1]["jadual"]}
    for jkod, bertolak, no in jadual:
        d = {"kod": jkod, "masaBertolak": bertolak.astimezone(MYT).strftime("%H:%M"), "hari": [1, 2, 3, 4, 5, 6, 7],
             "sahDari": (hari_ini - dt.timedelta(days=30)).isoformat(), "sahHingga": None, "noPendaftaranLalai": no, "aktif": True}
        s = call("PUT", f"/api/bas/jadual/{sedia_j[jkod]}", admin, d) if jkod in sedia_j else call("POST", f"/api/bas/laluan/{lid}/jadual", admin, d)
        print("  jadual", jkod, d["masaBertolak"], s[0])


t200_hidup = minit(kini - dt.timedelta(minutes=10))
t200 = [("T200-L", t200_hidup, "BKK11")] + [(f"T200-{i:02d}", minit(kini + dt.timedelta(minutes=5 + 15 * i)), None) for i in range(10)]
laluan("SYK002", "T200", "KL Sentral - Pasar Seni - Masjid Jamek - Titiwangsa", "BB",
       [("KL-SEN", 0), ("KL-PSN", 6), ("KL-MJK", 11), ("KL-CKT", 18), ("KL-TTW", 25)], t200)
laluan("SYK002", "T100", None, None, None, [(f"T100-{c}", minit(kini + dt.timedelta(minutes=m)), None)
                                              for c, m in (("E", 15), ("F", 30), ("G", 45), ("H", 75), ("I", 105), ("J", 135))])
print("jana", call("POST", f"/api/bas/perjalanan/jana?tarikh={hari_ini.isoformat()}", admin)[0])

# Live T200 bus: left 4 minutes late, now between Pasar Seni and Masjid Jamek.
k = lambda kod, m: (*koord[kod], m)
jejak("BKK11", "SYK002", [k("KL-SEN", 0), k("KL-PSN", 6), k("KL-MJK", 11), k("KL-CKT", 18), k("KL-TTW", 25)], t200_hidup + dt.timedelta(minutes=4))

# ---- places ----
poi = [
    ("Menara Kuala Lumpur", "TARIKAN_PELANCONG", 3.15280, 101.70380, "Jalan Puncak, Kuala Lumpur"),
    ("Muzium Negara", "TARIKAN_PELANCONG", 3.13750, 101.68730, "Jalan Damansara, Kuala Lumpur"),
    ("Dataran Merdeka", "TARIKAN_PELANCONG", 3.14780, 101.69370, "Jalan Raja, Kuala Lumpur"),
    ("Suria KLCC", "PUSAT_BELI_BELAH", 3.15790, 101.71160, "Jalan Ampang, Kuala Lumpur"),
    ("Hospital Kuala Lumpur", "HOSPITAL", 3.17150, 101.70200, "Jalan Pahang, Kuala Lumpur"),
    ("Stesen minyak Jalan Tun Razak", "STESEN_MINYAK", 3.16000, 101.71900, "Jalan Tun Razak, Kuala Lumpur"),
    ("Medan selera Chow Kit", "TEMPAT_MAKAN", 3.16450, 101.69800, "Jalan Raja Bot, Kuala Lumpur"),
    ("Hentian rehat Seremban", "RNR", 2.77030, 101.89580, "Lebuhraya Utara-Selatan arah selatan"),
    ("Hospital Tuanku Ja'afar Seremban", "HOSPITAL", 2.71100, 101.94400, "Jalan Rasah, Seremban"),
    ("Hentian rehat Ayer Keroh", "RNR", 2.27250, 102.28500, "Lebuhraya Utara-Selatan, Melaka"),
]
ada = {p["nama"]: p["id"] for p in call("GET", "/api/jp/urus/poi", admin)[1]}
for nama, kat, lat, lon, alamat in poi:
    d = {"nama": nama, "kategori": kat, "latitud": lat, "longitud": lon, "alamat": alamat, "aktif": True}
    s = call("PUT", f"/api/jp/urus/poi/{ada[nama]}", admin, d)[0] if nama in ada else call("POST", "/api/jp/urus/poi", admin, d)[0]
    print("poi", nama, s)

# ---- notice ----
if not any(n["tajuk"].startswith("Lencongan T100") for n in call("GET", "/api/jp/urus/notis", admin)[1]):
    print("notis", call("POST", "/api/jp/urus/notis", admin, {
        "jenis": "PERUBAHAN_LALUAN", "kodLaluan": "T100", "mula": iso(kini - dt.timedelta(hours=1)), "tamat": iso(kini + dt.timedelta(days=2)),
        "tajuk": "Lencongan T100 di Jalan Ampang",
        "isi": "Kerja menaik taraf jalan. Bas T100 melencong melalui Jalan Sultan Ismail; hentian KLCC dipindahkan 150 m ke pintu masuk Jalan Ampang.",
        "tajukEn": "T100 diversion at Jalan Ampang",
        "isiEn": "Road upgrading works. T100 is diverted via Jalan Sultan Ismail; the KLCC stop has moved 150 m to the Jalan Ampang entrance.",
    })[0])


# ---- driver app: Ahmad Faizal (880512145523) ----
def png_tandatangan(w=300, h=100):
    """White PNG with a dark signature-like curve (greyscale, no libraries)."""
    px = [[255] * w for _ in range(h)]
    for i in range(2000):
        x = 20 + i * (w - 40) / 2000
        y = h / 2 + 22 * math.sin(x / 13) * math.cos(x / 41) + 8 * math.sin(x / 5)
        for dy in (-1, 0, 1):
            px[int(y) + dy][int(x)] = 20
    raw = b"".join(b"\x00" + bytes(r) for r in px)
    chunk = lambda t, d: struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xFFFFFFFF)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 0, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b"")


sig = base64.b64encode(png_tandatangan()).decode()
pemandu = token_pemandu()["access_token"]
APL = "/api/aplikasi-pemandu/v1"
item = call("GET", f"{APL}/semakan/item", pemandu)[1]
lokasi = {"latitud": 3.0766, "longitud": 101.7111}
k_item = [{"kod": i["kod"], "ok": i["kod"] != "TAYAR", "catatan": "Tayar belakang kiri haus" if i["kod"] == "TAYAR" else None} for i in item["kenderaan"]]
print("semakan kenderaan", call("POST", f"{APL}/semakan", pemandu, {"uuidKlien": str(uuid.uuid4()), "jenis": "KENDERAAN", "masaKlien": iso(kini - dt.timedelta(minutes=95)),
                                                                     "item": k_item, "tandatanganPng": sig, **lokasi}))
p_item = [{"kod": i["kod"], "ok": True} for i in item["pemandu"]]
print("semakan pemandu", call("POST", f"{APL}/semakan", pemandu, {"uuidKlien": str(uuid.uuid4()), "jenis": "PEMANDU", "masaKlien": iso(kini - dt.timedelta(minutes=93)),
                                                                   "item": p_item, "tandatanganPng": sig, **lokasi}))
print("mesej", call("POST", f"{APL}/mesej", pemandu, {"uuidKlien": str(uuid.uuid4()), "isi": "Tayar belakang kiri WXY1234 haus. Mohon arahan sebelum bertolak."})[0])
pid = next(b["pemanduId"] for b in call("GET", "/api/aplikasi-pemandu/urus/mesej", pemantau)[1] if b["namaPemandu"].startswith("Ahmad"))
print("balas", call("POST", f"/api/aplikasi-pemandu/urus/mesej/{pid}", pemantau,
                    {"isi": "Diterima. Sila tukar tayar di depoh TBS dahulu; perjalanan E1 seterusnya guna bas gantian."})[0])
print("mesej", call("POST", f"{APL}/mesej", pemandu, {"uuidKlien": str(uuid.uuid4()), "isi": "Baik, tayar sudah ditukar. Sedia bertolak."})[0])
s1 = call("POST", f"{APL}/sos", pemandu, {"uuidKlien": str(uuid.uuid4()), "masaKlien": iso(kini - dt.timedelta(minutes=50)), "latitud": 2.9101, "longitud": 101.8312,
                                          "catatan": "Penumpang pengsan"})
print("sos 1", s1[0])
sos = call("GET", "/api/aplikasi-pemandu/urus/sos", pemantau)[1]
if sos:
    print("tangani", call("POST", f"/api/aplikasi-pemandu/urus/sos/{sos[0]['id']}/tangani", pemantau,
                          {"tindakan": "Ambulans dihubungi (999). Penumpang dihantar ke Hospital Tuanku Ja'afar."})[0])
print("sos 2", call("POST", f"{APL}/sos", pemandu, {"uuidKlien": str(uuid.uuid4()), "masaKlien": iso(kini - dt.timedelta(minutes=3)), "latitud": 2.6512,
                                                    "longitud": 102.0405})[0])

# Earlier points (DEMO ONLY: written straight into the database, as the daily job only scores yesterday).
# The IC lookup needs the encryption key of the dev database (appsettings.Development.json, Kripto:KunciKp).
sql = "SET pmhs.kunci_kp TO 'kunci-no-kp-dev-only-0123456789abcdef';\n" + "".join(f"""INSERT INTO apl.mata_ganjaran (pemandu_id, tarikh, sebab, mata, butiran)
SELECT id, DATE '{(hari_ini - dt.timedelta(days=n)).isoformat()}', '{s}', {m}, {b} FROM pemandu.pemandu WHERE no_kp_indeks = pemandu.kp_indeks('880512145523') ON CONFLICT DO NOTHING;
""" for n, s, m, b in [(1, "HARI_TANPA_AMARAN", 10, "NULL"), (1, "PERJALANAN_TEPAT", 4, "'2 perjalanan tepat masa'"), (2, "HARI_TANPA_AMARAN", 10, "NULL"),
                       (2, "SEMAKAN_LENGKAP", 5, "NULL"), (3, "PERJALANAN_TEPAT", 2, "'1 perjalanan tepat masa'")])
r = subprocess.run(["docker", "exec", "-i", "pmhs-postgres-1", "psql", "-U", "pmhs", "-d", "pmhs", "-q"], input=sql, text=True, capture_output=True)
print("mata", r.returncode, r.stderr.strip()[:200])
print("Selesai. Lihat /perancang, /perancang/hentian, /perancang/urus dan /aplikasi-pemandu di portal.")
