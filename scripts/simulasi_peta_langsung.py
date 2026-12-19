#!/usr/bin/env python3
"""Moving demo fleet for the live tracking map (Peta penjejakan langsung), standard library only.

Pushes a GPS fix for every active registered vehicle every few seconds through the REST API, so the map at
/telematik/peta-langsung shows vehicles moving, stopping and (a few) going silent. With --tambah N it first registers N
extra demo vehicles under company DEMO-LANGSUNG so clustering has something to group.

Uses the DEV/CI-only service accounts from keycloak/realm-pmhs.json. Run against the local stack after the demo data:
    python3 scripts/simulasi_peta_langsung.py --tambah 60 --minit 10
Routes are made-up polylines roughly along main roads in the Klang Valley and Penang, not real bus routes.
"""
import argparse, json, math, os, random, sys, time, urllib.error, urllib.parse, urllib.request
from datetime import datetime, timezone

KC = os.environ.get("KC", "http://localhost:8080/realms/pmhs")
API = os.environ.get("API", "http://localhost:5100")
SYK = "DEMO-LANGSUNG"

# (lat, lon) waypoints. Vehicles drive back and forth along one of these.
LALUAN = [
    [(3.1478, 101.7134), (3.1390, 101.6869), (3.1290, 101.6700), (3.1073, 101.6067), (3.0733, 101.5185), (3.0449, 101.4456)],  # Federal Highway
    [(3.1570, 101.7123), (3.1726, 101.6950), (3.2049, 101.6731), (3.2381, 101.6560), (3.2850, 101.6420)],                    # Jalan Ipoh / MRR2 north
    [(3.1390, 101.6869), (3.1180, 101.6780), (3.0870, 101.6720), (3.0500, 101.6700), (2.9930, 101.6870), (2.9264, 101.6964)],  # to Putrajaya
    [(3.1590, 101.7180), (3.1640, 101.7380), (3.1700, 101.7600), (3.2000, 101.7700)],                                        # Jalan Ampang / MRR2 east
    [(3.1170, 101.6770), (3.1320, 101.6290), (3.1590, 101.6000), (3.1720, 101.5650), (3.2020, 101.5250)],                    # Damansara - Sungai Buloh
    [(3.0560, 101.5850), (3.0730, 101.5550), (3.0400, 101.5300), (3.0160, 101.5620), (3.0560, 101.5850)],                    # Subang - Shah Alam loop
    [(5.4141, 100.3288), (5.4000, 100.3100), (5.3800, 100.3080), (5.3520, 100.3020), (5.3290, 100.2860), (5.2950, 100.2650)],  # Penang island east
    [(5.4500, 100.3100), (5.4300, 100.3250), (5.4141, 100.3288), (5.3970, 100.3550), (5.3700, 100.3900), (5.3520, 100.4150)],  # Penang bridge approach
]
MOD_TAMBAH = ["BAS_HENTI", "BAS_EKSPRES", "BARANGAN", "TEKSI", "E_HAILING", "KERETA_SEWA", "BAS_PERSIARAN"]


def token(client, secret):
    body = urllib.parse.urlencode({"grant_type": "client_credentials", "client_id": client, "client_secret": secret}).encode()
    with urllib.request.urlopen(f"{KC}/protocol/openid-connect/token", body) as r:
        return json.load(r)["access_token"]


def call(tok, method, path, body=None):
    req = urllib.request.Request(API + path, method=method, data=None if body is None else json.dumps(body).encode(),
                                 headers={"Authorization": f"Bearer {tok}", "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req) as r:
            text = r.read().decode()
            return json.loads(text) if text else None
    except urllib.error.HTTPError as e:
        detail = e.read().decode()
        if e.code in (400, 409) and ("sudah" in detail or "wujud" in detail):
            return None  # second run: already registered
        sys.exit(f"{method} {path} -> {e.code}: {detail}")


def jarak_m(a, b):
    la1, lo1, la2, lo2 = map(math.radians, (a[0], a[1], b[0], b[1]))
    h = math.sin((la2 - la1) / 2) ** 2 + math.cos(la1) * math.cos(la2) * math.sin((lo2 - lo1) / 2) ** 2
    return 2 * 6371000 * math.asin(math.sqrt(h))


def arah(a, b):
    la1, lo1, la2, lo2 = map(math.radians, (a[0], a[1], b[0], b[1]))
    y = math.sin(lo2 - lo1) * math.cos(la2)
    x = math.cos(la1) * math.sin(la2) - math.sin(la1) * math.cos(la2) * math.cos(lo2 - lo1)
    return (math.degrees(math.atan2(y, x)) + 360) % 360


class Kenderaan:
    def __init__(self, no, syarikat, rawak):
        self.no, self.syarikat = no, syarikat
        laluan = rawak.choice(LALUAN)
        self.titik = laluan if rawak.random() < 0.5 else list(reversed(laluan))
        self.seg = rawak.randrange(len(self.titik) - 1)
        self.f = rawak.random()
        self.laju_sasar = rawak.uniform(20, 55)
        self.laju = 0.0
        self.berhenti_hingga = 0
        self.senyap = rawak.random() < 0.06      # a few vehicles stop reporting (shown as "Tiada isyarat")
        self.rawak = rawak

    def langkah(self, dt, kini):
        # Speed ramps by at most ~0.8 m/s² so the trigger engine does not see harsh braking or acceleration.
        sasar = 0.0 if kini < self.berhenti_hingga else self.laju_sasar + self.rawak.uniform(-2, 2)
        ubah = 2.9 * dt
        self.laju = max(0.0, min(sasar, self.laju + ubah) if sasar > self.laju else max(sasar, self.laju - ubah))
        if self.laju < 0.5 and kini >= self.berhenti_hingga and self.rawak.random() < 0.01:
            self.berhenti_hingga = kini + self.rawak.uniform(10, 60)   # occasional stop (bus stop, lights, delivery)
        if self.laju < 0.5:
            return self.kedudukan(), 0.0, None
        if self.rawak.random() < 0.01:
            self.berhenti_hingga = kini + self.rawak.uniform(10, 60)
        baki = self.laju / 3.6 * dt
        while baki > 0:
            a, b = self.titik[self.seg], self.titik[self.seg + 1]
            panjang = max(1.0, jarak_m(a, b))
            ada = (1 - self.f) * panjang
            if baki < ada:
                self.f += baki / panjang
                baki = 0
            else:
                baki -= ada
                self.seg += 1
                self.f = 0.0
                if self.seg >= len(self.titik) - 1:  # end of the line: stop, then turn round
                    self.titik.reverse()
                    self.seg = 0
                    self.laju = 0.0
                    self.berhenti_hingga = kini + 20
                    baki = 0
        a, b = self.titik[self.seg], self.titik[self.seg + 1]
        return self.kedudukan(), self.laju, arah(a, b)

    def kedudukan(self):
        a, b = self.titik[self.seg], self.titik[self.seg + 1]
        return (a[0] + (b[0] - a[0]) * self.f, a[1] + (b[1] - a[1]) * self.f)


def main():
    p = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    p.add_argument("--tambah", type=int, default=0, help="register this many extra demo vehicles (company DEMO-LANGSUNG)")
    p.add_argument("--selang", type=float, default=3.0, help="seconds between pushes")
    p.add_argument("--minit", type=float, default=0, help="stop after this many minutes (0 = until Ctrl-C)")
    p.add_argument("--benih", type=int, default=7, help="random seed")
    a = p.parse_args()
    rawak = random.Random(a.benih)

    admin = token("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
    if a.tambah > 0:
        call(admin, "POST", "/api/pentadbiran/syarikat", {"id": SYK, "nama": "Demo Armada Langsung Sdn Bhd", "noLesen": None, "aktif": True})
        for i in range(a.tambah):
            call(admin, "POST", "/api/pentadbiran/kenderaan", {"noPendaftaran": f"DL{i + 1:04d}", "syarikatId": SYK,
                                                               "modKod": MOD_TAMBAH[i % len(MOD_TAMBAH)], "hadLajuKmj": None, "aktif": True})
    senarai = call(admin, "GET", "/api/pentadbiran/kenderaan")
    armada = [Kenderaan(k["noPendaftaran"], k["syarikatId"], rawak) for k in senarai if k["aktif"]]
    print(f"{len(armada)} kenderaan bergerak; Ctrl-C untuk berhenti.")

    tel, tamat_token = None, 0
    mula = time.time()
    while a.minit <= 0 or time.time() - mula < a.minit * 60:
        kini = time.time()
        if kini > tamat_token:
            tel, tamat_token = token("pmhs-telematik-ujian", "pmhs-telematik-dev-secret"), kini + 240
        masa = datetime.now(timezone.utc).isoformat()
        kumpulan = []
        for k in armada:
            (lat, lon), laju, darjah = k.langkah(a.selang, kini)
            if k.senyap:
                continue
            kumpulan.append({"masa": masa, "noPendaftaran": k.no, "syarikatId": k.syarikat, "latitud": round(lat, 6), "longitud": round(lon, 6),
                             "kelajuanKmj": round(laju, 1), "arahDarjah": None if darjah is None else round(darjah, 1)})
        try:
            for i in range(0, len(kumpulan), 500):
                call(tel, "POST", "/api/telematik/kedudukan", kumpulan[i:i + 500])
        except urllib.error.URLError as e:  # API restarting: keep driving, try again next round
            print(f"API tidak dapat dihubungi ({e.reason}); cuba lagi.", file=sys.stderr)
        time.sleep(max(0.0, a.selang - (time.time() - kini)))


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        pass
