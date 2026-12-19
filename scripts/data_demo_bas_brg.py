#!/usr/bin/env python3
"""Demo data for Mod Bas (SF-BAS) and Mod Barangan (SF-BRG), standard library only.

Creates bus stops, two routes with BOP timetables, GPS tracks that make today's trips come out as
completed / not run / late and still running, ETM passenger counts, a goods operator with three lorries
(valid, expired PUSPAKOM + overloaded, permit nearly expired), deliveries and two goods restricted zones
(heavy lorries in central KL on weekday mornings, dangerous goods near Klang). Times are relative to now,
so run it on a fresh database (or accept that earlier trips keep their old results).

Usage: python3 scripts/data_demo_bas_brg.py   (after scripts/data_demo_pdp.py, so drivers are assigned)
Needs Keycloak (dev realm) and Pmhs.Api running on their default ports. Trip results appear after the
next evaluation round (ModBas:SelangSaat, default 60 s).
"""
import datetime as dt, json, math, urllib.error, urllib.parse, urllib.request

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


def upsert(path_post, path_put, tok, data):
    s, b = call("POST", path_post, tok, data)
    if s == 409 or (s == 400 and ("wujud" in str(b) or "sudah" in str(b))):
        s, b = call("PUT", path_put, tok, data)
    return s, b


admin = token("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
tele = token("pmhs-telematik-ujian", "pmhs-telematik-dev-secret")
kini = dt.datetime.now(dt.timezone.utc).replace(microsecond=0)
hari_ini = kini.astimezone(MYT).date()


def iso(t):
    return t.astimezone(dt.timezone.utc).isoformat().replace("+00:00", "Z")


# ---- companies and vehicles ----
for sid, nama, lesen in [("SYK001", "Ekspres Utara Sdn Bhd", "LPKP-12345"), ("SYK002", "Bas Lembah Klang Bhd", "LPKP-67890"),
                         ("SYK003", "Logistik Pantas Sdn Bhd", "LPKP-24680")]:
    call("POST", "/api/pentadbiran/syarikat", admin, {"id": sid, "nama": nama, "noLesen": lesen, "aktif": True})

setahun = (hari_ini + dt.timedelta(days=365)).isoformat()
kenderaan = [
    # no, company, mode, permit, permit no, permit expiry, seats, BTM, BDM, PUSPAKOM expiry, result
    ("WXY1234", "SYK001", "BAS_EKSPRES", "BE", "BE-0001234", setahun, 44, 12500, 18000, (hari_ini + dt.timedelta(days=150)).isoformat(), "LULUS"),
    ("BKK9", "SYK002", "BAS_HENTI", "BB", "BB-0000009", setahun, 60, 11000, 16000, (hari_ini + dt.timedelta(days=90)).isoformat(), "LULUS"),
    ("BKK10", "SYK002", "BAS_HENTI", "BB", "BB-0000010", setahun, 60, 11000, 16000, (hari_ini + dt.timedelta(days=12)).isoformat(), "LULUS"),
    ("BLT2025", "SYK003", "BARANGAN", "LA", "LA-0002025", setahun, None, 9000, 25000, (hari_ini + dt.timedelta(days=120)).isoformat(), "LULUS"),
    ("BLT2031", "SYK003", "BARANGAN", "LA", "LA-0002031", setahun, None, 9000, 25000, (hari_ini - dt.timedelta(days=19)).isoformat(), "LULUS"),
    ("BLT2042", "SYK003", "BARANGAN", "LC", "LC-0002042", (hari_ini + dt.timedelta(days=20)).isoformat(), None, 3500, 7500,
     (hari_ini + dt.timedelta(days=200)).isoformat(), "LULUS"),
]
for no, sid, mod, kat, noper, luput, kap, btm, bdm, pusp, kep in kenderaan:
    d = {"noPendaftaran": no, "syarikatId": sid, "modKod": mod, "hadLajuKmj": None, "aktif": True, "kategoriPermit": kat,
         "noPermit": noper, "permitLuput": luput, "kapasitiPenumpang": kap, "btmKg": btm, "bdmKg": bdm, "puspakomLuput": pusp,
         "puspakomKeputusan": kep}
    print("kenderaan", no, upsert("/api/pentadbiran/kenderaan", f"/api/pentadbiran/kenderaan/{no}", admin, d)[0])

# ---- stops ----
hentian = [
    ("TBS-01", "Terminal Bersepadu Selatan", "TERMINAL", 3.07660, 101.71110, 150),
    ("SRB-01", "Terminal One Seremban", "TERMINAL", 2.72060, 101.93850, 150),
    ("MLK-01", "Melaka Sentral", "TERMINAL", 2.21310, 102.24750, 150),
    ("KL-PSN", "Hentian Pasar Seni", "HENTIAN", 3.14240, 101.69570, 50),
    ("KL-MJK", "Hentian Masjid Jamek", "HENTIAN", 3.14940, 101.69640, 50),
    ("KL-KLC", "Hentian KLCC", "HENTIAN", 3.15790, 101.71230, 50),
    ("KL-BBT", "Hentian Bukit Bintang", "HENTIAN", 3.14660, 101.71100, 50),
]
sedia = {h["kod"]: h["id"] for h in call("GET", "/api/bas/hentian", admin)[1]}
koord = {}
for kod, nama, jenis, lat, lon, r in hentian:
    d = {"kod": kod, "nama": nama, "jenis": jenis, "latitud": lat, "longitud": lon, "radiusM": r, "aktif": True}
    s = call("PUT", f"/api/bas/hentian/{sedia[kod]}", admin, d)[0] if kod in sedia else call("POST", "/api/bas/hentian", admin, d)[0]
    koord[kod] = (lat, lon)
print("hentian", len(hentian))


# ---- routes, stop sequences, BOP ----
def laluan(sid, kod, nama, kat, urutan, jadual):
    ada = {l["kod"]: l["id"] for l in call("GET", f"/api/bas/laluan?syarikat={sid}", admin)[1]}
    if kod in ada:
        lid = ada[kod]
    else:
        s, b = call("POST", "/api/bas/laluan", admin, {"syarikatId": sid, "kod": kod, "nama": nama, "kategoriPermit": kat, "bentukGeoJson": None, "aktif": True})
        lid = b["id"]
    print("laluan", kod, call("PUT", f"/api/bas/laluan/{lid}/hentian", admin, [{"kodHentian": h, "minitDariMula": m} for h, m in urutan])[0])
    sedia_j = {j["kod"]: j["id"] for j in call("GET", f"/api/bas/laluan/{lid}", admin)[1]["jadual"]}
    for jkod, bertolak, no in jadual:
        d = {"kod": jkod, "masaBertolak": bertolak.astimezone(MYT).strftime("%H:%M"), "hari": [1, 2, 3, 4, 5, 6, 7], "sahDari": (hari_ini - dt.timedelta(days=30)).isoformat(),
             "sahHingga": None, "noPendaftaranLalai": no, "aktif": True}
        s = call("PUT", f"/api/bas/jadual/{sedia_j[jkod]}", admin, d) if jkod in sedia_j else call("POST", f"/api/bas/laluan/{lid}/jadual", admin, d)
        print("  jadual", jkod, d["masaBertolak"], s[0])
    return lid


def minit(t):
    return t.replace(second=0)


e1_mula = minit(kini - dt.timedelta(minutes=70))
t_j1, t_j2, t_j3, t_j4 = (minit(kini - dt.timedelta(minutes=m)) for m in (75, 45, 12, -60))
laluan("SYK001", "E1", "TBS - Seremban - Melaka Sentral (Ekspres)", "BE", [("TBS-01", 0), ("SRB-01", 60), ("MLK-01", 130)],
       [("E1-A", e1_mula, "WXY1234")])
laluan("SYK002", "T100", "Pasar Seni - KLCC - Bukit Bintang", "BB", [("KL-PSN", 0), ("KL-MJK", 5), ("KL-KLC", 15), ("KL-BBT", 25)],
       [("T100-A", t_j1, "BKK9"), ("T100-B", t_j2, None), ("T100-C", t_j3, "BKK10"), ("T100-D", t_j4, "BKK9")])
print("jana", call("POST", f"/api/bas/perjalanan/jana?tarikh={hari_ini.isoformat()}", admin))


# ---- GPS tracks ----
def jarak_km(a, b):
    la1, lo1, la2, lo2 = map(math.radians, (*a, *b))
    h = math.sin((la2 - la1) / 2) ** 2 + math.cos(la1) * math.cos(la2) * math.sin((lo2 - lo1) / 2) ** 2
    return 12742 * math.asin(math.sqrt(h))


def jejak(no, sid, titik, mula, hingga=None, langkah=30):
    """titik: [(lat, lon, minit_dari_mula)]; dwells 4 min at the first point and 1 min at each later one; stops at `hingga`."""
    hingga = hingga or kini
    out, t = [], mula - dt.timedelta(minutes=4)
    while t < mula:
        out.append((t, titik[0][0], titik[0][1], 0.0))
        t += dt.timedelta(seconds=langkah)
    for (a_lat, a_lon, a_m), (b_lat, b_lon, b_m) in zip(titik, titik[1:]):
        t0, t1 = mula + dt.timedelta(minutes=a_m + 1 if a_m else 0), mula + dt.timedelta(minutes=b_m)
        laju = jarak_km((a_lat, a_lon), (b_lat, b_lon)) / max((t1 - t0).total_seconds() / 3600, 1e-6)
        while t < t1:
            f = min(max((t - t0).total_seconds() / (t1 - t0).total_seconds(), 0), 1)
            out.append((t, a_lat + (b_lat - a_lat) * f, a_lon + (b_lon - a_lon) * f, 0.0 if f == 0 else laju))
            t += dt.timedelta(seconds=langkah)
        tamat_henti = t1 + dt.timedelta(minutes=1)
        while t < tamat_henti:
            out.append((t, b_lat, b_lon, 0.0))
            t += dt.timedelta(seconds=langkah)
    out = [o for o in out if o[0] <= hingga]
    data = [{"masa": iso(t), "noPendaftaran": no, "syarikatId": sid, "latitud": round(la, 6), "longitud": round(lo, 6),
             "kelajuanKmj": round(v, 1), "arahDarjah": None, "statusEnjin": "ON"} for t, la, lo, v in out]
    for i in range(0, len(data), 500):
        s = call("POST", "/api/telematik/kedudukan", tele, data[i:i + 500])[0]
    print("jejak", no, len(data), "titik", s)


def k(kod, m):
    return (*koord[kod], m)


# E1: left 2 min late, through Seremban, now on the way to Melaka.
jejak("WXY1234", "SYK001", [k("TBS-01", 0), k("SRB-01", 60), k("MLK-01", 130)], e1_mula + dt.timedelta(minutes=2))
# T100-A: on time, every stop, finished. T100-B: never ran (no bus). T100-C: left 6 min late, between KLCC and Bukit Bintang soon.
bandar = [k("KL-PSN", 0), k("KL-MJK", 5), k("KL-KLC", 15), k("KL-BBT", 25)]
jejak("BKK9", "SYK002", bandar, t_j1, t_j1 + dt.timedelta(minutes=30))
jejak("BKK10", "SYK002", bandar, t_j3 + dt.timedelta(minutes=6))

# ETM passenger counts (in increments, as a ticket machine would send them).
for no, t, pax, sen in [("BKK9", t_j1 + dt.timedelta(minutes=3), 18, 3600), ("BKK9", t_j1 + dt.timedelta(minutes=16), 11, 2200),
                        ("WXY1234", e1_mula + dt.timedelta(minutes=1), 31, 105400)]:
    print("etm", no, call("POST", "/api/bas/penumpang", tele, [{"noPendaftaran": no, "masa": iso(t), "penumpang": pax, "kutipanTambangSen": sen}]))

# ---- goods: restricted zones ----
kotak = lambda la, lo, d: json.dumps({"type": "Polygon", "coordinates": [[[lo - d, la - d], [lo + d, la - d], [lo + d, la + d], [lo - d, la + d], [lo - d, la - d]]]})
port, bentong = (3.00050, 101.39290), (3.52260, 101.90930)
tengah = (port[0] + 0.4 * (bentong[0] - port[0]), port[1] + 0.4 * (bentong[1] - port[1]))
zon_ada = {z["nama"] for z in call("GET", "/api/pentadbiran/zon", admin)[1]}
for z in [
    {"nama": "Larangan lori berat pusat bandar KL (pagi hari bekerja)", "jenis": "LARANGAN", "modKod": ["BARANGAN"], "hadLajuKmj": None,
     "geoJson": kotak(3.1500, 101.7000, 0.025), "aktif": True, "bdmMinimumKg": 7500, "waktuMula": "07:00", "waktuTamat": "10:00", "hari": [1, 2, 3, 4, 5]},
    {"nama": "Larangan muatan berbahaya Bukit Raja", "jenis": "LARANGAN", "modKod": ["BARANGAN"], "hadLajuKmj": None,
     "geoJson": kotak(*tengah, 0.02), "aktif": True, "muatanBerbahayaSahaja": True},
]:
    if z["nama"] not in zon_ada:
        print("zon", z["nama"], call("POST", "/api/pentadbiran/zon", admin, z)[0])

# ---- goods: deliveries ----
shah_alam, ipoh = (3.07330, 101.51850), (4.59750, 101.09010)
aktif = {p["noPendaftaran"] for p in call("GET", "/api/barangan/penghantaran", admin)[1] if p["status"] in ("DIRANCANG", "DALAM_PERJALANAN")}
penghantaran = [
    ("BLT2025", "BERBAHAYA", 15000, "Petrol RON95", "UN1203", "Depot Pelabuhan Klang", port, "Stesen minyak Bentong", bentong, 55, 95),
    ("BLT2031", "AM", 18000, "Simen berbungkus", None, "Gudang Shah Alam", shah_alam, "Tapak bina Ipoh", ipoh, 20, 170),
    ("BLT2042", "MUDAH_ROSAK", 2000, "Ikan sejuk beku", None, "Kompleks LKIM Pulau Indah", (2.9440, 101.3170), "Pasar Borong Selayang", (3.2490, 101.6560), -90, 70),
]
for no, jenis, berat, ket, un, asal_n, asal, dest_n, dest, minit_lalu, minit_perjalanan in penghantaran:
    if no in aktif:
        continue
    bertolak = kini - dt.timedelta(minutes=minit_lalu)
    d = {"noPendaftaran": no, "jenisMuatan": jenis, "beratMuatanKg": berat, "asalNama": asal_n, "asalLatitud": asal[0], "asalLongitud": asal[1],
         "destinasiNama": dest_n, "destinasiLatitud": dest[0], "destinasiLongitud": dest[1], "rancangBertolak": iso(bertolak),
         "etaRancang": iso(bertolak + dt.timedelta(minutes=minit_perjalanan)), "keteranganMuatan": ket, "noUn": un, "pemanduId": None}
    print("penghantaran", no, call("POST", "/api/barangan/penghantaran", admin, d))
    if minit_lalu > 0:
        # Lorry runs late: 80% of planned speed, so the ETA moves past the planned one.
        jejak(no, "SYK003", [(*asal, 0), (*dest, minit_perjalanan * 1.25)], bertolak)

print("selesai: tunggu ~60 s untuk penilaian perjalanan dan penghantaran")
