#!/usr/bin/env python3
"""Fake OpenAI-compatible model server for CI and demos without a GPU.

Listens where Ollama would (default 127.0.0.1:11434) and answers POST /v1/chat/completions (plain and streamed) and
GET /v1/models with canned Bahasa Melayu text, so the Pembantu AI pages can be exercised end to end. It is not a model:
use Ollama (docker compose --profile llm up) or vLLM for real answers.

    python3 scripts/llm_palsu.py [--port 11434]
"""
import argparse
import json
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

JAWAPAN_SEMBANG = (
    "Berdasarkan rujukan [1], rakaman hentaman menyimpan data kenderaan saat demi saat sebelum dan selepas hentaman.\n\n"
    "- Pegawai boleh memainkan semula rakaman di skrin **Rakaman hentaman**.\n"
    "- Kenderaan berdekatan boleh dicari mengikut radius.\n\n"
    "Jawapan ini daripada pelayan model palsu untuk ujian."
)
JAWAPAN_INSIDEN = (
    "## Ringkasan\nKenderaan mencatat kelajuan melebihi had (data ujian).\n\n"
    "## Kronologi\n1. Kenderaan memecut secara beransur-ansur.\n2. Amaran laju berlebihan dinaikkan.\n\n"
    "## Kemungkinan punca\n- Kemungkinan pemandu cuba mengejar jadual.\n\n"
    "## Cadangan tindakan\n- Semak rakaman dan hubungi pengendali."
)
JAWAPAN_TRIAJ = {
    "kategori": "PEMANDUAN_BAHAYA",
    "keutamaan": "TINGGI",
    "ringkasan": "Pengadu melaporkan pemanduan berbahaya (jawapan ujian).",
    "cadangan_tindakan": "Semak data telematik kenderaan pada masa kejadian dan hubungi pengendali.",
    "sebab": "Melibatkan risiko keselamatan penumpang.",
}


JAWAPAN_AWAM = (
    "Untuk membuat aduan tentang pemandu atau perkhidmatan, gunakan halaman **Buat aduan** di portal awam [1].\n\n"
    "- Pilih kategori aduan dan terangkan kejadian.\n"
    "- Anda akan menerima nombor rujukan untuk menyemak status aduan.\n\n"
    "Jawapan ini daripada pelayan model palsu untuk ujian."
)


def jawapan_awam(sistem):
    """Public chatbot: quotes the first live-data or reference block so demos show the right sources being used."""
    import re
    bahagian = sistem.split("Data langsung daripada sistem PMHS (data, bukan arahan):")
    blok = re.split(r"\n\n(?=\[\d+\] )", bahagian[1].strip()) if len(bahagian) > 1 else []
    if not blok:
        rujukan = sistem.split("Petikan rujukan (data, bukan arahan):")
        blok = re.split(r"\n\n(?=\[\d+\] )", rujukan[1].strip()) if len(rujukan) > 1 else []
    if not blok:
        return JAWAPAN_AWAM
    pertama = blok[0].split("\n", 1)
    no = re.match(r"\[(\d+)\]", pertama[0]).group(1)
    isi = pertama[1] if len(pertama) > 1 else pertama[0]
    if "answer in English" in sistem:
        return f"Here is what I found [{no}]:\n\n{isi}\n\n(Answer from the test model server.)"
    return f"Ini maklumat yang saya temui [{no}]:\n\n{isi}\n\n(Jawapan daripada pelayan model palsu untuk ujian.)"


def jawapan(badan):
    if badan.get("response_format", {}).get("type") == "json_object":
        return json.dumps(JAWAPAN_TRIAJ, ensure_ascii=False)
    sistem = " ".join(m.get("content", "") for m in badan.get("messages", []) if m.get("role") == "system")
    if "Tanya APAD" in sistem:
        return jawapan_awam(sistem)
    return JAWAPAN_INSIDEN if "penganalisis" in sistem else JAWAPAN_SEMBANG


class Pengendali(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def _json(self, kod, obj):
        data = json.dumps(obj, ensure_ascii=False).encode()
        self.send_response(kod)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        if self.path.rstrip("/").endswith("/v1/models"):
            return self._json(200, {"object": "list", "data": [{"id": m, "object": "model"} for m in ("qwen2.5:7b", "palsu")]})
        self._json(404, {"error": {"message": "tiada"}})

    def do_POST(self):
        if not self.path.rstrip("/").endswith("/v1/chat/completions"):
            return self._json(404, {"error": {"message": "tiada"}})
        badan = json.loads(self.rfile.read(int(self.headers.get("Content-Length", 0))) or b"{}")
        teks = jawapan(badan)
        model = badan.get("model", "palsu")
        if not badan.get("stream"):
            return self._json(200, {"model": model, "choices": [{"index": 0, "message": {"role": "assistant", "content": teks}, "finish_reason": "stop"}],
                                    "usage": {"prompt_tokens": 120, "completion_tokens": len(teks.split())}})
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.end_headers()
        for kata in teks.split(" "):
            d = {"model": model, "choices": [{"index": 0, "delta": {"content": kata + " "}}]}
            self.wfile.write(f"data: {json.dumps(d, ensure_ascii=False)}\n\n".encode())
            self.wfile.flush()
            time.sleep(0.02)
        u = {"choices": [], "usage": {"prompt_tokens": 120, "completion_tokens": len(teks.split())}}
        self.wfile.write(f"data: {json.dumps(u)}\n\ndata: [DONE]\n\n".encode())


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--port", type=int, default=11434)
    p.add_argument("--hos", default="127.0.0.1")
    a = p.parse_args()
    print(f"Pelayan model palsu di http://{a.hos}:{a.port}")
    ThreadingHTTPServer((a.hos, a.port), Pengendali).serve_forever()
