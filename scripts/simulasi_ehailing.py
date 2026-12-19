#!/usr/bin/env python3
"""E-hailing platform simulator for the PMHS platform API v1 (SF-EH). Standard library only.

Plays an e-hailing operator (EHO) app backend that pushes to PMHS with its own OAuth client (client credentials):
  1. POST /api/ehailing/v1/pemandu      driver + vehicle + eVP profiles (five drivers; the IC last digit drives the agency
                                         stubs: ...1 PSV expired; one eVP suspended, one eVP expired)
  2. POST /api/ehailing/v1/kedudukan    live positions of online drivers around Kuala Lumpur
  3. POST /api/ehailing/v1/perjalanan   completed hires with their route (one hire reports 2.5x the GPS distance)

The platform must first be registered by an APAD administrator (Pentadbiran > E-Hailing > Platform, or
scripts/data_demo_teksi_eh.py), linking the client id to the operator company.

Usage: python3 scripts/simulasi_ehailing.py [--ulang SAAT]   (--ulang keeps sending positions every SAAT seconds)
Env: PMHS_API (default http://localhost:5100), PMHS_KC (Keycloak base), PMHS_EH_KLIEN / PMHS_EH_RAHSIA (dev client).
"""
import datetime as dt, json, math, os, random, sys, time, urllib.error, urllib.parse, urllib.request

API = os.environ.get("PMHS_API", "http://localhost:5100")
KC = os.environ.get("PMHS_KC", "http://localhost:8080") + "/realms/pmhs/protocol/openid-connect/token"
KLIEN = os.environ.get("PMHS_EH_KLIEN", "pmhs-ehailing-ujian")
RAHSIA = os.environ.get("PMHS_EH_RAHSIA", "pmhs-ehailing-dev-secret")


def token():
    body = urllib.parse.urlencode({"grant_type": "client_credentials", "client_id": KLIEN, "client_secret": RAHSIA}).encode()
    with urllib.request.urlopen(KC, body) as r:
        return json.load(r)["access_token"]


def call(method, path, tok, data=None):
    req = urllib.request.Request(API + path, method=method, data=None if data is None else json.dumps(data).encode())
    req.add_header("Content-Type", "application/json")
    req.add_header("Authorization", f"Bearer {tok}")
    try:
        with urllib.request.urlopen(req) as r:
            text = r.read().decode()
            return r.status, (json.loads(text) if text else None)
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode()


def iso(t):
    return t.astimezone(dt.timezone.utc).isoformat().replace("+00:00", "Z")


def km_antara(a, b):
    r = 6371.0
    la1, lo1, la2, lo2 = map(math.radians, (a[0], a[1], b[0], b[1]))
    h = math.sin((la2 - la1) / 2) ** 2 + math.cos(la1) * math.cos(la2) * math.sin((lo2 - lo1) / 2) ** 2
    return 2 * r * math.asin(math.sqrt(h))


def laluan(titik, mula, minit):
    """Route through the given waypoints, one point every ~20 s, with altitude."""
    keping = []
    for a, b in zip(titik, titik[1:]):
        n = max(3, int(km_antara(a, b) / 0.25))
        keping += [(a[0] + (b[0] - a[0]) * i / n, a[1] + (b[1] - a[1]) * i / n) for i in range(n)]
    keping.append(titik[-1])
    langkah = minit * 60 / (len(keping) - 1)
    pts = [{"masa": iso(mula + dt.timedelta(seconds=i * langkah)), "latitud": round(la, 6), "longitud": round(lo, 6),
            "altitudM": round(40 + 15 * math.sin(i / 6), 1)} for i, (la, lo) in enumerate(keping)]
    km = sum(km_antara(a, b) for a, b in zip(keping, keping[1:]))
    return pts, km


hari_ini = dt.date.today()
pemandu = [
    # IC, name, plate, eVP, eVP expiry, eVP status
    ("900315105526", "Hafiz bin Rahman", "VCE2231", "EVP-2025-118201", hari_ini + dt.timedelta(days=300), "SAH"),
    ("880921146718", "Lim Wei Jie", "WD8812K", "EVP-2025-118202", hari_ini + dt.timedelta(days=20), "SAH"),     # expires within 30 days
    ("930402085516", "Nurul Aina binti Zakaria", "VFB4410", "EVP-2024-099731", hari_ini - dt.timedelta(days=12), "SAH"),  # expired
    ("870117106628", "Rajesh a/l Muniandy", "WC3307P", "EVP-2025-118204", hari_ini + dt.timedelta(days=200), "DIGANTUNG"),
    ("910606145501", "Ahmad Faizal bin Osman", "VDA7765", "EVP-2025-118205", hari_ini + dt.timedelta(days=180), "SAH"),  # PSV expired (stub)
]

# Online drivers around KLCC, Bangsar, Mont Kiara, Cheras and Petaling Jaya.
lokasi = {"VCE2231": (3.1579, 101.7116), "WD8812K": (3.1300, 101.6710), "VFB4410": (3.1700, 101.6520),
          "WC3307P": (3.0870, 101.7440), "VDA7765": (3.1070, 101.6070)}


def hantar_profil(tok):
    d = [{"noKp": kp, "nama": nama, "noPendaftaran": no, "noEvp": evp, "evpLuput": luput.isoformat(), "statusEvp": st, "status": "AKTIF",
          "noTelefon": "011-2345 6789"} for kp, nama, no, evp, luput, st in pemandu]
    s, r = call("POST", "/api/ehailing/v1/pemandu", tok, d)
    print("pemandu", s, r if s != 200 else f"diterima={r['diterima']} baharu={r['pemanduBaharu']} ditolak={r['ditolak']}")


def hantar_kedudukan(tok, kini):
    d = []
    for kp, _, no, *_ in pemandu:
        la, lo = lokasi[no]
        arah = random.uniform(0, 2 * math.pi)
        for i in range(6):
            la += math.cos(arah) * 0.0008
            lo += math.sin(arah) * 0.0008
            d.append({"masa": iso(kini - dt.timedelta(seconds=(5 - i) * 15)), "noPendaftaran": no, "latitud": round(la, 6), "longitud": round(lo, 6),
                      "kelajuanKmj": round(random.uniform(18, 45), 1), "arahDarjah": round(math.degrees(arah) % 360, 1), "noKpPemandu": kp})
        lokasi[no] = (la, lo)
    s, r = call("POST", "/api/ehailing/v1/kedudukan", tok, d)
    print("kedudukan", s, r if s != 200 else f"diterima={r['diterima']} ditolak={r['ditolak']} amaran={r['amaran']}")


def hantar_perjalanan(tok, kini):
    # (plate, waypoints (lat, lon), minutes, fare RM, payment, minutes ago, distance multiplier)
    hires = [
        ("VCE2231", [(3.1579, 101.7116), (3.1490, 101.7130), (3.1340, 101.6860)], 18, 14.20, "KAD", 150, 1.0),   # KLCC > KL Sentral
        ("VCE2231", [(3.1340, 101.6860), (3.1290, 101.6710), (3.1180, 101.6770)], 12, 9.80, "EWALLET", 110, 1.0),  # KL Sentral > Mid Valley
        ("WD8812K", [(3.1300, 101.6710), (3.1450, 101.6400), (3.1070, 101.6070)], 22, 18.50, "KAD", 95, 1.0),     # Bangsar > PJ
        ("WD8812K", [(3.1070, 101.6070), (3.1200, 101.5900)], 9, 7.40, "TUNAI", 50, 2.5),                         # reports 2.5x GPS km
        ("VFB4410", [(3.1700, 101.6520), (3.1600, 101.6900), (3.1579, 101.7116)], 20, 16.90, "EWALLET", 130, 1.0),
        ("WC3307P", [(3.0870, 101.7440), (3.1200, 101.7300), (3.1460, 101.7110)], 25, 21.30, "KAD", 80, 1.0),
        ("VDA7765", [(3.1070, 101.6070), (3.0730, 101.6070), (3.0440, 101.5850)], 24, 19.60, "KAD", 70, 1.0),     # PJ > Subang
    ]
    kp_bagi = {no: kp for kp, _, no, *_ in pemandu}
    d = []
    for i, (no, titik, minit, rm, bayar, lalu, gandaan) in enumerate(hires):
        mula = (kini - dt.timedelta(minutes=lalu)).replace(second=0)
        pts, km = laluan(titik, mula, minit)
        d.append({"rujukan": f"SIM-{kini:%Y%m%d}-{no}-{i}", "noKpPemandu": kp_bagi[no], "noPendaftaran": no, "bertolak": pts[0]["masa"],
                  "tiba": pts[-1]["masa"], "jarakKm": round(km * gandaan, 2), "tambangSen": int(rm * 100), "laluan": pts,
                  "bilanganPenumpang": 1 + i % 3, "kaedahBayaran": bayar})
    s, r = call("POST", "/api/ehailing/v1/perjalanan", tok, d)
    print("perjalanan", s, r if s != 200 else f"diterima={r['diterima']} diabaikan={r['diabaikan']} ditolak={r['ditolak']} amaran={r['amaran']}")


if __name__ == "__main__":
    random.seed(7)
    tok = token()
    kini = dt.datetime.now(dt.timezone.utc).replace(microsecond=0)
    hantar_profil(tok)
    hantar_perjalanan(tok, kini)
    hantar_kedudukan(tok, kini)
    if "--ulang" in sys.argv:
        saat = int(sys.argv[sys.argv.index("--ulang") + 1])
        while True:
            time.sleep(saat)
            hantar_kedudukan(token(), dt.datetime.now(dt.timezone.utc).replace(microsecond=0))
