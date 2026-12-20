#!/usr/bin/env python3
"""Demo data for the Pangkalan Data Pemandu (SF-PDP), standard library only.

Creates two operators (SYK001, SYK002), vehicles, five drivers whose IC numbers make the agency STUBS return a mix
of results (valid, unpaid summons, failed screening, suspended PSV), assignments, a few telematics events during
those assignments, one public complaint and one announcement. Companies, vehicles and drivers are
idempotent; each run adds another complaint and another batch of events.

Usage: python3 scripts/data_demo_pdp.py
Needs Keycloak (dev realm) and Pmhs.Api running on their default ports.
"""
import datetime as dt, json, time, urllib.error, urllib.parse, urllib.request

from bukti_awam import bukti

API = "http://localhost:5100"
KC = "http://localhost:8080/realms/pmhs/protocol/openid-connect/token"


def token(client, secret):
    body = urllib.parse.urlencode({"grant_type": "client_credentials", "client_id": client, "client_secret": secret}).encode()
    with urllib.request.urlopen(KC, body) as r:
        return json.load(r)["access_token"]


def call(method, path, tok=None, data=None, ok=(200, 201, 202)):
    req = urllib.request.Request(API + path, method=method, data=None if data is None else json.dumps(data).encode())
    req.add_header("Content-Type", "application/json")
    if tok:
        req.add_header("Authorization", f"Bearer {tok}")
    try:
        with urllib.request.urlopen(req) as r:
            text = r.read().decode()
            return r.status, (json.loads(text) if text else None)
    except urllib.error.HTTPError as e:
        text = e.read().decode()
        if e.code in ok:
            return e.code, None
        return e.code, text


admin = token("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
tele = token("pmhs-telematik-ujian", "pmhs-telematik-dev-secret")

for sid, nama, lesen in [("SYK001", "Ekspres Utara Sdn Bhd", "LPKP-12345"), ("SYK002", "Bas Lembah Klang Bhd", "LPKP-67890")]:
    call("POST", "/api/pentadbiran/syarikat", admin, {"id": sid, "nama": nama, "noLesen": lesen, "aktif": True})
for no, sid, mod in [("WXY1234", "SYK001", "BAS_EKSPRES"), ("WXY5678", "SYK001", "BAS_EKSPRES"), ("BKK9", "SYK002", "BAS_HENTI"), ("BKK10", "SYK002", "BAS_HENTI")]:
    call("POST", "/api/pentadbiran/kenderaan", admin, {"noPendaftaran": no, "syarikatId": sid, "modKod": mod, "hadLajuKmj": None, "aktif": True})

# IC last digit drives the stubs: 3 unpaid PDRM summons, 5 settled summons, 9 AADK GAGAL, 2 PSV suspended, 4 GDL.
pemandu = [
    ("880512145523", "Ahmad Faizal bin Hassan", "SYK001", "WXY1234"),
    ("910203106785", "Muthu a/l Rajendran", "SYK001", "WXY5678"),
    ("850707081239", "Lim Chee Keong", "SYK002", "BKK9"),
    ("930315142232", "Nurul Aina binti Zakaria", "SYK002", None),
    ("870101010004", "Rosli bin Abdullah", None, None),
]
senarai = call("GET", "/api/pemandu?halaman=1", admin)[1]["pemandu"]
ada = {p["noKp"]: p["id"] for p in senarai}
ids = {}
baru = False
for kp, nama, sid, no in pemandu:
    if kp not in ada:
        s, r = call("POST", "/api/pemandu", admin, {"noKp": kp, "nama": nama, "noTelefon": "012-3456789", "syarikatId": sid, "status": "AKTIF"})
        if s != 201:
            raise SystemExit(f"create driver {kp}: {s} {r}")
        ada[kp] = r["id"]
    ids[kp] = ada[kp]
    semasa = next((p.get("kenderaanSemasa") for p in senarai if p["noKp"] == kp), None)
    if no and semasa != no:
        call("POST", "/api/penugasan", admin, {"pemanduId": ada[kp], "noPendaftaran": no})
        baru = True
if baru:
    time.sleep(6)  # events below are stamped a few seconds in the past; they must fall inside the new assignments

# Telematics events during the assignments, so driver scores move.
kini = dt.datetime.now(dt.timezone.utc)
peristiwa = []
for i, (no, sid, jenis) in enumerate([("WXY1234", "SYK001", "HARSH_BRAKE"), ("WXY1234", "SYK001", "HARSH_ACCEL"),
                                      ("BKK9", "SYK002", "HARSH_BRAKE"), ("BKK9", "SYK002", "HARSH_TURN"), ("BKK9", "SYK002", "COLLISION")]):
    peristiwa.append({"rujukanPeristiwa": f"DEMO-PDP-{kini:%Y%m%d%H%M}-{i}", "noPendaftaran": no, "syarikatId": sid, "jenis": jenis,
                      "masa": (kini - dt.timedelta(seconds=i + 1)).strftime("%Y-%m-%dT%H:%M:%SZ"),
                      "latitud": 3.07 + i / 100, "longitud": 101.55 + i / 100, "adaRakaman": False})
print("telematik peristiwa:", call("POST", "/api/telematik/peristiwa", tele, peristiwa)[0])

s, kad = call("GET", f"/api/pemandu/{ids['850707081239']}", admin)
s, r = call("POST", "/api/awam/aduan", None, {
    "kodQr": kad["kodQr"], "noPendaftaran": "BKK9", "kategori": "PEMANDUAN_BAHAYA",
    "keterangan": "Bas memotong di garisan berkembar dan memandu terlalu laju di Jalan Klang Lama.",
    "masaKejadian": (kini - dt.timedelta(hours=3)).strftime("%Y-%m-%dT%H:%M:%SZ"), "lokasiKejadian": "Jalan Klang Lama",
    "namaPengadu": "Aminah", "telefonPengadu": "019-8765432", "emelPengadu": None, "bukti": bukti(API)})
print("aduan:", s, r)

if not any(p["tajuk"].startswith("Kod QR pemandu") for p in call("GET", "/api/awam/pengumuman")[1]):
    call("POST", "/api/pentadbiran/pengumuman", admin, {"tajuk": "Kod QR pemandu kini di semua bas ekspres",
         "isi": "Penumpang boleh mengimbas kod QR pada kad pemandu untuk menyemak lesen PSV dan rekod pemandu, serta membuat aduan terus kepada APAD.",
         "mula": None, "tamat": None, "aktif": True})
print("Selesai. Pemandu:", ", ".join(f"{n} ({k})" for k, n, *_ in pemandu))
