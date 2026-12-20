#!/usr/bin/env python3
"""Demo data for Pelepasan & Kredit Karbon. Standard library plus the psql client.

Creates five operators (or reuses them) with buses, lorries and taxis on a mix of energy types (diesel, hybrid, NGV,
electric, and some vehicles with no energy type), then BACKFILLS twelve months of GPS fixes straight into
telematik.kedudukan (one fix every 2 minutes, back and forth on a line, a pseudo-random but repeatable daily distance).
DEMO ONLY: never run the backfill against a real database. It then recomputes the daily emissions through the API,
generates credit statements for the last three finished months, verifies and issues the two older ones (two different
accounts, as the four-eyes rule needs), moves credits between two operators and retires some.

Usage: python3 scripts/data_demo_karbon.py
Env: PMHS_DB (default postgresql://pmhs:pmhs-dev-only@localhost:5432/pmhs). Needs Keycloak and Pmhs.Api running.
"""
import datetime as dt, json, os, random, subprocess, urllib.error, urllib.parse, urllib.request

API = "http://localhost:5100"
KC = "http://localhost:8080/realms/pmhs/protocol/openid-connect/token"
DB = os.environ.get("PMHS_DB", "postgresql://pmhs:pmhs-dev-only@localhost:5432/pmhs")
MYT = dt.timezone(dt.timedelta(hours=8))


def token(client, secret):
    body = urllib.parse.urlencode({"grant_type": "client_credentials", "client_id": client, "client_secret": secret}).encode()
    with urllib.request.urlopen(KC, body) as r:
        return json.load(r)["access_token"]


def call(method, path, tok, data=None, ok=(200, 201, 204)):
    req = urllib.request.Request(API + path, method=method, data=None if data is None else json.dumps(data).encode())
    req.add_header("Content-Type", "application/json")
    req.add_header("Authorization", f"Bearer {tok}")
    try:
        with urllib.request.urlopen(req, timeout=900) as r:
            text = r.read().decode()
            return r.status, (json.loads(text) if text else None)
    except urllib.error.HTTPError as e:
        body = e.read().decode()
        if e.code in ok:
            return e.code, body
        return e.code, body


def sql(q):
    return subprocess.run(["psql", DB, "-v", "ON_ERROR_STOP=1", "-qAtc", q], check=True, capture_output=True, text=True).stdout.strip()


admin = token("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
bppp = token("pmhs-pemantau-ujian", "pmhs-pemantau-dev-secret")
hari_ini = dt.datetime.now(MYT).date()
mula = hari_ini.replace(day=1)
for _ in range(11):
    mula = (mula - dt.timedelta(days=1)).replace(day=1)

SYARIKAT = [
    ("SYK001", "Syarikat Demo SYK001 Sdn Bhd"),
    ("BLS01", "Bas Lestari Sdn Bhd"),
    ("EKU01", "Ekspres Utara Sdn Bhd"),
    ("LGP01", "Logistik Pantas Sdn Bhd"),
    ("TBR01", "Teksi Bandar Raya Berhad"),
]
# (no, company, mode, energy or None, year, km per day, speed km/h, base lon, base lat)
KENDERAAN = [
    ("WXY1234", "SYK001", "BAS_HENTI", "DIESEL", 2016, 230, 40, 101.60, 3.10),
    ("WXY2001", "SYK001", "BAS_HENTI", "ELEKTRIK", 2024, 210, 40, 101.62, 3.12),
    ("WXY2002", "SYK001", "BAS_HENTI", "HIBRID_DIESEL", 2022, 220, 40, 101.64, 3.14),
    ("BLS1001", "BLS01", "BAS_HENTI", "ELEKTRIK", 2025, 240, 40, 101.55, 3.05),
    ("BLS1002", "BLS01", "BAS_HENTI", "ELEKTRIK", 2025, 235, 40, 101.56, 3.06),
    ("BLS1003", "BLS01", "BAS_HENTI", "ELEKTRIK", 2024, 245, 40, 101.57, 3.07),
    ("BLS1004", "BLS01", "BAS_HENTI", "NGV", 2019, 230, 40, 101.58, 3.08),
    ("BLS1005", "BLS01", "BAS_HENTI", "DIESEL", 2015, 225, 40, 101.59, 3.09),
    ("BLS1006", "BLS01", "BAS_KILANG", None, 2014, 120, 45, 101.50, 3.00),
    ("EKU2001", "EKU01", "BAS_EKSPRES", "DIESEL", 2018, 620, 80, 100.40, 5.40),
    ("EKU2002", "EKU01", "BAS_EKSPRES", "DIESEL", 2017, 600, 80, 100.42, 5.42),
    ("EKU2003", "EKU01", "BAS_EKSPRES", "HIBRID_DIESEL", 2023, 610, 80, 100.44, 5.44),
    ("EKU2004", "EKU01", "BAS_EKSPRES", None, 2016, 590, 80, 100.46, 5.46),
    ("EKU2005", "EKU01", "BAS_PERSIARAN", "DIESEL", 2020, 300, 70, 100.48, 5.48),
    ("LGP3001", "LGP01", "BARANGAN", "DIESEL", 2017, 420, 60, 101.30, 2.95),
    ("LGP3002", "LGP01", "BARANGAN", "DIESEL", 2019, 410, 60, 101.32, 2.97),
    ("LGP3003", "LGP01", "BARANGAN", "ELEKTRIK", 2025, 260, 55, 101.34, 2.99),
    ("LGP3004", "LGP01", "BARANGAN", "NGV", 2021, 380, 60, 101.36, 3.01),
    ("LGP3005", "LGP01", "BARANGAN", None, 2013, 400, 60, 101.38, 3.03),
    ("TBR4001", "TBR01", "TEKSI", "PETROL", 2018, 210, 35, 101.68, 3.15),
    ("TBR4002", "TBR01", "TEKSI", "HIBRID", 2023, 220, 35, 101.69, 3.16),
    ("TBR4003", "TBR01", "TEKSI", "HIBRID", 2022, 215, 35, 101.70, 3.17),
    ("TBR4004", "TBR01", "TEKSI", "ELEKTRIK", 2025, 230, 35, 101.71, 3.18),
    ("TBR4005", "TBR01", "TEKSI", "NGV", 2016, 200, 35, 101.72, 3.19),
    ("TBR4006", "TBR01", "KERETA_SEWA", "PETROL", 2020, 150, 40, 101.73, 3.20),
]

for sid, nama in SYARIKAT:
    call("POST", "/api/pentadbiran/syarikat", admin, {"id": sid, "nama": nama, "noLesen": None})
for no, sid, mod, tenaga, tahun, *_ in KENDERAAN:
    body = {"noPendaftaran": no, "syarikatId": sid, "modKod": mod, "hadLajuKmj": None, "aktif": True, "jenisTenaga": tenaga, "tahunDibuat": tahun}
    s, _ = call("POST", "/api/pentadbiran/kenderaan", admin, body)
    if s not in (200, 201):
        call("PUT", f"/api/pentadbiran/kenderaan/{no}", admin, body)
print(f"{len(SYARIKAT)} syarikat, {len(KENDERAAN)} kenderaan")

# Backfill: one fix every 120 s from 06:00, back and forth along a 0.5-degree line; distance per day varies +-25%.
nombor = [k[0] for k in KENDERAAN]
sql(f"DELETE FROM telematik.kedudukan WHERE no_pendaftaran IN ({','.join(repr(n) for n in nombor)}) AND masa >= '{mula.isoformat()}'::date - 1")
rnd = random.Random(2026)
baris = []
d = mula
while d <= hari_ini:
    musim = 1.0 + 0.12 * ((d.month % 12) in (11, 0, 1, 5, 6))  # school-holiday months a little busier
    for no, sid, mod, tenaga, tahun, km, laju, lon, lat in KENDERAAN:
        if rnd.random() < 0.08:
            continue  # rest day / workshop
        km_hari = km * musim * rnd.uniform(0.75, 1.25)
        if d == hari_ini:
            jam_kini = dt.datetime.now(MYT).hour + dt.datetime.now(MYT).minute / 60
            km_hari *= max(0.0, min(1.0, (jam_kini - 6) / 14))
        langkah = laju * 120 / 3600  # km per fix
        n = int(km_hari / langkah)
        if n < 2:
            continue
        baris.append(f"('{d.isoformat()}','{no}','{sid}',{n},{langkah / 111.0:.6f},{lon},{lat},{laju})")
    d += dt.timedelta(days=1)

for i in range(0, len(baris), 400):
    sql(f"""
        INSERT INTO telematik.kedudukan (masa, no_pendaftaran, syarikat_id, lokasi, kelajuan_kmj, sumber)
        SELECT ((v.hari::date + time '06:00') AT TIME ZONE 'Asia/Kuala_Lumpur') + make_interval(secs => g.i * 120), v.no, v.sid,
               ST_SetSRID(ST_MakePoint(v.lon + CASE WHEN (g.i * v.langkah) % 1.0 < 0.5 THEN (g.i * v.langkah) % 1.0
                                                     ELSE 1.0 - (g.i * v.langkah) % 1.0 END, v.lat), 4326)::geography,
               v.laju, 'DEMO'
        FROM (VALUES {','.join(baris[i:i + 400])}) AS v (hari, no, sid, n, langkah, lon, lat, laju)
        CROSS JOIN LATERAL generate_series(0, v.n - 1) AS g (i)
    """)
print(f"{len(baris)} kenderaan-hari GPS dimasukkan")

d = mula
while d <= hari_ini:
    hingga = min(d + dt.timedelta(days=90), hari_ini)
    s, r = call("POST", "/api/karbon/kira-semula", admin, {"dari": d.isoformat(), "hingga": hingga.isoformat()})
    print("kira semula", d, hingga, s, r)
    d = hingga + dt.timedelta(days=1)

bulan_lalu = []
b = hari_ini.replace(day=1)
for _ in range(3):
    b = (b - dt.timedelta(days=1)).replace(day=1)
    bulan_lalu.append(b)
bulan_lalu.reverse()

for i, b in enumerate(bulan_lalu):
    s, r = call("POST", "/api/karbon/penyata", bppp, {"bulan": b.strftime("%Y-%m")})
    print("penyata", b, s, r if s != 200 else len(r["dicipta"]))
    if s != 200 or i == len(bulan_lalu) - 1:
        continue  # the newest month stays a draft for review
    for p in r["dicipta"]:
        call("POST", f"/api/karbon/penyata/{p['id']}/sahkan", bppp, {"catatan": "Disemak terhadap rekod telematik."})
        if i == 0:
            call("POST", f"/api/karbon/penyata/{p['id']}/terbitkan", admin, {"catatan": None})

s, r = call("POST", "/api/karbon/kredit/pindah", admin, {"dari": "BLS01", "kepada": "EKU01", "unit": 3,
                                                      "catatan": "Perjanjian dalaman imbangan armada ekspres"})
print("pindah", s, r)
s, r = call("POST", "/api/karbon/kredit/tebus", admin, {"syarikatId": "EKU01", "unit": 2, "tujuan": "Imbangan pelepasan laluan ekspres utara"})
print("tebus", s, r)
