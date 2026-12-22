// Pembantu AI chat (/pembantu-ai). Posts the question to the portal, which relays the API's server-sent events with the
// signed-in user's token, and renders the answer as it streams. Model text is escaped first and only a small Markdown subset
// (headings, bold, lists, code, [n] references) is turned into HTML, so nothing the model writes can inject markup.
(() => {
    "use strict";

    const esc = (s) => s.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);

    function markdown(teks) {
        const baris = esc(teks).split("\n");
        const html = [];
        let senarai = null;
        const tutup = () => { if (senarai) { html.push(`</${senarai}>`); senarai = null; } };
        const sebaris = (s) => s
            .replace(/`([^`]+)`/g, "<code>$1</code>")
            .replace(/\*\*([^*]+)\*\*/g, "<strong>$1</strong>")
            .replace(/\[(\d{1,2})\]/g, '<sup class="ai-ruj">[$1]</sup>');
        for (const b of baris) {
            let m;
            if ((m = b.match(/^\s*#{1,4}\s+(.*)$/))) { tutup(); html.push(`<h4>${sebaris(m[1])}</h4>`); }
            else if ((m = b.match(/^\s*[-*•]\s+(.*)$/))) { if (senarai !== "ul") { tutup(); senarai = "ul"; html.push("<ul>"); } html.push(`<li>${sebaris(m[1])}</li>`); }
            else if ((m = b.match(/^\s*\d+[.)]\s+(.*)$/))) { if (senarai !== "ol") { tutup(); senarai = "ol"; html.push("<ol>"); } html.push(`<li>${sebaris(m[1])}</li>`); }
            else if (b.trim() === "") { tutup(); }
            else { tutup(); html.push(`<p>${sebaris(b)}</p>`); }
        }
        tutup();
        return html.join("");
    }

    function rujukanHtml(rujukan) {
        if (!rujukan || rujukan.length === 0) return "";
        const item = rujukan.map((r) => {
            const tajuk = esc(r.tajuk || "");
            const sumber = r.sumber ? (/^https?:\/\//.test(r.sumber)
                ? ` · <a href="${esc(r.sumber)}" target="_blank" rel="noopener noreferrer">${pmhsT("sumber")}</a>`
                : ` · ${esc(r.sumber)}`) : "";
            return `<li>[${r.no}] ${tajuk}${sumber}</li>`;
        }).join("");
        return `<details class="ai-rujukan"><summary>${pmhsT("Rujukan")} (${rujukan.length})</summary><ol class="tanpa-nombor">${item}</ol></details>`;
    }

    function mula(akar) {
        if (!akar || akar.dataset.sedia) return;
        akar.dataset.sedia = "1";
        const senarai = akar.querySelector(".ai-mesej-senarai");
        const borang = akar.querySelector(".ai-borang");
        const kotak = borang.querySelector("textarea");
        const hantar = borang.querySelector("[data-hantar]");
        const henti = borang.querySelector("[data-henti]");
        let perbualan = akar.dataset.perbualan || null;
        let pembatal = null;

        // Messages rendered by the server: format them the same way.
        akar.querySelectorAll(".ai-teks[data-md]").forEach((el) => { el.dataset.sedia = "1"; el.innerHTML = markdown(el.textContent); });
        akar.querySelectorAll("footer[data-rujukan]").forEach((el) => {
            try { el.insertAdjacentHTML("afterbegin", rujukanHtml(JSON.parse(el.dataset.rujukan || "[]"))); } catch { /* ignore */ }
        });
        const keBawah = () => { senarai.scrollTop = senarai.scrollHeight; };
        keBawah();

        akar.querySelectorAll("[data-cadangan]").forEach((b) => b.addEventListener("click", () => { kotak.value = b.dataset.cadangan; kotak.focus(); }));
        kotak.addEventListener("keydown", (e) => {
            if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); borang.requestSubmit(); }
        });
        henti.addEventListener("click", () => pembatal?.abort());

        function tambah(kelas, html) {
            akar.querySelector(".ai-kosong")?.remove();
            const el = document.createElement("article");
            el.className = `ai-mesej ${kelas}`;
            el.innerHTML = html;
            senarai.appendChild(el);
            keBawah();
            return el;
        }

        borang.addEventListener("submit", async (e) => {
            e.preventDefault();
            const soalan = kotak.value.trim();
            if (!soalan || pembatal) return;
            kotak.value = "";
            tambah("pengguna", `<div class="ai-teks">${markdown(soalan)}</div>`);
            const jawapan = tambah("pembantu menaip", `<div class="ai-teks"><p class="ai-menunggu">${pmhsT("Sedang berfikir…")}</p></div><footer></footer>`);
            const teksEl = jawapan.querySelector(".ai-teks");
            const kaki = jawapan.querySelector("footer");
            let teks = "";
            let rujukan = [];
            hantar.disabled = true;
            henti.hidden = false;
            pembatal = new AbortController();
            const masaMula = performance.now();
            try {
                const res = await fetch("/pembantu-ai/data/sembang", {
                    method: "POST",
                    headers: { "Content-Type": "application/json", "X-Pmhs-Ai": "1" },
                    body: JSON.stringify({ perbualanId: perbualan, mesej: soalan }),
                    signal: pembatal.signal,
                    credentials: "same-origin",
                });
                if (!res.ok || !(res.headers.get("content-type") || "").startsWith("text/event-stream")) {
                    let mesej = pmhsT("Permintaan gagal ({0}).", res.status);
                    try { const j = await res.json(); mesej = j.title || (j.errors && Object.values(j.errors).flat().join(" ")) || mesej; } catch { /* not JSON */ }
                    if (res.status === 401 || res.redirected) mesej = pmhsT("Sesi anda telah tamat. Sila muat semula halaman dan log masuk.");
                    throw new Error(mesej);
                }
                const pembaca = res.body.getReader();
                const dekod = new TextDecoder();
                let penimbal = "";
                for (;;) {
                    const { value, done } = await pembaca.read();
                    if (done) break;
                    penimbal += dekod.decode(value, { stream: true });
                    let i;
                    while ((i = penimbal.indexOf("\n\n")) >= 0) {
                        const blok = penimbal.slice(0, i);
                        penimbal = penimbal.slice(i + 2);
                        const nama = (blok.match(/^event: (.*)$/m) || [])[1];
                        const data = JSON.parse((blok.match(/^data: (.*)$/m) || [, "{}"])[1]);
                        if (nama === "mula") {
                            rujukan = data.rujukan || [];
                            if (!perbualan) {
                                perbualan = data.perbualanId;
                                akar.dataset.perbualan = perbualan;
                                history.replaceState(null, "", `/pembantu-ai/perbualan/${perbualan}`);
                            }
                        } else if (nama === "token") {
                            teks += data.t;
                            teksEl.innerHTML = markdown(teks);
                            keBawah();
                        } else if (nama === "tamat") {
                            const saat = ((data.tempohMs ?? (performance.now() - masaMula)) / 1000).toFixed(1);
                            kaki.innerHTML = rujukanHtml(rujukan) + `<span class="kecil">${saat} s${data.tokenKeluar ? ` · ${data.tokenKeluar} token` : ""}</span>`;
                        } else if (nama === "ralat") {
                            throw new Error(data.mesej || pmhsT("Pelayan model gagal."));
                        }
                    }
                }
                if (!teks) teksEl.innerHTML = `<p class="kecil">${pmhsT("(Tiada jawapan.)")}</p>`;
            } catch (err) {
                if (err.name === "AbortError") {
                    kaki.innerHTML = `<span class="kecil">${pmhsT("Dihentikan.")}</span>`;
                    if (!teks) teksEl.innerHTML = "";
                } else {
                    if (!teks) teksEl.innerHTML = "";
                    kaki.innerHTML = `<span class="ai-ralat">${esc(err.message)}</span>`;
                }
            } finally {
                jawapan.classList.remove("menaip");
                pembatal = null;
                hantar.disabled = false;
                henti.hidden = true;
                kotak.focus();
                keBawah();
            }
        });
    }

    // Analysis pages (incident summary, complaint triage): show progress while the form post waits for the model.
    function mulaBorangAnalisis() {
        document.querySelectorAll("form[data-ai-jana]").forEach((f) => {
            if (f.dataset.sedia) return;
            f.dataset.sedia = "1";
            f.addEventListener("submit", () => {
                const b = f.querySelector("button[type=submit]");
                if (b) { b.disabled = true; b.textContent = pmhsT("Sedang menjana… (boleh mengambil masa)"); }
            });
        });
        document.querySelectorAll(".ai-teks[data-md]:not([data-sedia])").forEach((el) => {
            el.dataset.sedia = "1";
            el.innerHTML = markdown(el.textContent);
        });
    }

    // Admin knowledge base: read a .txt/.md file in the browser into the content box (nothing is uploaded until saved).
    function mulaMuatNaik() {
        document.querySelectorAll("input[type=file][data-ai-fail]").forEach((inp) => {
            if (inp.dataset.sedia) return;
            inp.dataset.sedia = "1";
            inp.addEventListener("change", async () => {
                const fail = inp.files && inp.files[0];
                const sasaran = inp.form?.querySelector(`[name="${inp.dataset.aiFail}"]`);
                if (!fail || !sasaran) return;
                if (fail.size > 500000) { alert(pmhsT("Fail terlalu besar (maksimum 500 KB teks).")); inp.value = ""; return; }
                sasaran.value = await fail.text();
                const tajuk = inp.form.querySelector('[name="BorangDok.Tajuk"]');
                if (tajuk && !tajuk.value) tajuk.value = fail.name.replace(/\.(txt|md)$/i, "");
            });
        });
    }

    function semua() {
        mula(document.getElementById("ai-sembang"));
        mulaBorangAnalisis();
        mulaMuatNaik();
    }

    semua();
    document.addEventListener("DOMContentLoaded", semua);
    // Blazor enhanced navigation swaps the page without reloading scripts.
    window.Blazor?.addEventListener?.("enhancedload", semua);
})();
