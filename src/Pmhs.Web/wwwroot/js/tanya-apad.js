// Tanya APAD, the public chatbot: a floating panel on public pages (#tanya-apad) or the whole of /awam/sembang (#tanya-apad-penuh).
// Questions go to the portal, which relays the API's server-sent events. The conversation (session id and messages) is kept in
// sessionStorage so it survives page changes and reloads in the same tab, and is gone when the tab closes. Model text is escaped
// first and only a small Markdown subset is turned into HTML, so nothing the model writes can inject markup.
(() => {
    "use strict";

    const KUNCI_SESI = "tanya-apad";
    const KUNCI_BAHASA = "tanya-apad-bahasa";

    const LABEL = {
        ms: {
            subtajuk: "Pembantu maya APAD", label: "Soalan anda", hantar: "Hantar", henti: "Henti", tempat: "Taip soalan anda…",
            berfikir: "Sedang mencari jawapan…", rujukan: "Rujukan", lihat: "Lihat di portal", sumber: "sumber",
            membantu: "Adakah jawapan ini membantu?", ya: "Membantu", tidak: "Tidak membantu", terimaKasih: "Terima kasih atas maklum balas anda.",
            ulasan: "Apa yang boleh diperbaiki? (pilihan)", hantarUlasan: "Hantar ulasan", baharu: "Mulakan perbualan baharu",
            dihentikan: "Dihentikan.", tiadaJawapan: "(Tiada jawapan.)", gagal: "Permintaan gagal. Sila cuba lagi.", tutup: "Tutup", perbualanBaharu: "Perbualan baharu",
        },
        en: {
            subtajuk: "APAD virtual assistant", label: "Your question", hantar: "Send", henti: "Stop", tempat: "Type your question…",
            berfikir: "Looking for an answer…", rujukan: "Sources", lihat: "View on the portal", sumber: "source",
            membantu: "Was this answer helpful?", ya: "Helpful", tidak: "Not helpful", terimaKasih: "Thank you for your feedback.",
            ulasan: "What could be better? (optional)", hantarUlasan: "Send comment", baharu: "Start a new conversation",
            dihentikan: "Stopped.", tiadaJawapan: "(No answer.)", gagal: "Request failed. Please try again.", tutup: "Close", perbualanBaharu: "New conversation",
        },
    };

    const esc = (s) => String(s ?? "").replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);

    function markdown(teks) {
        const baris = esc(teks).split("\n");
        const html = [];
        let senarai = null;
        const tutup = () => { if (senarai) { html.push(`</${senarai}>`); senarai = null; } };
        const sebaris = (s) => s
            .replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>")
            .replace(/\[(\d{1,2})\]/g, '<sup class="ai-ruj">[$1]</sup>');
        for (const b of baris) {
            let m;
            if ((m = b.match(/^\s*#{1,4}\s+(.*)$/))) { tutup(); html.push(`<p><strong>${sebaris(m[1])}</strong></p>`); }
            else if ((m = b.match(/^\s*[-*•]\s+(.*)$/))) { if (senarai !== "ul") { tutup(); senarai = "ul"; html.push("<ul>"); } html.push(`<li>${sebaris(m[1])}</li>`); }
            else if ((m = b.match(/^\s*\d+[.)]\s+(.*)$/))) { if (senarai !== "ol") { tutup(); senarai = "ol"; html.push("<ol>"); } html.push(`<li>${sebaris(m[1])}</li>`); }
            else if (b.trim() === "") { tutup(); }
            else { tutup(); html.push(`<p>${sebaris(b)}</p>`); }
        }
        tutup();
        return html.join("");
    }

    // Only the portal's own pages (from live data) and http(s) sources become links.
    const pautanSelamat = (u) => typeof u === "string" && (/^\/[A-Za-z0-9/_\-?=&%.]*$/.test(u) || /^https?:\/\//.test(u));

    function mula(akar) {
        if (!akar || akar.dataset.sedia) return;
        akar.dataset.sedia = "1";
        let teks;
        try { teks = JSON.parse(akar.dataset.tanya); } catch { return; }
        const penuh = akar.classList.contains("penuh");
        const panel = akar.querySelector(".tanya-panel");
        const butang = akar.querySelector(".tanya-butang");
        const senarai = akar.querySelector(".tanya-senarai");
        const borang = akar.querySelector(".tanya-borang");
        const kotak = borang.querySelector("textarea");
        const hantar = borang.querySelector("[data-hantar]");
        const henti = borang.querySelector("[data-henti]");
        const penafian = akar.querySelector(".tanya-penafian");
        // The visitor's own choice in the panel wins; otherwise follow the portal language (BM | EN switch in the top strip).
        let bahasa = (localStorage.getItem(KUNCI_BAHASA) ?? document.documentElement.lang) === "en" ? "en" : "ms";
        let keadaan = baca();
        let pembatal = null;

        function baca() {
            try { return JSON.parse(sessionStorage.getItem(KUNCI_SESI)) || { sesiId: null, mesej: [] }; } catch { return { sesiId: null, mesej: [] }; }
        }
        function simpan() { try { sessionStorage.setItem(KUNCI_SESI, JSON.stringify(keadaan)); } catch { /* storage full or blocked */ } }
        const L = () => LABEL[bahasa];
        const T = () => teks[bahasa] || teks.ms;
        const keBawah = () => { senarai.scrollTop = senarai.scrollHeight; };

        function labelStatik() {
            akar.querySelectorAll("[data-t]").forEach((el) => { el.textContent = L()[el.dataset.t] ?? el.textContent; });
            akar.querySelectorAll("[data-bahasa]").forEach((b) => b.setAttribute("aria-pressed", String(b.dataset.bahasa === bahasa)));
            kotak.placeholder = L().tempat;
            kotak.maxLength = T().panjangMesejMaks || 500;
            penafian.textContent = T().penafian || "";
            akar.querySelector("[data-baharu]")?.setAttribute("aria-label", L().perbualanBaharu);
            akar.querySelector("[data-tutup]")?.setAttribute("aria-label", L().tutup);
            panel.setAttribute("lang", bahasa === "en" ? "en" : "ms");
        }

        function kaki(m) {
            const bahagian = [];
            const ruj = (m.rujukan || []).map((r) => {
                const sumber = r.sumber && /^https?:\/\//.test(r.sumber)
                    ? ` · <a href="${esc(r.sumber)}" target="_blank" rel="noopener noreferrer">${L().sumber}</a>` : "";
                return `<li>[${esc(r.no)}] ${esc(r.tajuk)}${sumber}</li>`;
            });
            const data = (m.data || []).map((d) => `<li>[${esc(d.no)}] ${esc(d.tajuk)}${pautanSelamat(d.pautan) ? ` · <a href="${esc(d.pautan)}">${L().lihat}</a>` : ""}</li>`);
            const semua = data.concat(ruj);
            if (semua.length) bahagian.push(`<details class="ai-rujukan"><summary>${L().rujukan} (${semua.length})</summary><ol class="tanpa-nombor">${semua.join("")}</ol></details>`);
            if (m.mesejId) {
                if (m.nilai) bahagian.push(`<span class="kecil">${L().terimaKasih}</span>`);
                else bahagian.push(`<span class="tanya-maklum"><span class="kecil">${L().membantu}</span>`
                    + `<button type="button" data-nilai="1" aria-label="${L().ya}" title="${L().ya}">👍</button>`
                    + `<button type="button" data-nilai="-1" aria-label="${L().tidak}" title="${L().tidak}">👎</button></span>`);
            }
            if (m.ralat) bahagian.push(`<span class="ai-ralat">${esc(m.ralat)}</span>`);
            if (m.penuh) bahagian.push(`<button type="button" class="tanya-baharu-butang" data-mula-baharu>${L().baharu}</button>`);
            return bahagian.join("");
        }

        function gelembung(m, i) {
            const el = document.createElement("article");
            el.className = `ai-mesej ${m.p === "user" ? "pengguna" : "pembantu"}`;
            el.dataset.i = String(i);
            el.innerHTML = `<div class="ai-teks">${m.t ? markdown(m.t) : ""}</div><footer>${m.p === "user" ? "" : kaki(m)}</footer>`;
            return el;
        }

        function lukis() {
            senarai.innerHTML = "";
            const salam = document.createElement("article");
            salam.className = "ai-mesej pembantu tanya-salam";
            salam.innerHTML = `<div class="ai-teks">${markdown(T().salam || "")}</div>`;
            senarai.appendChild(salam);
            if (keadaan.mesej.length === 0 && (T().cadangan || []).length) {
                const c = document.createElement("div");
                c.className = "ai-cadangan tanya-cadangan";
                c.innerHTML = T().cadangan.map((s) => `<button type="button" data-cadangan="${esc(s)}">${esc(s)}</button>`).join("");
                senarai.appendChild(c);
            }
            keadaan.mesej.forEach((m, i) => senarai.appendChild(gelembung(m, i)));
            keBawah();
        }

        function buka() {
            if (penuh) return;
            panel.hidden = false;
            butang.setAttribute("aria-expanded", "true");
            akar.classList.add("terbuka");
            keBawah();
            kotak.focus();
        }
        function tutup() {
            if (penuh) return;
            pembatal?.abort();
            panel.hidden = true;
            butang.setAttribute("aria-expanded", "false");
            akar.classList.remove("terbuka");
            butang.focus();
        }

        butang?.addEventListener("click", () => (panel.hidden ? buka() : tutup()));
        akar.querySelector("[data-tutup]")?.addEventListener("click", tutup);
        akar.addEventListener("keydown", (e) => { if (e.key === "Escape" && !penuh) tutup(); });
        akar.querySelector("[data-baharu]")?.addEventListener("click", () => { pembatal?.abort(); keadaan = { sesiId: null, mesej: [] }; simpan(); lukis(); kotak.focus(); });
        akar.querySelectorAll("[data-bahasa]").forEach((b) => b.addEventListener("click", () => {
            bahasa = b.dataset.bahasa === "en" ? "en" : "ms";
            localStorage.setItem(KUNCI_BAHASA, bahasa);
            labelStatik();
            lukis();
        }));
        kotak.addEventListener("keydown", (e) => { if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); borang.requestSubmit(); } });
        henti.addEventListener("click", () => pembatal?.abort());

        senarai.addEventListener("click", async (e) => {
            const cad = e.target.closest("[data-cadangan]");
            if (cad) { kotak.value = cad.dataset.cadangan; borang.requestSubmit(); return; }
            if (e.target.closest("[data-mula-baharu]")) { keadaan = { sesiId: null, mesej: [] }; simpan(); lukis(); kotak.focus(); return; }
            const nb = e.target.closest("[data-nilai]");
            if (nb) {
                const art = nb.closest("article");
                const m = keadaan.mesej[Number(art.dataset.i)];
                const nilai = Number(nb.dataset.nilai);
                if (nilai === -1 && !art.querySelector(".tanya-ulasan")) {
                    // Ask for an optional comment first; the thumbs-down is sent with it (or without, on Send with an empty box).
                    const f = document.createElement("form");
                    f.className = "tanya-ulasan";
                    f.innerHTML = `<label class="kecil">${L().ulasan}<input maxlength="500" /></label><button type="submit">${L().hantarUlasan}</button>`;
                    f.addEventListener("submit", (ev) => { ev.preventDefault(); hantarNilai(m, art, -1, f.querySelector("input").value); });
                    art.querySelector("footer").appendChild(f);
                    f.querySelector("input").focus();
                    return;
                }
                if (nilai === 1) hantarNilai(m, art, 1, null);
            }
        });

        async function hantarNilai(m, art, nilai, ulasan) {
            m.nilai = nilai;
            simpan();
            art.querySelector("footer").innerHTML = kaki(m);
            try {
                await fetch("/awam/sembang/maklum-balas", {
                    method: "POST",
                    headers: { "Content-Type": "application/json", "X-Pmhs-Sembang": "1" },
                    body: JSON.stringify({ sesiId: keadaan.sesiId, mesejId: m.mesejId, nilai, ulasan: ulasan || null }),
                    credentials: "same-origin",
                });
            } catch { /* feedback is best effort */ }
        }

        borang.addEventListener("submit", async (e) => {
            e.preventDefault();
            const soalan = kotak.value.trim();
            if (!soalan || pembatal) return;
            kotak.value = "";
            senarai.querySelector(".tanya-cadangan")?.remove();
            keadaan.mesej.push({ p: "user", t: soalan });
            senarai.appendChild(gelembung(keadaan.mesej.at(-1), keadaan.mesej.length - 1));
            const m = { p: "assistant", t: "" };
            keadaan.mesej.push(m);
            const i = keadaan.mesej.length - 1;
            const el = gelembung(m, i);
            el.classList.add("menaip");
            el.querySelector(".ai-teks").innerHTML = `<p class="ai-menunggu">${L().berfikir}</p>`;
            senarai.appendChild(el);
            keBawah();
            const teksEl = el.querySelector(".ai-teks");
            hantar.disabled = true;
            henti.hidden = false;
            pembatal = new AbortController();
            try {
                const res = await fetch("/awam/sembang/data", {
                    method: "POST",
                    headers: { "Content-Type": "application/json", "X-Pmhs-Sembang": "1" },
                    body: JSON.stringify({ sesiId: keadaan.sesiId, mesej: soalan, bahasa, saluran: "PORTAL" }),
                    signal: pembatal.signal,
                    credentials: "same-origin",
                });
                if (!res.ok || !(res.headers.get("content-type") || "").startsWith("text/event-stream")) {
                    let mesej = L().gagal;
                    let kod = null;
                    try {
                        const j = await res.json();
                        kod = j.kod;
                        mesej = j.title || (j.errors && Object.values(j.errors).flat().join(" ")) || mesej;
                    } catch { /* not JSON */ }
                    if (res.status === 429 && !kod) mesej = T().sibuk || mesej;
                    m.penuh = kod === "SESI_PENUH";
                    throw new Error(mesej);
                }
                const pembaca = res.body.getReader();
                const dekod = new TextDecoder();
                let penimbal = "";
                for (;;) {
                    const { value, done } = await pembaca.read();
                    if (done) break;
                    penimbal += dekod.decode(value, { stream: true });
                    let k;
                    while ((k = penimbal.indexOf("\n\n")) >= 0) {
                        const blok = penimbal.slice(0, k);
                        penimbal = penimbal.slice(k + 2);
                        const nama = (blok.match(/^event: (.*)$/m) || [])[1];
                        const data = JSON.parse((blok.match(/^data: (.*)$/m) || [, "{}"])[1]);
                        if (nama === "mula") {
                            keadaan.sesiId = data.sesiId;
                            m.rujukan = data.rujukan || [];
                            m.data = data.data || [];
                        } else if (nama === "token") {
                            m.t += data.t;
                            teksEl.innerHTML = markdown(m.t);
                            keBawah();
                        } else if (nama === "tamat") {
                            m.mesejId = data.mesejId;
                        } else if (nama === "ralat") {
                            throw new Error(data.mesej || L().gagal);
                        }
                    }
                }
                if (!m.t) m.t = L().tiadaJawapan;
            } catch (err) {
                if (err.name === "AbortError") m.ralat = L().dihentikan;
                else m.ralat = err.message || L().gagal;
            } finally {
                pembatal = null;
                simpan();
                el.classList.remove("menaip");
                teksEl.innerHTML = m.t ? markdown(m.t) : "";
                el.querySelector("footer").innerHTML = kaki(m);
                hantar.disabled = false;
                henti.hidden = true;
                kotak.focus();
                keBawah();
            }
        });

        labelStatik();
        lukis();
        if (penuh) kotak.focus({ preventScroll: true });
    }

    function semua() {
        mula(document.getElementById("tanya-apad"));
        mula(document.getElementById("tanya-apad-penuh"));
    }

    semua();
    document.addEventListener("DOMContentLoaded", semua);
    window.Blazor?.addEventListener?.("enhancedload", semua);
})();
