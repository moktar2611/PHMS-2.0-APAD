#!/usr/bin/env python3
"""Demo data for Pengiraan Dana ISBSF/SBST (SF-DANA) and Mod Pelancongan (SF-PEL). Standard library plus the psql client.

Dana: adds stage-bus route T101 to SYK002 and a rural operator SYK006 with route P10, then BACKFILLS last month's
trips straight into bas.perjalanan (PMHS has no history on a fresh database, and the API only creates trips for today
and tomorrow). DEMO ONLY: never run the backfill against a real database. Outcomes are pseudo-random but repeatable:
SYK002 runs a little late (punctuality below the 90% target), SYK006 is on target. It then creates an SBST contract
for SYK002 (T100, T101) and an ISBSF contract for SYK006 (P10), generates both claims for last month, submits them,
opens a dispute on one SYK002 trip that was not run, and takes the SYK006 claim through verification and approval.

Pelancongan: two tour operators (SYK004 Kuala Lumpur, SYK005 Kuching) with BP coaches and TPP cars, TOBTAB licences
(one valid, one expired per the MOTAC stub), drivers, a tourism permit zone for the Klang Valley and GPS tracks that
raise speeding, leaving-permit-zone, expired PUSPAKOM and expired TOBTAB alerts, plus a notice to an operator.

Usage: python3 scripts/data_demo_dana_pel.py   (after data_demo_pdp.py and data_demo_bas_brg.py)
Env: PMHS_DB (default postgresql://pmhs:pmhs-dev-only@localhost:5432/pmhs). Needs Keycloak and Pmhs.Api running.
"""
import datetime as dt, json, os, random, subprocess, time, urllib.error, urllib.parse, urllib.request

API = "http://localhost:5100"
KC = "http://localhost:8080/realms/pmhs/protocol/openid-connect/token"
DB = os.environ.get("PMHS_DB", "postgresql://pmhs:pmhs-dev-only@localhost:5432/pmhs")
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


def sql(q):
    return subprocess.run(["psql", DB, "-v", "ON_ERROR_STOP=1", "-qAtc", q], check=True, capture_output=True, text=True).stdout.strip()


def iso(t):
    return t.astimezone(dt.timezone.utc).isoformat().replace("+00:00", "Z")


admin = token("pmhs-pentadbir-ujian", "pmhs-pentadbir-dev-secret")
bppp = token("pmhs-pemantau-ujian", "pmhs-pemantau-dev-secret")
tele = token("pmhs-telematik-ujian", "pmhs-telematik-dev-secret")
kini = dt.datetime.now(dt.timezone.utc).replace(microsecond=0)
hari_ini = kini.astimezone(MYT).date()
bulan = (hari_ini.replace(day=1) - dt.timedelta(days=1)).replace(day=1)
akhir_bulan = hari_ini.replace(day=1) - dt.timedelta(days=1)
setahun = (hari_ini + dt.timedelta(days=365)).isoformat()

# =================================================================================== DANA
call("POST", "/api/pentadbiran/syarikat", admin, {"id": "SYK006", "nama": "Bas Desa Perak Sdn Bhd", "noLesen": "LPKP-13579", "aktif": True})
for no, sid in [("BKK11", "SYK002"), ("BKK12", "SYK002"), ("ADB606", "SYK006"), ("ADB607", "SYK006")]:
    call("POST", "/api/pentadbiran/kenderaan", admin, {"noPendaftaran": no, "syarikatId": sid, "modKod": "BAS_HENTI", "hadLajuKmj": None, "aktif": True,
                                                       "kategoriPermit": "BB", "noPermit": f"BB-{no}", "permitLuput": setahun, "kapasitiPenumpang": 44})

hentian = [("KLG-TERMINAL", "Terminal Klang Sentral", 3.0440, 101.4460), ("SA-SEK7", "Hentian Seksyen 7 Shah Alam", 3.0738, 101.5183),
           ("SBJ-USJ", "Terminal Subang Jaya", 3.0450, 101.5850),
           ("PRK-SLIM", "Terminal Slim River", 3.8250, 101.4040), ("PRK-BHRU", "Hentian Behrang", 3.7640, 101.4600), ("PRK-TJMALIM", "Terminal Tanjung Malim", 3.6850, 101.5180)]
for kod, nama, la, lo in hentian:
    call("POST", "/api/bas/hentian", bppp, {"kod": kod, "nama": nama, "jenis": "TERMINAL" if "Terminal" in nama else "HENTIAN", "latitud": la, "longitud": lo, "radiusM": 60, "aktif": True})


def laluan(sid, kod, nama, hentian_kod, minit, jadual):
    ada = {l["kod"]: l["id"] for l in call("GET", f"/api/bas/laluan?syarikat={sid}", admin)[1]}
    if kod not in ada:
        s, r = call("POST", "/api/bas/laluan", admin, {"syarikatId": sid, "kod": kod, "nama": nama, "kategoriPermit": "BB", "aktif": True})
        ada[kod] = r["id"]
        call("PUT", f"/api/bas/laluan/{ada[kod]}/hentian", admin, [{"kodHentian": h, "minitDariMula": m} for h, m in zip(hentian_kod, minit)])
        for i, masa in enumerate(jadual):
            call("POST", f"/api/bas/laluan/{ada[kod]}/jadual", admin, {"kod": f"{kod}-{i + 1:02d}", "masaBertolak": masa, "hari": [1, 2, 3, 4, 5, 6, 7],
                                                                        "sahDari": bulan.isoformat(), "aktif": True})
    return ada[kod]


separuh_jam = [f"{h:02d}:{m:02d}" for h in range(6, 22) for m in (0, 30)]
t101 = laluan("SYK002", "T101", "Klang - Shah Alam - Subang Jaya", ["KLG-TERMINAL", "SA-SEK7", "SBJ-USJ"], [0, 25, 50], separuh_jam)
p10 = laluan("SYK006", "P10", "Slim River - Tanjung Malim", ["PRK-SLIM", "PRK-BHRU", "PRK-TJMALIM"], [0, 20, 40],
             ["06:15", "07:30", "09:00", "10:30", "12:00", "13:30", "15:00", "16:30", "18:00", "19:30"])
t100 = next(l["id"] for l in call("GET", "/api/bas/laluan?syarikat=SYK002", admin)[1] if l["kod"] == "T100")
sql(f"UPDATE bas.jadual SET sah_dari = LEAST(sah_dari, '{bulan}') WHERE laluan_id IN ({t100}, {t101}, {p10})")

# Backfill last month (DEMO ONLY). Repeatable outcomes per route profile: (on time, compliant, not run, cancelled).
profil = {t100: (0.84, 0.97, 0.020, 0.006), t101: (0.86, 0.975, 0.015, 0.004), p10: (0.94, 0.985, 0.010, 0.0)}
bas = {t100: ["BKK9", "BKK10"], t101: ["BKK11", "BKK12"], p10: ["ADB606", "ADB607"]}
if sql(f"SELECT count(*) FROM bas.perjalanan WHERE laluan_id IN ({t100}, {t101}, {p10}) AND tarikh BETWEEN '{bulan}' AND '{akhir_bulan}'") == "0":
    rnd = random.Random(2026)
    baris = []
    for lid in (t100, t101, p10):
        jadual = [r.split("|") for r in sql(f"SELECT j.id, masa_bertolak, (SELECT max(minit_dari_mula) FROM bas.laluan_hentian WHERE laluan_id = {lid}), "
                                            f"(SELECT count(*) FROM bas.laluan_hentian WHERE laluan_id = {lid}), bas.jarak_laluan_km({lid}), syarikat_id "
                                            f"FROM bas.jadual j JOIN bas.laluan l ON l.id = j.laluan_id WHERE j.laluan_id = {lid}").splitlines()]
        tepat_p, patuh_p, tidak_p, batal_p = profil[lid]
        d = bulan
        while d <= akhir_bulan:
            for jid, masa, tempoh, nhentian, km, sid in jadual:
                h, m = int(masa[:2]), int(masa[3:5])
                mula = dt.datetime(d.year, d.month, d.day, h, m, tzinfo=MYT)
                tiba = mula + dt.timedelta(minutes=int(tempoh))
                x = rnd.random()
                no = rnd.choice(bas[lid])
                if x < batal_p:
                    baris.append(f"({jid},{lid},'{sid}','{d}','{iso(mula)}','{iso(tiba)}','{no}','DIBATALKAN',NULL,NULL,NULL,{nhentian},0,{km},NULL,NULL,NULL,NULL,NULL,'Jalan ditutup kerana banjir kilat')")
                elif x < batal_p + tidak_p:
                    baris.append(f"({jid},{lid},'{sid}','{d}','{iso(mula)}','{iso(tiba)}','{no}','TIDAK_DIJALANKAN',NULL,NULL,NULL,{nhentian},0,{km},0,false,false,NULL,NULL,NULL)")
                else:
                    tepat = rnd.random() < tepat_p
                    lewat = rnd.randint(-40, 240) if tepat else rnd.randint(330, 1500)
                    patuh = rnd.random() < patuh_p
                    pax = rnd.randint(4, 38) if lid != p10 else rnd.randint(2, 22)
                    sb = iso(mula + dt.timedelta(seconds=lewat))
                    st = iso(tiba + dt.timedelta(seconds=lewat + rnd.randint(-120, 300)))
                    baris.append(f"({jid},{lid},'{sid}','{d}','{iso(mula)}','{iso(tiba)}','{no}','SELESAI','{sb}','{st}',{lewat},{nhentian},"
                                 f"{nhentian if patuh else int(nhentian) - 1},{km},{float(km) * rnd.uniform(0.98, 1.04):.2f},{str(tepat).lower()},{str(patuh).lower()},"
                                 f"{pax},{pax * rnd.choice([100, 150, 150, 200])},NULL)")
            d += dt.timedelta(days=1)
    for i in range(0, len(baris), 500):
        sql("INSERT INTO bas.perjalanan (jadual_id, laluan_id, syarikat_id, tarikh, rancang_bertolak, rancang_tiba, no_pendaftaran, status, sebenar_bertolak, "
            "sebenar_tiba, lewat_bertolak_saat, hentian_jumlah, hentian_dilawati, jarak_rancang_km, jarak_sebenar_km, tepat_masa, patuh, penumpang, "
            "kutipan_tambang_sen, sebab_batal) VALUES " + ",".join(baris[i:i + 500]))
    sql(f"UPDATE bas.perjalanan SET sumber_penumpang = 'ETM', dinilai_pada = now() WHERE tarikh BETWEEN '{bulan}' AND '{akhir_bulan}' AND laluan_id IN ({t100}, {t101}, {p10})")
    print("perjalanan bulan lalu diisi:", len(baris))

kontrak = {k["noKontrak"]: k["id"] for k in call("GET", "/api/dana/kontrak", bppp)[1]}
for no, sid, skim, kadar, laluan_kod, tepat, patuh in [("APAD/SBST/2026/014", "SYK002", "SBST", 265, ["T100", "T101"], 90, 95),
                                                      ("APAD/ISBSF/2026/031", "SYK006", "ISBSF", 180, ["P10"], 85, 95)]:
    if no not in kontrak:
        s, r = call("POST", "/api/dana/kontrak", bppp, {"noKontrak": no, "syarikatId": sid, "skim": skim, "kadarSenPerKm": kadar, "kodLaluan": laluan_kod,
                                                        "sahDari": bulan.replace(month=1).isoformat(), "sasaranTepatMasaPeratus": tepat, "sasaranPatuhPeratus": patuh, "aktif": True})
        print("kontrak", no, s, r)
        kontrak[no] = r["id"]

tuntutan = {(t["kontrakId"]): t for t in call("GET", "/api/dana/tuntutan", bppp)[1]}
for no in ("APAD/SBST/2026/014", "APAD/ISBSF/2026/031"):
    kid = kontrak[no]
    if kid not in tuntutan:
        s, r = call("POST", "/api/dana/tuntutan", admin, {"kontrakId": kid, "bulan": bulan.strftime("%Y-%m")})
        print("tuntutan", no, s, r)
        tid = r["id"]
        print(" hantar", call("POST", f"/api/dana/tuntutan/{tid}/hantar", admin)[0])
        butiran = call("GET", f"/api/dana/tuntutan/{tid}", admin)[1]
        if no.startswith("APAD/SBST"):
            tidak = next(b for b in butiran["baris"] if b["status"] == "TIDAK_DIJALANKAN")
            print(" pertikaian", call("POST", f"/api/dana/tuntutan/{tid}/pertikaian", admin,
                                      {"perjalananId": tidak["perjalananId"], "sebab": "Bas BKK10 dijalankan seperti jadual tetapi peranti telematik terputus; laporan ETM 112 penumpang dilampirkan."})[0])
        else:
            print(" sahkan", call("POST", f"/api/dana/tuntutan/{tid}/sahkan", bppp, {"catatan": "Semakan BPPP lengkap"})[0])
            print(" luluskan", call("POST", f"/api/dana/tuntutan/{tid}/luluskan", admin, {"catatan": None})[0])

# =================================================================================== PELANCONGAN
for sid, nama, lesen in [("SYK004", "Mesra Tours & Travel Sdn Bhd", "LPKP-55001"), ("SYK005", "Borneo Holiday Coaches Sdn Bhd", "LPKP-88002")]:
    call("POST", "/api/pentadbiran/syarikat", admin, {"id": sid, "nama": nama, "noLesen": lesen, "aktif": True})
lalu = lambda n: (hari_ini - dt.timedelta(days=n)).isoformat()
depan = lambda n: (hari_ini + dt.timedelta(days=n)).isoformat()
for no, sid, mod, kat, kap, pusp in [("WTB1188", "SYK004", "BAS_PERSIARAN", "BP", 44, depan(140)), ("WTB2257", "SYK004", "BAS_PERSIARAN", "BP", 40, lalu(9)),
                                     ("WTP3318", "SYK004", "KERETA_PELANCONGAN", "TPP", 4, depan(200)), ("QAA7711", "SYK005", "BAS_PERSIARAN", "BP", 30, depan(60)),
                                     ("QAB8822", "SYK005", "KERETA_PELANCONGAN", "TPP", 6, depan(90))]:
    d = {"noPendaftaran": no, "syarikatId": sid, "modKod": mod, "hadLajuKmj": None, "aktif": True, "kategoriPermit": kat, "noPermit": f"{kat}-{no}",
         "permitLuput": setahun if no != "QAB8822" else depan(18), "kapasitiPenumpang": kap, "puspakomLuput": pusp, "puspakomKeputusan": "LULUS"}
    s, _ = call("POST", "/api/pentadbiran/kenderaan", admin, d)
    if s == 400:
        call("PUT", f"/api/pentadbiran/kenderaan/{no}", admin, d)
for sid, lesen in [("SYK004", "KPK/LN 7128"), ("SYK005", "KPK/LN 3341")]:
    print("tobtab", sid, call("PUT", f"/api/pelancongan/tobtab/{sid}", bppp, {"noLesen": lesen}))

senarai = {p["noKp"]: p["id"] for p in call("GET", "/api/pemandu?halaman=1", admin)[1]["pemandu"]}
for kp, nama, sid, no in [("800909105536", "Kamarul Ariffin bin Yusof", "SYK004", "WTB1188"), ("920404145513", "Tan Mei Ling", "SYK004", "WTP3318"),
                          ("770606135521", "Awang anak Jugah", "SYK005", "QAA7711")]:
    if kp not in senarai:
        s, r = call("POST", "/api/pemandu", admin, {"noKp": kp, "nama": nama, "noTelefon": "013-2223344", "syarikatId": sid, "status": "AKTIF"})
        senarai[kp] = r["id"]
        call("POST", "/api/penugasan", admin, {"pemanduId": senarai[kp], "noPendaftaran": no})

zon_ada = {z["nama"] for z in call("GET", "/api/pentadbiran/zon", admin)[1]}
nama_zon = "Zon permit pelancongan Lembah Klang"
if nama_zon not in zon_ada:
    poligon = {"type": "Polygon", "coordinates": [[[101.45, 2.90], [101.85, 2.90], [101.85, 3.30], [101.45, 3.30], [101.45, 2.90]]]}
    print("zon", call("POST", "/api/pentadbiran/zon", admin, {"nama": nama_zon, "jenis": "PERMIT", "modKod": ["BAS_PERSIARAN", "KERETA_PELANCONGAN"],
                                                              "hadLajuKmj": None, "geoJson": json.dumps(poligon), "aktif": True})[0])


def jejak(no, sid, mula, titik, saat=10):
    """titik: list of (lat, lon, km/h)."""
    return [{"masa": iso(mula + dt.timedelta(seconds=i * saat)), "noPendaftaran": no, "syarikatId": sid, "latitud": la, "longitud": lo, "kelajuanKmj": v,
             "arahDarjah": 0, "statusEnjin": "ON"} for i, (la, lo, v) in enumerate(titik)]


k = []
# WTB1188 on the PLUS highway near Rawang: 105 km/h for two minutes (coach limit 90).
k += jejak("WTB1188", "SYK004", kini - dt.timedelta(minutes=6), [(3.300 + i * 0.0029, 101.575 - i * 0.0004, 105 if 4 <= i <= 16 else 85) for i in range(30)])
# WTB2257 leaving Batu Caves with an expired PUSPAKOM inspection.
k += jejak("WTB2257", "SYK004", kini - dt.timedelta(minutes=4), [(3.2374 + i * 0.0003, 101.6839 + i * 0.0002, 0 if i < 5 else 24) for i in range(20)])
# WTP3318 drives from Putrajaya south out of the Klang Valley permit zone.
k += jejak("WTP3318", "SYK004", kini - dt.timedelta(minutes=10), [(2.935 - i * 0.0012, 101.69, 80) for i in range(60)])
# QAA7711 at the Kuching Waterfront: the operator's TOBTAB licence has expired at MOTAC (stub).
k += jejak("QAA7711", "SYK005", kini - dt.timedelta(minutes=3), [(1.5580 + i * 0.0002, 110.3440 + i * 0.0003, 0 if i < 4 else 28) for i in range(16)])
print("kedudukan", call("POST", "/api/telematik/kedudukan", tele, k)[0])

time.sleep(2)
amaran = call("GET", "/api/amaran?syarikat=SYK004&semua=true", bppp)[1]
laju = next((a for a in amaran if a["noPendaftaran"] == "WTB1188"), None)
if not any(n["noPendaftaran"] == "WTB1188" for n in call("GET", "/api/pelancongan/notifikasi?semua=true", bppp)[1]):
    print("notifikasi", call("POST", "/api/pelancongan/notifikasi", bppp, {"noPendaftaran": "WTB1188", "sasaran": "PENGENDALI",
                                                                        "mesej": "Bas persiaran WTB1188 direkodkan 105 km/j di Lebuhraya PLUS dekat Rawang. Sila beri amaran kepada pemandu dan kemukakan tindakan dalam 3 hari bekerja.",
                                                                        "amaranId": laju["id"] if laju else None})[0])
print("selesai: amaran dokumen (PUSPAKOM, TOBTAB) muncul selepas pusingan penilaian seterusnya (~60 s)")
