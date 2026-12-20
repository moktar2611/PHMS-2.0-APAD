"""Solves the public forms' anti-robot challenge (GET /api/awam/cabaran), as the portal script and the app do.

    from bukti_awam import bukti
    badan["bukti"] = bukti("http://localhost:5100")
"""
import base64, hashlib, json, urllib.request


def bukti(api):
    with urllib.request.urlopen(api.rstrip("/") + "/api/awam/cabaran") as r:
        c = json.load(r)
    if not c.get("aktif"):
        return None
    for n in range(c["maxnumber"] + 1):
        if hashlib.sha256(f"{c['salt']}{n}".encode()).hexdigest() == c["challenge"]:
            p = {"algorithm": c["algorithm"], "challenge": c["challenge"], "number": n, "salt": c["salt"], "signature": c["signature"]}
            return base64.b64encode(json.dumps(p).encode()).decode()
    raise RuntimeError("cabaran tidak dapat diselesaikan")
