#!/usr/bin/env python3
"""Checks that every text of the portal has an English version (standard library only, nothing to start).

The portal's texts are written in BM in the markup and looked up in TerjemahanEn*.cs (pages) and js/bahasa.js (scripts).
A missing entry is not an error at run time: the page shows the BM text. This check finds those gaps before a merge:
  1. every B.T("...") / B.F("...") in a .razor file, and every Bahasa.Kini / KiniF / Label text in .cs, has an entry;
  2. every pmhsT("...") in wwwroot/js has an entry;
  3. the English of every entry uses the same {0} {1} values as its BM text.

Usage: python3 scripts/semak_terjemahan.py
"""
import pathlib
import re
import sys

WEB = pathlib.Path(__file__).resolve().parent.parent / "src" / "Pmhs.Web"
STR = r'"((?:[^"\\\n]|\\.)*)"'
# Same in both languages.
SAMA = {"km/j", "Playback"}


def nyah(s):
    return re.sub(r"\\(.)", lambda m: {"n": "\n", "t": "\t"}.get(m[1], m[1]), s)


def kamus(corak, pemadan):
    hasil = {}
    for f in sorted(WEB.glob(corak)):
        for m in re.finditer(pemadan, f.read_text(encoding="utf-8-sig"), re.M):
            hasil[nyah(m[1])] = nyah(m[2])
    return hasil


def nilai(s):
    return set(re.findall(r"\{(\d+)[^}]*\}", s))


def main():
    halaman = kamus("TerjemahanEn*.cs", r"^\s*\[" + STR + r"\]\s*=\s*" + STR)
    skrip = kamus("wwwroot/js/bahasa.js", STR + r":\s*" + STR)
    masalah = []

    guna = 0
    for f in sorted(WEB.rglob("*.razor")) + sorted(WEB.glob("*.cs")):
        if {"obj", "bin"} & set(f.relative_to(WEB).parts) or f.name.startswith("TerjemahanEn"):
            continue
        s = f.read_text(encoding="utf-8-sig")
        corak = r"\bB\.[TFD]\(" if f.suffix == ".razor" else r"\bBahasa\.Kini[FD]?\("
        kunci = [m[1] for m in re.finditer(corak + STR, s)]
        if f.name == "Label.cs":
            kunci += [m[1] for m in re.finditer(r"(?<![\w.])[TFD]\(" + STR, s)]
            kunci += [m[1] for m in re.finditer(r'^\s*\((?:"[A-Za-z0-9_-]+"|\w+), ' + STR, s, re.M)]
        for k in map(nyah, kunci):
            guna += 1
            if k not in halaman:
                masalah.append(f"{f.relative_to(WEB)}: no English for {k!r}")

    for f in sorted((WEB / "wwwroot" / "js").glob("*.js")):
        if f.name == "bahasa.js":
            continue
        for m in re.finditer(r"\bpmhsT\(" + STR, f.read_text(encoding="utf-8-sig")):
            guna += 1
            if nyah(m[1]) not in skrip and m[1] not in SAMA:
                masalah.append(f"js/{f.name}: no English for {m[1]!r}")

    for sumber in (halaman, skrip):
        for k, v in sumber.items():
            if not v.strip():
                masalah.append(f"empty English for {k!r}")
            if nilai(k) != nilai(v):
                masalah.append(f"different values in {k!r} and {v!r}")

    for m in masalah:
        print("FAIL " + m)
    print(f"{guna} texts used, {len(halaman) + len(skrip)} translations, {len(masalah)} problem(s)")
    return 1 if masalah else 0


if __name__ == "__main__":
    sys.exit(main())
