#!/usr/bin/env python3
"""Demo data for Mod Teksi & Kereta Sewa (SF-TEK) and Mod E-Hailing (SF-EH). Standard library plus the psql client.

Teksi: DEMO state/district boxes (NOT official boundaries; real ones come from JUPEM/PLANMalaysia as GeoJSON), a taxi
company SYK007 with budget (TB) and executive (TE) taxis, a hire-car company SYK008 (KS), drivers (one with an expired
PSV licence per the stub), GPS tracks and meter trips from the last few hours: most fares match the tariff, one is
overcharged, one meter distance does not match the GPS track. It ends with a notice to the taxi operator.

E-Hailing: registers SYK009 as an e-hailing platform with the dev client pmhs-ehailing-ujian and a second operator SYK010
that never sends data, then runs scripts/simulasi_ehailing.py once (driver/eVP profiles, positions, completed hires).

Works on a fresh database; it does not need the other demo scripts. Usage: python3 scripts/data_demo_teksi_eh.py
Env: PMHS_DB (default postgresql://pmhs:pmhs-dev-only@localhost:5432/pmhs). Needs Keycloak and Pmhs.Api running.
"""
import datetime as dt, json, math, os, subprocess, sys, time, urllib.error, urllib.parse, urllib.request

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


def km_antara(a, b):
    la1, lo1, la2, lo2 = map(math.radians, (a[0], a[1], b[0], b[1]))
    h = math.sin((la2 - la1) / 2) ** 2 + math.cos(la1) * math.cos(la2) * math.sin((lo2 - lo1) / 2) ** 2
    return 2 * 6371.0 * math.asin(math.sqrt(h))


admin = token("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
bppp = token("pmhs-pemantau-ujian", "pmhs-pemantau-dev-secret")
tele = token("pmhs-telematik-ujian", "pmhs-telematik-dev-secret")
kini = dt.datetime.now(dt.timezone.utc).replace(microsecond=0)
hari_ini = kini.astimezone(MYT).date()
setahun = (hari_ini + dt.timedelta(days=365)).isoformat()

# ------------------------------------------------------------------ DEMO boundaries (rough boxes, smallest area wins)


def kotak(kod, jenis, nama, negeri, lon1, lat1, lon2, lat2):
    return {"type": "Feature", "properties": {"kod": kod, "jenis": jenis, "nama": nama, "negeri": negeri},
            "geometry": {"type": "Polygon", "coordinates": [[[lon1, lat1], [lon2, lat1], [lon2, lat2], [lon1, lat2], [lon1, lat1]]]}}


fc = {"type": "FeatureCollection", "features": [
    kotak("10", "NEGERI", "Selangor (DEMO)", None, 100.80, 2.55, 101.95, 3.85),
    kotak("14", "NEGERI", "W.P. Kuala Lumpur (DEMO)", None, 101.615, 3.045, 101.76, 3.24),
    kotak("07", "NEGERI", "Pulau Pinang (DEMO)", None, 100.17, 5.12, 100.56, 5.59),
    kotak("1006", "DAERAH", "Petaling (DEMO)", "10", 101.50, 2.95, 101.615, 3.22),
    kotak("1003", "DAERAH", "Klang (DEMO)", "10", 101.25, 2.90, 101.50, 3.15),
    kotak("1002", "DAERAH", "Gombak (DEMO)", "10", 101.55, 3.24, 101.78, 3.40),
    kotak("1401", "DAERAH", "Kuala Lumpur (DEMO)", "14", 101.615, 3.045, 101.76, 3.24),
    kotak("0701", "DAERAH", "Timur Laut (DEMO)", "07", 100.24, 5.33, 100.35, 5.49),
]}
print("kawasan", call("PUT", "/api/pentadbiran/kawasan?sumber=DEMO", admin, fc)[0])

# ------------------------------------------------------------------ companies, vehicles, drivers
for sid, nama, lesen in [("SYK007", "Teksi Bandaraya KL Sdn Bhd", "LPKP-TK-2201"), ("SYK008", "Kereta Sewa Utara Sdn Bhd", "LPKP-KS-3302"),
                         ("SYK009", "GrabLah Mobility Sdn Bhd (DEMO)", "EHO-0009"), ("SYK010", "Tumpang Ride Sdn Bhd (DEMO)", "EHO-0010")]:
    call("POST", "/api/pentadbiran/syarikat", admin, {"id": sid, "nama": nama, "noLesen": lesen, "aktif": True})

teksi = [  # plate, company, mode, permit, seats
    ("HWA1101", "SYK007", "TEKSI", "TB", 4), ("HWA1102", "SYK007", "TEKSI", "TB", 4), ("HWA1103", "SYK007", "TEKSI", "TB", 4),
    ("HWE2201", "SYK007", "TEKSI", "TE", 4), ("HWA1104", "SYK007", "TEKSI", "TB", 4),
    ("PKS3301", "SYK008", "KERETA_SEWA", "KS", 4), ("PKS3302", "SYK008", "KERETA_SEWA", "KS", 4),
]
for no, sid, mod, kat, kap in teksi:
    d = {"noPendaftaran": no, "syarikatId": sid, "modKod": mod, "hadLajuKmj": None, "aktif": True, "kategoriPermit": kat, "noPermit": f"{kat}-{no}",
         "permitLuput": setahun, "kapasitiPenumpang": kap, "puspakomLuput": setahun, "puspakomKeputusan": "LULUS"}
    s, _ = call("POST", "/api/pentadbiran/kenderaan", admin, d)
    if s == 409:
        s, _ = call("PUT", f"/api/pentadbiran/kenderaan/{no}", admin, d)
    print("kenderaan", no, s)

# IC last digit drives the stubs: ...1 PSV expired; 6 and 8 are clean.
pemandu = [("780512105536", "Kamarul bin Ismail", "SYK007", "HWA1101"), ("820304146628", "Tan Ah Kow", "SYK007", "HWA1102"),
           ("750918085518", "Subramaniam a/l Raju", "SYK007", "HWA1103"), ("690722106641", "Zainal bin Abidin", "SYK007", "HWE2201"),
           ("860101145526", "Mohd Rizal bin Hashim", "SYK008", "PKS3301"), ("791230075538", "Ong Chee Keong", "SYK008", "PKS3302")]
for kp, nama, sid, no in pemandu:
    s, r = call("POST", "/api/pemandu", admin, {"noKp": kp, "nama": nama, "noTelefon": "013-2233445", "syarikatId": sid, "status": "AKTIF"})
    if s == 201:
        call("POST", "/api/penugasan", admin, {"pemanduId": r["id"], "noPendaftaran": no})
    print("pemandu", kp, s)

# ------------------------------------------------------------------ GPS tracks and meter trips
# (plate, driver IC, waypoints, minutes, minutes ago, waiting minutes, fare factor, meter km factor, payment)
perjalanan = [
    ("HWA1101", "780512105536", [(3.1579, 101.7116), (3.1490, 101.7130), (3.1340, 101.6860)], 16, 170, 2, 1.0, 1.0, "TUNAI"),   # KLCC > KL Sentral
    ("HWA1101", "780512105536", [(3.1340, 101.6860), (3.1180, 101.6770)], 10, 120, 0, 1.0, 1.0, "TUNAI"),                       # > Mid Valley
    ("HWA1102", "820304146628", [(3.1460, 101.7110), (3.1480, 101.6950), (3.1690, 101.6980)], 14, 140, 3, 1.45, 1.0, "TUNAI"),  # overcharged
    ("HWA1102", "820304146628", [(3.1690, 101.6980), (3.2040, 101.7000)], 12, 75, 0, 1.0, 1.0, "KAD"),                          # into Gombak
    ("HWA1103", "750918085518", [(3.1070, 101.6070), (3.0730, 101.6070)], 11, 100, 1, 1.0, 2.2, "TUNAI"),                       # meter km != GPS
    ("HWE2201", "690722106641", [(3.1579, 101.7116), (3.1180, 101.6770), (3.0730, 101.6070)], 28, 160, 4, 1.0, 1.0, "KAD"),     # PSV expired
    ("PKS3301", "860101145526", [(3.0440, 101.4460), (3.0738, 101.5183), (3.1070, 101.6070)], 35, 200, 0, 1.0, 1.0, "TUNAI"),   # Klang > PJ
    ("PKS3302", "791230075538", [(5.4145, 100.3290), (5.4360, 100.3100), (5.4570, 100.3000)], 20, 90, 0, 1.0, 1.0, "TUNAI"),    # George Town
]
kedudukan, meter = [], []
for i, (no, kp, titik, minit, lalu, tunggu, faktor_tambang, faktor_km, bayar) in enumerate(perjalanan):
    sid = next(t[1] for t in teksi if t[0] == no)
    kat = next(t[3] for t in teksi if t[0] == no)
    mula = (kini - dt.timedelta(minutes=lalu)).replace(second=0)
    keping = []
    for a, b in zip(titik, titik[1:]):
        n = max(3, int(km_antara(a, b) / 0.2))
        keping += [(a[0] + (b[0] - a[0]) * j / n, a[1] + (b[1] - a[1]) * j / n) for j in range(n)]
    keping.append(titik[-1])
    langkah = minit * 60 / (len(keping) - 1)
    for j, (la, lo) in enumerate(keping):
        kedudukan.append({"masa": iso(mula + dt.timedelta(seconds=j * langkah)), "noPendaftaran": no, "syarikatId": sid, "latitud": round(la, 6),
                          "longitud": round(lo, 6), "kelajuanKmj": 0 if j == 0 else 32, "arahDarjah": 0, "statusEnjin": "ON"})
    km = sum(km_antara(a, b) for a, b in zip(keping, keping[1:]))
    tamat = mula + dt.timedelta(minutes=minit)
    if kat in ("TB", "TE"):
        s, k = call("GET", f"/api/teksi/tarif/kira?kategori={kat}&km={km:.2f}&minitMenunggu={tunggu}&masa={urllib.parse.quote(iso(mula))}", bppp)
        tambang = int((k["tambangSen"] if s == 200 else 1000) * faktor_tambang)
    else:
        tambang = int(250 * km)  # hire cars: agreed fare, no tariff check
    meter.append({"rujukan": f"MTR-{no}-{kini:%Y%m%d}-{i}", "noPendaftaran": no, "mula": iso(mula), "tamat": iso(tamat),
                  "latitudMula": titik[0][0], "longitudMula": titik[0][1], "latitudTamat": titik[-1][0], "longitudTamat": titik[-1][1],
                  "jarakKm": round(km * faktor_km, 2), "tambangSen": tambang, "masaMenungguSaat": tunggu * 60, "kaedahBayaran": bayar, "noKpPemandu": kp})

# Taxis on duty now (GPS active) and one idle taxi with no GPS (HWA1104).
for no, sid, (la, lo) in [("HWA1101", "SYK007", (3.1185, 101.6775)), ("HWA1102", "SYK007", (3.2040, 101.7000)), ("HWE2201", "SYK007", (3.0735, 101.6075))]:
    kedudukan += [{"masa": iso(kini - dt.timedelta(seconds=(5 - j) * 20)), "noPendaftaran": no, "syarikatId": sid, "latitud": la + j * 0.0004,
                   "longitud": lo + j * 0.0003, "kelajuanKmj": 25, "arahDarjah": 40, "statusEnjin": "ON"} for j in range(6)]
print("kedudukan", call("POST", "/api/telematik/kedudukan", tele, kedudukan)[0])
time.sleep(1)
s, r = call("POST", "/api/teksi/perjalanan", tele, meter)
print("perjalanan meter", s, r if s != 200 else f"diterima={r['diterima']} diabaikan={r['diabaikan']} amaran={r['amaran']}")

# ------------------------------------------------------------------ notice to the taxi operator
if not any(n["noPendaftaran"] == "HWA1102" for n in call("GET", "/api/teksi/notifikasi?semua=true", bppp)[1]):
    print("notifikasi", call("POST", "/api/teksi/notifikasi", bppp, {"noPendaftaran": "HWA1102",
          "mesej": "Teksi HWA1102 mengenakan tambang melebihi tarif meter (lebih 40%) bagi perjalanan dari Bukit Bintang ke Chow Kit. Sila kemukakan penjelasan pemandu dalam 3 hari bekerja."})[0])

# ------------------------------------------------------------------ e-hailing platforms
for sid, nama, klien, lesen in [("SYK009", "GrabLah (DEMO)", "pmhs-ehailing-ujian", "EHO-2024-0009"),
                                ("SYK010", "Tumpang (DEMO)", "pmhs-ehailing-tumpang", "EHO-2024-0010")]:
    print("platform", sid, call("PUT", "/api/ehailing/platform", admin, {"syarikatId": sid, "namaPlatform": nama, "klienId": klien, "noLesenEho": lesen,
                                                                        "lesenLuput": setahun, "aktif": True})[0])
subprocess.run([sys.executable, os.path.join(os.path.dirname(os.path.abspath(__file__)), "simulasi_ehailing.py")], check=True)
print("Selesai. Lihat /teksi, /teksi/perjalanan, /teksi/kawasan, /ehailing dan /ehailing/platform di portal.")
