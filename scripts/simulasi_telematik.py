#!/usr/bin/env python3
"""Demo data for Telematik Berpusat (SF-TB), standard library only.

Registers a demo company, vehicles and geofence zones, then pushes telematics through the REST API so that every
trigger fires once: overspeed, harsh braking, suspected crash (opens a 3-minute recording), entering a restricted
zone, leaving a permit zone, fatigue (4 h of driving) and a device-reported collision with second-by-second samples.

Uses the DEV/CI-only service accounts from keycloak/realm-pmhs.json. Run against the local stack:
    python3 scripts/simulasi_telematik.py
Places and plates are made up; zone outlines are rough boxes, not official boundaries.
"""
import json, math, os, sys, urllib.error, urllib.parse, urllib.request
from datetime import datetime, timedelta, timezone

KC = os.environ.get("KC", "http://localhost:8080/realms/pmhs")
API = os.environ.get("API", "http://localhost:5100")
NOW = datetime.now(timezone.utc).replace(microsecond=0)
SYK = "DEMO-SFTB"


def token(client, secret):
    body = urllib.parse.urlencode({"grant_type": "client_credentials", "client_id": client, "client_secret": secret}).encode()
    with urllib.request.urlopen(f"{KC}/protocol/openid-connect/token", body) as r:
        return json.load(r)["access_token"]


def call(tok, method, path, body=None, ok=(200, 201, 202, 204)):
    req = urllib.request.Request(API + path, method=method, data=None if body is None else json.dumps(body).encode(),
                                 headers={"Authorization": f"Bearer {tok}", "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req) as r:
            text = r.read().decode()
            return json.loads(text) if text else None
    except urllib.error.HTTPError as e:
        if e.code in ok:
            return None
        detail = e.read().decode()
        if e.code == 400 and ("sudah wujud" in detail or "sudah didaftarkan" in detail):
            return None  # second run: master data is already there
        sys.exit(f"{method} {path} -> {e.code}: {detail}")


def iso(t):
    return t.strftime("%Y-%m-%dT%H:%M:%SZ")


def fix(no, t, lat, lon, kmj, arah=90.0):
    return {"masa": iso(t), "noPendaftaran": no, "syarikatId": SYK, "latitud": round(lat, 6), "longitud": round(lon, 6),
            "kelajuanKmj": round(kmj, 1), "arahDarjah": round(arah % 360, 1), "statusEnjin": "ON" if kmj > 0 else "IDLE"}


def push(tok, fixes):
    total = {"diterima": 0, "amaran": 0}
    for i in range(0, len(fixes), 1000):
        r = call(tok, "POST", "/api/telematik/kedudukan", fixes[i:i + 1000])
        total["diterima"] += r["diterima"]
        total["amaran"] += r["amaran"]
    return total


def kotak(lon1, lat1, lon2, lat2):
    return json.dumps({"type": "Polygon", "coordinates": [[[lon1, lat1], [lon2, lat1], [lon2, lat2], [lon1, lat2], [lon1, lat1]]]})


def main():
    admin = token("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
    tel = token("pmhs-telematik-ujian", "pmhs-telematik-dev-secret")

    call(admin, "POST", "/api/pentadbiran/syarikat", {"id": SYK, "nama": "Syarikat Demo Telematik Berpusat"})
    kenderaan = [("DEM1001", "BAS_EKSPRES", 90), ("DEM2002", "BARANGAN", 80), ("DEM3003", "BAS_PERSIARAN", 90),
                 ("DEM4004", "BAS_EKSPRES", 90), ("DEM5005", "BAS_EKSPRES", 90), ("DEM6006", "TEKSI", None)]
    for no, mod, had in kenderaan:
        call(admin, "POST", "/api/pentadbiran/kenderaan", {"noPendaftaran": no, "syarikatId": SYK, "modKod": mod, "hadLajuKmj": had})

    zon = {z["nama"] for z in call(admin, "GET", "/api/pentadbiran/zon")}
    for nama, jenis, mod, had, geo in [
        ("Terminal Bersepadu Selatan (demo)", "PEMANTAUAN", None, 20, kotak(101.708, 3.0745, 101.7135, 3.079)),
        ("Zon Larangan Kenderaan Berat Pusat Bandar KL (demo)", "LARANGAN", ["BARANGAN"], None, kotak(101.69, 3.14, 101.72, 3.162)),
        ("Zon Permit Bas Persiaran Putrajaya (demo)", "PERMIT", ["BAS_PERSIARAN"], None, kotak(101.67, 2.905, 101.71, 2.96)),
    ]:
        if nama not in zon:
            call(admin, "POST", "/api/pentadbiran/zon", {"nama": nama, "jenis": jenis, "modKod": mod, "hadLajuKmj": had, "geoJson": geo})

    # 1. Express bus on the highway: 1 Hz for 4 minutes, overspeed, harsh braking, then a suspected crash.
    t0 = NOW - timedelta(minutes=20)
    lat, lon, f, kmj = 3.020, 101.640, [], 85.0
    for s in range(240):
        if s < 200:
            kmj = 85 + 20 * math.sin(s / 40)    # 65-105 km/h: over the 90 km/h limit for a while
        elif s < 203:
            kmj -= 18                           # harsh braking, about 0.5 g
        else:
            kmj = min(kmj + 2, 80)              # gentle pick-up
        f.append(fix("DEM1001", t0 + timedelta(seconds=s), lat, lon, kmj, 35))
        lat += kmj / 3.6 / 111_000 * 0.82
        lon += kmj / 3.6 / 111_000 * 0.57
    f.append(fix("DEM1001", t0 + timedelta(seconds=240), lat, lon, 30, 35))   # 95 -> 30 km/h in 1 s
    f += [fix("DEM1001", t0 + timedelta(seconds=241 + s), lat, lon, 0, 35) for s in range(30)]
    print("Bas ekspres DEM1001:", push(tel, f))

    # A taxi that was next to the bus at the moment of impact (shows under "kenderaan berdekatan").
    print("Teksi DEM6006:", push(tel, [fix("DEM6006", t0 + timedelta(seconds=240 + s), lat + 0.0008, lon - 0.0004, 20 - s, 200) for s in range(10)]))

    # 2. Lorry driving into the heavy-vehicle ban zone in central KL.
    t1 = NOW - timedelta(minutes=12)
    print("Lori DEM2002:", push(tel, [fix("DEM2002", t1 + timedelta(seconds=30 * i), 3.120 + 0.0035 * i, 101.700, 45, 0) for i in range(12)]))

    # 3. Tour bus leaving its Putrajaya permit area.
    t2 = NOW - timedelta(minutes=9)
    print("Bas persiaran DEM3003:", push(tel, [fix("DEM3003", t2 + timedelta(seconds=30 * i), 2.930 + 0.004 * i, 101.690, 55, 0) for i in range(12)]))

    # 4. Express bus driven 4 h 10 min without a 30-minute stop: fatigue.
    t3 = NOW - timedelta(hours=4, minutes=20)
    print("Bas ekspres DEM4004:", push(tel, [fix("DEM4004", t3 + timedelta(minutes=m), 2.2 + m * 0.012, 102.25 - m * 0.004, 80, 340) for m in range(251)]))

    # 5. Device-reported collision with 3 minutes of 1 Hz device data (accident reconstruction).
    t4 = NOW - timedelta(minutes=6)
    ev = f"DEMO-{int(NOW.timestamp())}"
    print("Peristiwa peranti DEM5005:", call(tel, "POST", "/api/telematik/peristiwa", [
        {"rujukanPeristiwa": ev, "noPendaftaran": "DEM5005", "syarikatId": SYK, "jenis": "COLLISION", "masa": iso(t4),
         "latitud": 3.0767, "longitud": 101.7107, "kelajuanKmj": 38, "dayaG": 2.4, "adaRakaman": True}]))
    sampel, la, lo = [], 3.0767 - 180 * 0.00009, 101.7107
    for s in range(-180, 21):
        kmj = max(0, 45 + 10 * math.sin(s / 25)) if s < -2 else (38 if s < 0 else 0)
        sampel.append({"masa": iso(t4 + timedelta(seconds=s)), "latitud": round(la, 6), "longitud": round(lo, 6), "kelajuanKmj": kmj,
                       "arahDarjah": 0, "pecutanX": -2.4 if s == 0 else 0.05, "pecutanY": 0.0, "pecutanZ": 1.0, "brek": -3 <= s <= 0})
        if s < 0:
            la += kmj / 3.6 / 111_000
    print("Rakaman peranti DEM5005:", call(tel, "POST", "/api/telematik/rakaman",
                                         {"rujukanPeristiwa": ev, "noPendaftaran": "DEM5005", "syarikatId": SYK, "masaHentaman": iso(t4), "sampel": sampel}))
    print("Siap. Buka http://localhost:5200/telematik/rakaman")


if __name__ == "__main__":
    main()
