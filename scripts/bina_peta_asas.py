#!/usr/bin/env python3
"""Build the self-hosted PMHS basemap (vector tiles) from open map data.

The portal's maps no longer need a public tile service. This script downloads open
OpenStreetMap-derived data for Malaysia from the Overture Maps Foundation's public bucket
(anonymous S3 reads, only the row groups inside the chosen box), converts it into a small
set of layers and runs tippecanoe to produce one PMTiles file. Martin (docker compose
service "peta-asas") serves that file and the portal relays it under /peta-asas/.

Layers (the portal style wwwroot/peta/gaya-pmhs.json draws them):
  daratan     land polygons from the coastline (the sea is the style's background), kelas
  air         water polygons and lines (ocean, lake, river, canal ...), kelas, nama
  hijau       forest, grass, wetland, sand polygons, kelas
  guna_tanah  land use polygons (park, residential, education, medical ...), kelas, nama
  bangunan    building footprints (only with --bangunan)
  jalan       roads, paths and rail, kelas (motorway ... path, rel), nama
  sempadan    country and state boundaries, tahap (2 country, 4 state)
  tempat      settlement labels (state, city, town, village, suburb), kelas, nama
  pengangkutan  rail and bus stations, ferry terminals (Overture places, confidence >= 0.7), kelas, nama

Data licence: Overture Maps data is ODbL (OpenStreetMap contributors) / CDLA. Keep the
attribution "© OpenStreetMap contributors, Overture Maps Foundation" on every map.

Needs: python packages pyarrow and shapely, and tippecanoe 2.x on PATH
(apt install tippecanoe; pip install pyarrow shapely).

Examples:
  python3 scripts/bina_peta_asas.py                          # all of Malaysia, no buildings
  python3 scripts/bina_peta_asas.py --kawasan lembah-klang --bangunan
  python3 scripts/bina_peta_asas.py --kotak-bangunan 101.2,2.7,102.0,3.45   # Malaysia, buildings in Klang Valley
  python3 scripts/bina_peta_asas.py --kotak 100.1,5.2,100.6,5.6 --keluaran data/peta/pulau-pinang.pmtiles
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.request
from urllib.parse import urlparse

try:
    import pyarrow.dataset as ds
    import pyarrow.fs as pfs
    import shapely
except ImportError:
    sys.exit("Perlu pakej python pyarrow dan shapely: pip install pyarrow shapely")

BALDI = "overturemaps-us-west-2"
URL_BALDI = f"https://{BALDI}.s3.us-west-2.amazonaws.com"

# lon_min, lat_min, lon_max, lat_max
KAWASAN = {
    "malaysia": (99.6, 0.85, 119.3, 7.4),
    "semenanjung": (99.6, 1.2, 104.6, 6.8),
    "lembah-klang": (101.2, 2.7, 102.0, 3.45),
    "pulau-pinang": (100.15, 5.1, 100.6, 5.6),
}

KELAS_JALAN = {
    "motorway": ("lebuhraya", 5), "trunk": ("utama", 5), "primary": ("primer", 7),
    "secondary": ("sekunder", 9), "tertiary": ("tertier", 10),
    "residential": ("kecil", 12), "unclassified": ("kecil", 12), "living_street": ("kecil", 12),
    "unknown": ("kecil", 13), "service": ("servis", 13), "pedestrian": ("laluan", 14),
    "footway": ("laluan", 14), "path": ("laluan", 14), "steps": ("laluan", 14),
    "cycleway": ("laluan", 14), "track": ("laluan", 13), "bridleway": ("laluan", 14),
}
KELAS_REL_ZUM = 8
KELAS_HIJAU = {"forest", "grass", "wetland", "sand", "shrub"}
ZUM_TEMPAT = {"country": 3, "region": 5, "county": 8, "locality": 8, "localadmin": 9,
              "borough": 10, "macrohood": 11, "neighborhood": 12, "microhood": 13}
# Only station categories: Overture's airport category in Malaysia also holds travel agents and
# airports placed in the wrong country, so airports come from the map labels instead.
KATEGORI_PENGANGKUTAN = {
    "bus_station": "stesen_bas", "bus_terminal": "stesen_bas", "train_station": "stesen_rel",
    "metro_station": "stesen_rel", "light_rail_and_subway_stations": "stesen_rel",
    "railway_station": "stesen_rel", "ferry_terminal": "terminal_feri",
}
YAKIN_PENGANGKUTAN_MIN = 0.7


def keluaran_terkini():
    """Newest Overture release prefix, e.g. 2026-12-16.0."""
    with urllib.request.urlopen(f"{URL_BALDI}/?list-type=2&prefix=release/&delimiter=/", timeout=60) as r:
        teks = r.read().decode()
    keluaran = sorted(re.findall(r"<Prefix>release/([^<]+)/</Prefix>", teks))
    if not keluaran:
        sys.exit("Tiada keluaran Overture dijumpai.")
    return keluaran[-1]


def sistem_fail():
    proksi = os.environ.get("HTTPS_PROXY") or os.environ.get("https_proxy")
    pilihan = {}
    if proksi:
        p = urlparse(proksi)
        if p.username:
            pilihan["proxy_options"] = {"scheme": p.scheme, "host": p.hostname, "port": p.port,
                                        "username": p.username, "password": p.password or ""}
        else:
            pilihan["proxy_options"] = f"{p.scheme}://{p.hostname}:{p.port}"
    return pfs.S3FileSystem(anonymous=True, region="us-west-2", **pilihan)


def baca(fs, keluaran, tema, jenis, kotak, lajur, penapis=None):
    """Yield record batches of one Overture type inside the box (row groups pruned by bbox)."""
    x0, y0, x1, y1 = kotak
    d = ds.dataset(f"{BALDI}/release/{keluaran}/theme={tema}/type={jenis}", filesystem=fs, format="parquet")
    f = ((ds.field("bbox", "xmin") <= x1) & (ds.field("bbox", "xmax") >= x0)
         & (ds.field("bbox", "ymin") <= y1) & (ds.field("bbox", "ymax") >= y0))
    if penapis is not None:
        f = f & penapis
    yield from d.to_batches(columns=lajur + ["geometry"], filter=f, batch_size=20000)


def nama_utama(n):
    """Primary name, or the Malay/English name when the primary one is not in Latin script.

    The vendored map fonts (Noto Sans) cover Latin only, so a Chinese or Tamil station name
    would show as an empty label.
    """
    if not isinstance(n, dict):
        return None
    utama = n.get("primary")
    if utama and any(ord(c) > 0x24F for c in utama):
        biasa = n.get("common") or {}
        biasa = dict(biasa) if not isinstance(biasa, dict) else biasa
        for bahasa in ("ms", "en"):
            if biasa.get(bahasa):
                return biasa[bahasa]
    return utama


class Penulis:
    """GeoJSONSeq writer for one layer."""

    def __init__(self, folder, lapisan):
        self.laluan = os.path.join(folder, lapisan + ".geojsonl")
        self.fail = open(self.laluan, "w", encoding="utf-8")
        self.bilangan = 0

    def tulis(self, geom_json, sifat):
        sifat = {k: v for k, v in sifat.items() if v is not None}
        self.fail.write('{"type":"Feature","properties":' + json.dumps(sifat, ensure_ascii=False)
                        + ',"geometry":' + geom_json + "}\n")
        self.bilangan += 1

    def tutup(self):
        self.fail.close()


def geometri(batch, jenis_dibenar=None):
    geoms = shapely.from_wkb(batch.column("geometry").to_numpy(zero_copy_only=False))
    if jenis_dibenar is not None:
        jenis = shapely.get_type_id(geoms)
        geoms = [g if t in jenis_dibenar else None for g, t in zip(geoms, jenis)]
    return [None if g is None else shapely.to_geojson(shapely.set_precision(g, 1e-6)) for g in geoms]


POLIGON = {3, 6}
GARISAN = {1, 5}


def jana_jubin(args, kotak, keluaran, kerja, penulis):
    """One tippecanoe run per minimum zoom, then tile-join merges them into one PMTiles.

    Each feature only appears from its layer's minimum zoom (motorways from z5, side roads
    from z12 ...). tippecanoe's per-feature "tippecanoe": {"minzoom"} member is not used
    because the Ubuntu 2.49 build drops most features when it is present.
    """
    os.makedirs(os.path.dirname(os.path.abspath(args.keluaran)), exist_ok=True)
    kumpulan = {}
    for (nama, zum), p in penulis.items():
        if p.bilangan:
            kumpulan.setdefault(zum, []).append((nama, p.laluan))
    bahagian = []
    for zum, fail in sorted(kumpulan.items()):
        out = os.path.join(kerja, f"bahagian-z{zum}.pmtiles")
        perintah = ["tippecanoe", "-o", out, "--force", f"-Z{min(zum, args.zum_maks)}", f"-z{args.zum_maks}",
                    "--drop-densest-as-needed", "--extend-zooms-if-still-dropping",
                    "--simplify-only-low-zooms", "--no-tile-stats", "-P", "-q",
                    f"--clip-bounding-box={kotak[0]},{kotak[1]},{kotak[2]},{kotak[3]}"]
        for nama, laluan in fail:
            perintah += ["-L", f"{nama}:{laluan}"]
        print(f"tippecanoe z{zum}+: {', '.join(n for n, _ in fail)}")
        hasil = subprocess.run(perintah)
        if hasil.returncode != 0:
            if hasil.returncode == 110:
                print("  (tiada ciri dalam kotak, dilangkau)")
                continue
            sys.exit(f"tippecanoe gagal ({hasil.returncode})")
        bahagian.append(out)
    subprocess.run(["tile-join", "-o", args.keluaran, "--force", "-q", "--no-tile-size-limit",
                    "-n", "PMHS peta asas", "-N", f"Overture Maps {keluaran}, kotak {kotak}",
                    "-A", "© OpenStreetMap contributors, Overture Maps Foundation"] + bahagian, check=True)


def bina(args):
    kotak = tuple(float(v) for v in args.kotak.split(",")) if args.kotak else KAWASAN[args.kawasan]
    keluaran = args.keluaran_overture or keluaran_terkini()
    print(f"Overture {keluaran}, kotak {kotak}")
    fs = sistem_fail()
    kerja = args.folder_kerja or tempfile.mkdtemp(prefix="peta-asas-")
    os.makedirs(kerja, exist_ok=True)
    penulis = {}

    class Lapisan:
        """Routes features of one layer to one file per minimum zoom (see jana_jubin)."""

        def __init__(self, nama):
            self.nama = nama
            self.bilangan = 0

        def tulis(self, geom_json, sifat, zum_min=None):
            if geom_json is None:
                return
            zum = max(3, zum_min or 3)
            kunci = (self.nama, zum)
            if kunci not in penulis:
                penulis[kunci] = Penulis(kerja, f"{self.nama}-z{zum}")
            penulis[kunci].tulis(geom_json, sifat)
            self.bilangan += 1

    lapisan = {}

    def w(nama):
        if nama not in lapisan:
            lapisan[nama] = Lapisan(nama)
        return lapisan[nama]

    mula = time.time()
    # Water: polygons and lines.
    for b in baca(fs, keluaran, "base", "water", kotak, ["subtype", "class", "names"]):
        g = geometri(b, POLIGON | GARISAN)
        for gj, sub, nm in zip(g, b.column("subtype").to_pylist(), b.column("names").to_pylist()):
            garisan = gj is not None and ('"LineString"' in gj[:40] or '"MultiLineString"' in gj[:40])
            zum = None if sub == "ocean" else (12 if garisan and sub == "stream" else (10 if garisan else 6))
            w("air").tulis(gj, {"kelas": sub, "nama": nama_utama(nm)}, zum)
    print(f"  air {w('air').bilangan} ({time.time() - mula:.0f} s)")

    for b in baca(fs, keluaran, "base", "land", kotak, ["subtype", "class"]):
        g = geometri(b, POLIGON)
        for gj, sub, kl in zip(g, b.column("subtype").to_pylist(), b.column("class").to_pylist()):
            if sub in KELAS_HIJAU:
                w("hijau").tulis(gj, {"kelas": sub}, 9)
            elif sub == "land":
                # Coastline land polygons: the style paints the sea as the background colour.
                w("daratan").tulis(gj, {"kelas": kl}, 8 if kl == "islet" else 3)
    print(f"  daratan {w('daratan').bilangan}, hijau {w('hijau').bilangan} ({time.time() - mula:.0f} s)")

    for b in baca(fs, keluaran, "base", "land_use", kotak, ["subtype", "names"]):
        g = geometri(b, POLIGON)
        for gj, sub, nm in zip(g, b.column("subtype").to_pylist(), b.column("names").to_pylist()):
            w("guna_tanah").tulis(gj, {"kelas": sub, "nama": nama_utama(nm)}, 10)
    print(f"  guna_tanah {w('guna_tanah').bilangan} ({time.time() - mula:.0f} s)")

    for b in baca(fs, keluaran, "transportation", "segment", kotak, ["subtype", "class", "names"]):
        g = geometri(b, GARISAN)
        for gj, sub, kl, nm in zip(g, b.column("subtype").to_pylist(), b.column("class").to_pylist(),
                                   b.column("names").to_pylist()):
            if sub == "rail":
                if kl in ("standard_gauge", "narrow_gauge", "light_rail", "subway", "monorail", "funicular", "tram"):
                    w("jalan").tulis(gj, {"kelas": "rel", "jenis": kl, "nama": nama_utama(nm)}, KELAS_REL_ZUM)
                continue
            if sub != "road":
                continue
            kelas, zum = KELAS_JALAN.get(kl or "unknown", ("kecil", 13))
            w("jalan").tulis(gj, {"kelas": kelas, "nama": nama_utama(nm)}, zum)
    print(f"  jalan {w('jalan').bilangan} ({time.time() - mula:.0f} s)")

    if args.bangunan or args.kotak_bangunan:
        kotak_b = tuple(float(v) for v in args.kotak_bangunan.split(",")) if args.kotak_bangunan else kotak
        for b in baca(fs, keluaran, "buildings", "building", kotak_b, []):
            for gj in geometri(b, POLIGON):
                w("bangunan").tulis(gj, {}, 13)
        print(f"  bangunan {w('bangunan').bilangan} ({time.time() - mula:.0f} s)")

    for b in baca(fs, keluaran, "divisions", "division_boundary", kotak, ["subtype", "admin_level"]):
        g = geometri(b, GARISAN)
        for gj, sub in zip(g, b.column("subtype").to_pylist()):
            if sub in ("country", "region"):
                w("sempadan").tulis(gj, {"tahap": 2 if sub == "country" else 4}, 3 if sub == "country" else 5)
    print(f"  sempadan {w('sempadan').bilangan} ({time.time() - mula:.0f} s)")

    for b in baca(fs, keluaran, "divisions", "division", kotak, ["subtype", "class", "names", "country"]):
        g = geometri(b, {0})
        for gj, sub, kl, nm in zip(g, b.column("subtype").to_pylist(), b.column("class").to_pylist(),
                                   b.column("names").to_pylist()):
            if sub not in ZUM_TEMPAT or not nama_utama(nm):
                continue
            zum = ZUM_TEMPAT[sub]
            if sub == "locality" and kl in ("city", "town"):
                zum = 6 if kl == "city" else 8
            elif sub == "locality":
                zum = 11
            w("tempat").tulis(gj, {"kelas": kl if sub == "locality" and kl else sub, "nama": nama_utama(nm)}, zum)
    print(f"  tempat {w('tempat').bilangan} ({time.time() - mula:.0f} s)")

    for b in baca(fs, keluaran, "places", "place", kotak, ["basic_category", "names", "confidence"]):
        g = geometri(b, {0})
        for gj, kat, nm, yakin in zip(g, b.column("basic_category").to_pylist(), b.column("names").to_pylist(),
                                      b.column("confidence").to_pylist()):
            kelas = KATEGORI_PENGANGKUTAN.get(kat or "")
            if kelas and (yakin or 0) >= YAKIN_PENGANGKUTAN_MIN and nama_utama(nm):
                w("pengangkutan").tulis(gj, {"kelas": kelas, "nama": nama_utama(nm)}, 13)
    print(f"  pengangkutan {w('pengangkutan').bilangan} ({time.time() - mula:.0f} s)")

    for p in penulis.values():
        p.tutup()
    jana_jubin(args, kotak, keluaran, kerja, penulis)
    if not args.folder_kerja:
        shutil.rmtree(kerja, ignore_errors=True)
    print(f"Siap: {args.keluaran} ({os.path.getsize(args.keluaran) / 1e6:.1f} MB, {time.time() - mula:.0f} s)")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--kawasan", choices=sorted(KAWASAN), default="malaysia")
    ap.add_argument("--kotak", help="lon_min,lat_min,lon_max,lat_max (ganti --kawasan)")
    ap.add_argument("--bangunan", action="store_true", help="sertakan tapak bangunan (fail jauh lebih besar)")
    ap.add_argument("--kotak-bangunan", help="tapak bangunan hanya dalam kotak ini, cth. Lembah Klang 101.2,2.7,102.0,3.45")
    ap.add_argument("--zum-maks", type=int, default=14)
    ap.add_argument("--keluaran-overture", help="cth. 2026-12-16.0 (lalai: terkini)")
    ap.add_argument("--keluaran", default="data/peta/malaysia.pmtiles")
    ap.add_argument("--folder-kerja", help="simpan fail GeoJSON perantaraan di sini (untuk semakan)")
    args = ap.parse_args()
    if shutil.which("tippecanoe") is None:
        sys.exit("tippecanoe tiada dalam PATH (apt install tippecanoe).")
    bina(args)


if __name__ == "__main__":
    main()
