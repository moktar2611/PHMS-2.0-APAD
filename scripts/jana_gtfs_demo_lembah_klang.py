#!/usr/bin/env python3
"""
DEMO rail timetable for the Journey Planner (GTFS zip), Klang Valley.

NOT an official timetable. It lets the planner be shown and tested before APAD loads the official feeds
(Prasarana and KTMB publish GTFS on data.gov.my: https://api.data.gov.my/gtfs-static/prasarana?category=rapid-rail-kl,
https://api.data.gov.my/gtfs-static/ktmb). Lines are shortened; station positions are approximate (Overture Maps /
OpenStreetMap contributors); headways and running times are GUESSES. ERL publishes no open GTFS that we know of, so the
ERL part here is the only way to show it until ERL Sdn Bhd provides one.

Usage:  python3 scripts/jana_gtfs_demo_lembah_klang.py [out.zip]
Then in the portal: Journey Planner > Rangkaian & mod > new feed "DEMO_LEMBAH_KLANG" > upload the zip.
"""
import datetime as dt
import io
import sys
import zipfile

# (stop_id, name, lat, lon)
STESEN = {
    # LRT Kelana Jaya line (part)
    "KJ24": ("Kelana Jaya", 3.11250, 101.60389),
    "KJ23": ("Taman Bahagia", 3.11056, 101.61250),
    "KJ22": ("Taman Paramount", 3.10444, 101.62306),
    "KJ21": ("Asia Jaya", 3.10417, 101.63778),
    "KJ20": ("Taman Jaya", 3.10389, 101.64500),
    "KJ19": ("Universiti", 3.11444, 101.66200),
    "KJ18": ("Kerinchi", 3.11564, 101.66824),
    "KJ17": ("Abdullah Hukum", 3.11892, 101.67337),
    "KJ16": ("Bangsar", 3.12766, 101.67898),
    "KJ15": ("KL Sentral", 3.13436, 101.68630),
    "KJ14": ("Pasar Seni", 3.14237, 101.69535),
    "KJ13": ("Masjid Jamek", 3.14940, 101.69640),
    "KJ12": ("Dang Wangi", 3.15667, 101.70167),
    "KJ11": ("Kampung Baru", 3.16111, 101.70639),
    "KJ10": ("KLCC", 3.15917, 101.71389),
    # MRT Kajang line (part)
    "KG15": ("Muzium Negara", 3.13750, 101.68730),
    "KG16": ("Pasar Seni", 3.14260, 101.69500),
    "KG17": ("Merdeka", 3.14220, 101.70222),
    "KG18A": ("Bukit Bintang", 3.14608, 101.71051),
    "KG20": ("Tun Razak Exchange (TRX)", 3.14240, 101.72000),
    "KG21": ("Cochrane", 3.13261, 101.72296),
    "KG22": ("Maluri", 3.12424, 101.72712),
    # KL Monorail
    "MR1": ("KL Sentral (Monorel)", 3.13280, 101.68760),
    "MR2": ("Tun Sambanthan", 3.13100, 101.69050),
    "MR3": ("Maharajalela", 3.13870, 101.69900),
    "MR4": ("Hang Tuah", 3.13975, 101.70600),
    "MR5": ("Imbi", 3.14281, 101.70953),
    "MR6": ("Bukit Bintang (Monorel)", 3.14494, 101.71073),
    "MR7": ("Raja Chulan", 3.15085, 101.71033),
    "MR8": ("Bukit Nanas", 3.15638, 101.70484),
    "MR9": ("Medan Tuanku", 3.15920, 101.69872),
    "MR10": ("Chow Kit", 3.16722, 101.69806),
    "MR11": ("Titiwangsa", 3.17306, 101.69528),
    # KTM Komuter Seremban line (part)
    "KB_KL": ("Kuala Lumpur", 3.13944, 101.69333),
    "KB_KLS": ("KL Sentral (Komuter)", 3.13273, 101.68320),
    "KB01": ("Mid Valley", 3.11833, 101.67861),
    "KB02": ("Seputeh", 3.11333, 101.68139),
    "KB03": ("Salak Selatan", 3.09833, 101.70472),
    "KB04": ("Bandar Tasik Selatan", 3.07618, 101.71100),
    # ERL
    "ERL_KLS": ("KL Sentral (ERL)", 3.13369, 101.68576),
    "ERL_BTS": ("Bandar Tasik Selatan (ERL)", 3.07603, 101.71052),
    "ERL_PCJ": ("Putrajaya & Cyberjaya", 2.95951, 101.65739),
    "ERL_STG": ("Salak Tinggi", 2.82360, 101.71580),
    "ERL_T1": ("KLIA Terminal 1", 2.75544, 101.70518),
    "ERL_T2": ("KLIA Terminal 2", 2.74479, 101.68529),
}

# route_id, short, long, route_type, colour, [(stop, minutes from start)], headway min, first, last (HH:MM)
LALUAN = [
    ("KJ", "KJ", "LRT Laluan Kelana Jaya", 0, "E0115F",
     [(s, i * 2) for i, s in enumerate(["KJ24", "KJ23", "KJ22", "KJ21", "KJ20", "KJ19", "KJ18", "KJ17", "KJ16", "KJ15",
                                        "KJ14", "KJ13", "KJ12", "KJ11", "KJ10"])], 5, "06:00", "23:40"),
    ("KG", "KG", "MRT Laluan Kajang", 1, "047940",
     [(s, i * 2) for i, s in enumerate(["KG15", "KG16", "KG17", "KG18A", "KG20", "KG21", "KG22"])], 6, "06:00", "23:40"),
    ("MR", "MR", "KL Monorel", 12, "7DB72F",
     [(s, i * 2) for i, s in enumerate(["MR1", "MR2", "MR3", "MR4", "MR5", "MR6", "MR7", "MR8", "MR9", "MR10", "MR11"])], 7, "06:00", "23:40"),
    ("KB", "KB", "KTM Komuter Laluan Seremban", 2, "1F4E9C",
     [("KB_KL", 0), ("KB_KLS", 4), ("KB01", 8), ("KB02", 11), ("KB03", 16), ("KB04", 20)], 20, "05:30", "23:30"),
    ("XPR", "Ekspres", "KLIA Ekspres (ERL)", 2, "6A2C91",
     [("ERL_KLS", 0), ("ERL_T1", 28), ("ERL_T2", 33)], 20, "05:00", "23:40"),
    ("TRS", "Transit", "KLIA Transit (ERL)", 2, "8E5DB5",
     [("ERL_KLS", 0), ("ERL_BTS", 8), ("ERL_PCJ", 20), ("ERL_STG", 30), ("ERL_T1", 36), ("ERL_T2", 41)], 30, "05:30", "23:30"),
]


def hhmmss(minit: int) -> str:
    return f"{minit // 60:02d}:{minit % 60:02d}:00"


def minit(s: str) -> int:
    h, m = s.split(":")
    return int(h) * 60 + int(m)


def bina() -> bytes:
    hari_ini = dt.date.today()
    f = {
        "agency.txt": ["agency_id,agency_name,agency_url,agency_timezone",
                       "DEMO,DEMO Lembah Klang (bukan jadual rasmi),https://www.apad.gov.my,Asia/Kuala_Lumpur"],
        "stops.txt": ["stop_id,stop_name,stop_lat,stop_lon,location_type,wheelchair_boarding"]
                     + [f"{k},\"{n}\",{la},{lo},0,1" for k, (n, la, lo) in STESEN.items()],
        "routes.txt": ["route_id,agency_id,route_short_name,route_long_name,route_type,route_color,route_text_color"],
        "trips.txt": ["route_id,service_id,trip_id,trip_headsign,direction_id"],
        "stop_times.txt": ["trip_id,arrival_time,departure_time,stop_id,stop_sequence"],
        "frequencies.txt": ["trip_id,start_time,end_time,headway_secs"],
        "calendar.txt": ["service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date",
                         f"SETIAP_HARI,1,1,1,1,1,1,1,{(hari_ini - dt.timedelta(days=7)):%Y%m%d},{(hari_ini + dt.timedelta(days=180)):%Y%m%d}"],
    }
    for rid, pendek, panjang, jenis, warna, hentian, sela, mula, tamat in LALUAN:
        f["routes.txt"].append(f"{rid},DEMO,{pendek},{panjang},{jenis},{warna},FFFFFF")
        for arah, senarai in ((0, hentian), (1, [(s, hentian[-1][1] - m) for s, m in reversed(hentian)])):
            tid = f"{rid}_{arah}"
            papan = STESEN[senarai[-1][0]][0]
            f["trips.txt"].append(f"{rid},SETIAP_HARI,{tid},\"{papan}\",{arah}")
            for i, (s, m) in enumerate(senarai):
                f["stop_times.txt"].append(f"{tid},{hhmmss(m)},{hhmmss(m)},{s},{i + 1}")
            f["frequencies.txt"].append(f"{tid},{hhmmss(minit(mula))},{hhmmss(minit(tamat))},{sela * 60}")
    out = io.BytesIO()
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
        for nama, baris in f.items():
            z.writestr(nama, "\n".join(baris) + "\n")
    return out.getvalue()


if __name__ == "__main__":
    laluan = sys.argv[1] if len(sys.argv) > 1 else "gtfs-demo-lembah-klang.zip"
    with open(laluan, "wb") as fh:
        fh.write(bina())
    print(f"Ditulis: {laluan}")
