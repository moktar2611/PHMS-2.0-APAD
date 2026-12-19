#!/usr/bin/env python3
"""Generates the isometric vehicle-mode icons in src/Pmhs.Web/wwwroot/img/ikon/ (standard library only).

Original PMHS artwork in the visual style of the APAD portal (blue 3D vehicles on light tiles); nothing is copied
from apad.gov.my. Each vehicle is a list of 3D boxes (and wheels) projected isometrically, with lighter tops and darker
fronts. Re-run after changing a model:  python3 scripts/jana_ikon_mod.py
"""
import math, pathlib

C, S = math.cos(math.radians(30)), math.sin(math.radians(30))
OUT = pathlib.Path(__file__).resolve().parent.parent / "src/Pmhs.Web/wwwroot/img/ikon"

BIRU, BIRU_MUDA, BIRU_TUA, KACA, KELABU, HITAM, EMAS, PUTIH, MERAH = (
    "#1f56c9", "#4f86ea", "#0d2f80", "#d6e6ff", "#c9d1de", "#1d2333", "#f5b800", "#ffffff", "#d64545")


def proj(x, y, z):
    return ((x - y) * C, (x + y) * S - z)


def shade(hex_, f):
    r, g, b = (int(hex_[i:i + 2], 16) for i in (1, 3, 5))
    t = 255 if f > 0 else 0
    f = abs(f)
    return "#%02x%02x%02x" % tuple(round(v + (t - v) * f) for v in (r, g, b))


class Ikon:
    def __init__(self):
        self.items = []  # (depth, svg-element, points-for-bounds)

    def box(self, x0, y0, z0, dx, dy, dz, warna, atas=None, kanan=None, kiri=None):
        x1, y1, z1 = x0 + dx, y0 + dy, z0 + dz
        faces = [
            ([(x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1)], atas or shade(warna, .28)),   # top
            ([(x0, y1, z0), (x1, y1, z0), (x1, y1, z1), (x0, y1, z1)], kiri or warna),               # side facing viewer-left (+y)
            ([(x1, y0, z0), (x1, y1, z0), (x1, y1, z1), (x1, y0, z1)], kanan or shade(warna, -.25)),  # front (+x)
        ]
        depth = x0 + y0 + z0 + (dx + dy + dz) / 3
        for pts, col in faces:
            p = [proj(*q) for q in pts]
            self.items.append((depth, f'<polygon points="{" ".join(f"{a:.2f},{b:.2f}" for a, b in p)}" fill="{col}"/>', p))

    def panel_kiri(self, x0, z0, dx, dz, y, warna):
        """Flat rectangle on the +y side face (windows, stripes, doors)."""
        pts = [(x0, y, z0), (x0 + dx, y, z0), (x0 + dx, y, z0 + dz), (x0, y, z0 + dz)]
        p = [proj(*q) for q in pts]
        self.items.append((x0 + y + z0 + 50, f'<polygon points="{" ".join(f"{a:.2f},{b:.2f}" for a, b in p)}" fill="{warna}"/>', p))

    def panel_depan(self, y0, z0, dy, dz, x, warna):
        """Flat rectangle on the +x front face (windscreen, lights)."""
        pts = [(x, y0, z0), (x, y0 + dy, z0), (x, y0 + dy, z0 + dz), (x, y0, z0 + dz)]
        p = [proj(*q) for q in pts]
        self.items.append((x + y0 + z0 + 50, f'<polygon points="{" ".join(f"{a:.2f},{b:.2f}" for a, b in p)}" fill="{warna}"/>', p))

    def roda(self, x, y, z, r):
        for rr, col in ((r, HITAM), (r * .45, KELABU)):
            pts = [proj(x + rr * math.cos(t), y, z + rr * math.sin(t)) for t in (i * math.pi / 18 for i in range(36))]
            self.items.append((x + y + z + 60, f'<polygon points="{" ".join(f"{a:.2f},{b:.2f}" for a, b in pts)}" fill="{col}"/>', pts))

    def bayang(self, x0, y0, dx, dy):
        pts = [proj(x0, y0, 0), proj(x0 + dx, y0, 0), proj(x0 + dx, y0 + dy, 0), proj(x0, y0 + dy, 0)]
        self.items.append((-999, f'<polygon points="{" ".join(f"{a:.2f},{b:.2f}" for a, b in pts)}" fill="#13194922"/>', pts))

    def svg(self, tajuk):
        allp = [q for _, _, p in self.items for q in p]
        mx, my = min(a for a, _ in allp), min(b for _, b in allp)
        w, h = max(a for a, _ in allp) - mx, max(b for _, b in allp) - my
        pad = max(w, h) * .06
        side = max(w, h) + 2 * pad
        ox, oy = mx - pad - (side - w - 2 * pad) / 2, my - pad - (side - h - 2 * pad) / 2
        body = "\n  ".join(e for _, e, _ in sorted(self.items, key=lambda i: i[0]))
        return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="{ox:.2f} {oy:.2f} {side:.2f} {side:.2f}" role="img" aria-label="{tajuk}">\n'
                f'  <title>{tajuk}</title>\n  {body}\n</svg>\n')


def bas():
    i = Ikon(); L, W, H = 12, 2.6, 3.2
    i.bayang(-.3, -.2, L + .6, W + .5)
    i.box(0, 0, .35, L, W, H, BIRU)
    i.box(3.5, .5, H + .35, 4.0, W - 1.0, .3, KELABU)                          # roof aircon unit
    i.panel_kiri(.6, 1.7, L - 1.9, 1.3, W, KACA)                              # window band
    for k in range(1, 6):
        i.panel_kiri(.6 + k * (L - 1.9) / 6 - .06, 1.7, .12, 1.3, W, BIRU_TUA)
    i.panel_kiri(L - 1.15, .7, .8, 2.3, W, KACA)                              # door
    i.panel_kiri(0, .9, L, .25, W, EMAS)                                       # APAD gold stripe
    i.panel_depan(.25, 1.5, W - .5, 1.6, L, KACA)                             # windscreen
    i.panel_depan(.25, .7, .35, .25, L, PUTIH); i.panel_depan(W - .6, .7, .35, .25, L, PUTIH)
    i.roda(2.4, W, .55, .55); i.roda(9.4, W, .55, .55)
    return i.svg("Bas")


def lori():
    i = Ikon(); W = 2.5
    i.bayang(-.3, -.2, 13, W + .5)
    i.box(0, 0, .6, 8.6, W, 3.4, BIRU_MUDA)                                    # container
    for k in range(1, 8):
        i.panel_kiri(k * 8.6 / 8 - .05, .8, .1, 3.0, W, shade(BIRU_MUDA, -.12))
    i.box(8.6, .05, .5, .25, W - .1, .4, KELABU)                               # coupling
    i.box(8.85, 0, .45, 3.1, W, 2.9, BIRU)                                     # cab
    i.panel_kiri(9.6, 2.1, 1.3, 1.0, W, KACA)
    i.panel_depan(.2, 2.0, W - .4, 1.15, 11.95, KACA)
    i.panel_depan(.2, .75, .4, .3, 11.95, PUTIH); i.panel_depan(W - .6, .75, .4, .3, 11.95, PUTIH)
    for x in (1.6, 3.0, 10.4):
        i.roda(x, W, .55, .55)
    return i.svg("Kenderaan barangan")


def kereta(warna, papan=None, pin=False, tajuk="Teksi"):
    i = Ikon(); L, W = 4.6, 1.9
    i.bayang(-.2, -.15, L + .4, W + .3)
    i.box(0, 0, .3, L, W, .85, warna)
    i.box(1.15, .12, 1.15, 2.3, W - .24, .75, warna)
    i.panel_kiri(1.35, 1.25, .95, .55, W - .12, KACA); i.panel_kiri(2.4, 1.25, .9, .55, W - .12, KACA)
    i.panel_depan(.2, 1.2, W - .64, .6, 3.45, KACA)
    i.panel_depan(.15, .7, .35, .2, L, PUTIH); i.panel_depan(W - .5, .7, .35, .2, L, PUTIH)
    if papan:
        i.box(2.0, .6, 1.9, .7, .7, .3, papan)
    i.roda(1.0, W, .38, .38); i.roda(3.6, W, .38, .38)
    if pin:  # location pin for e-hailing booking
        i.box(2.05, .75, 2.6, .5, .5, .5, MERAH)
        i.box(2.2, .9, 2.25, .2, .2, .35, shade(MERAH, -.2))
    return i.svg(tajuk)


def bas_persiaran():
    i = Ikon(); L, W, H = 12, 2.6, 4.2
    i.bayang(-.3, -.2, L + .6, W + .5)
    i.box(0, 0, .35, L, W, H, BIRU)
    i.panel_kiri(.5, 1.35, L - 1.6, 1.05, W, KACA)
    i.panel_kiri(.5, 2.95, L - 1.0, 1.15, W, KACA)
    for k in range(1, 6):
        i.panel_kiri(.5 + k * (L - 1.0) / 6 - .06, 2.95, .12, 1.15, W, BIRU_TUA)
    i.panel_kiri(0, 2.55, L, .2, W, EMAS)
    i.panel_kiri(L - 1.0, .7, .7, 1.7, W, KACA)
    i.panel_depan(.25, 1.3, W - .5, 1.2, L, KACA)
    i.panel_depan(.25, 2.95, W - .5, 1.15, L, KACA)
    i.roda(2.4, W, .55, .55); i.roda(9.4, W, .55, .55)
    return i.svg("Kenderaan pelancongan")


def terminal():
    i = Ikon()
    i.bayang(-.5, -.5, 11, 8)
    i.box(0, 0, 0, 10, 7, .25, KELABU)                                         # platform
    i.box(.6, .5, .25, 5.5, 4.2, 3.4, "#dfe8f7", atas="#eef3fb", kanan="#b9c8e3", kiri="#dfe8f7")
    for k in range(4):
        i.panel_kiri(1.0 + k * 1.25, 1.1, .9, 1.6, 4.7, BIRU_MUDA)
    i.panel_depan(1.0, .6, 1.4, 2.1, 6.1, BIRU)                                # entrance
    i.box(.3, .2, 3.65, 6.1, 4.8, .3, BIRU)                                    # roof band
    i.box(6.1, .5, 2.6, 3.6, 6.2, .2, BIRU_MUDA)                               # bus bay canopy
    for x, y in ((6.4, .7), (9.4, .7), (6.4, 6.4), (9.4, 6.4)):
        i.box(x, y, .25, .15, .15, 2.35, KELABU)
    i.box(1.4, 5.2, .25, .2, .2, 2.0, KELABU); i.box(1.0, 5.1, 2.25, 1.1, .4, .7, EMAS)  # sign post
    return i.svg("Terminal")


def ehailing():
    return kereta("#2a7de1", pin=True, tajuk="E-hailing")


if __name__ == "__main__":
    OUT.mkdir(parents=True, exist_ok=True)
    for nama, fn in {"bas": bas, "barangan": lori, "teksi": lambda: kereta(BIRU, papan=EMAS), "pelancongan": bas_persiaran,
                     "ehailing": ehailing, "terminal": terminal}.items():
        (OUT / f"{nama}.svg").write_text(fn(), encoding="utf-8")
        print("ditulis", OUT / f"{nama}.svg")
