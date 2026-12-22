// Notification bell in the top strip. Polls /notifikasi/data (the portal passes it to the API with the user's token) at the
// interval set in Parameter sistem (notifikasi.selang_tinjau_saat), shows the unread count, a drop-down of the latest
// notifications and a short pop-up for each new one. Works as a plain link to /notifikasi when scripts are off.
// The bell element carries data-permanent, so Blazor's enhanced navigation keeps it (and this state) between pages.
(function () {
    "use strict";
    var akar = document.getElementById("loceng-notifikasi");
    if (!akar) return;

    var butang = akar.querySelector(".loceng-butang");
    var kiraan = akar.querySelector(".loceng-kiraan");
    var panel = akar.querySelector(".loceng-panel");
    var senarai = akar.querySelector(".loceng-senarai");
    var tandaSemua = akar.querySelector("[data-tanda-semua]");
    var tempatToast = akar.querySelector(".toast-tempat");

    var selang = 15000;
    var terkiniDilihat = null; // highest id seen; null until the first load so old items do not pop up
    var pemasa = null;
    var sibuk = false;
    var tamat = false;

    var labelTahap = { MAKLUMAN: pmhsT("Makluman"), RENDAH: pmhsT("Rendah"), SEDERHANA: pmhsT("Sederhana"), TINGGI: pmhsT("Tinggi"), KRITIKAL: pmhsT("Kritikal") };

    function el(tag, kelas, teks) {
        var e = document.createElement(tag);
        if (kelas) e.className = kelas;
        if (teks != null) e.textContent = teks;
        return e;
    }

    function lalu(iso) {
        var s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
        if (s < 60) return pmhsT("baru sahaja");
        if (s < 3600) return pmhsT("{0} minit lalu", Math.floor(s / 60));
        if (s < 86400) return pmhsT("{0} jam lalu", Math.floor(s / 3600));
        return pmhsT("{0} hari lalu", Math.floor(s / 86400));
    }

    function pautanBuka(n) {
        return "/notifikasi/buka/" + n.id + (n.pautan ? "?ke=" + encodeURIComponent(n.pautan) : "");
    }

    function kad(n, kelas) {
        var a = el("a", kelas + " tahap-" + n.tahap.toLowerCase() + (n.dibaca ? "" : " belum"));
        a.href = pautanBuka(n);
        var atas = el("span", "notif-atas");
        atas.appendChild(el("span", "notif-titik", ""));
        atas.appendChild(el("strong", null, n.tajuk));
        a.appendChild(atas);
        a.appendChild(el("span", "notif-isi", n.isi));
        a.appendChild(el("span", "notif-meta", n.namaJenis + " · " + (labelTahap[n.tahap] || n.tahap) + " · " + lalu(n.diciptaPada)));
        return a;
    }

    function papar(data) {
        var n = data.belumDibaca || 0;
        kiraan.textContent = n > 99 ? "99+" : String(n);
        kiraan.hidden = n === 0;
        butang.setAttribute("aria-label", n === 0 ? pmhsT("Notifikasi: tiada yang belum dibaca") : pmhsT("Notifikasi: {0} belum dibaca", n));
        document.title = (n > 0 ? "(" + (n > 99 ? "99+" : n) + ") " : "") + document.title.replace(/^\(\d+\+?\)\s*/, "");
        tandaSemua.disabled = n === 0;

        senarai.textContent = "";
        if (!data.item.length) {
            senarai.appendChild(el("li", "kosong", pmhsT("Tiada notifikasi.")));
        }
        data.item.forEach(function (x) {
            var li = el("li");
            li.appendChild(kad(x, "notif"));
            senarai.appendChild(li);
        });

        if (terkiniDilihat !== null) {
            data.item.filter(function (x) { return x.id > terkiniDilihat && !x.dibaca; }).slice(0, 3).reverse().forEach(toast);
        }
        terkiniDilihat = Math.max(terkiniDilihat || 0, data.terkiniId || 0);
    }

    function toast(n) {
        var t = kad(n, "toast");
        t.setAttribute("role", "status");
        var tutup = el("button", "toast-tutup", "×");
        tutup.type = "button";
        tutup.setAttribute("aria-label", pmhsT("Tutup"));
        tutup.addEventListener("click", function (e) { e.preventDefault(); t.remove(); });
        t.appendChild(tutup);
        tempatToast.appendChild(t);
        setTimeout(function () { t.remove(); }, n.tahap === "KRITIKAL" ? 20000 : 8000);
    }

    function muat() {
        if (sibuk || tamat) return;
        sibuk = true;
        fetch("/notifikasi/data?had=8", { credentials: "same-origin", headers: { "X-Pmhs-Tinjau": "1", "Accept": "application/json" } })
            .then(function (r) {
                if (!r.ok || new URL(r.url).origin !== window.location.origin) throw new Error("sesi");
                return r.json();
            })
            .then(function (data) {
                akar.removeAttribute("data-ralat");
                papar(data);
                var baru = Math.max(5, data.selangSaat || 15) * 1000;
                if (baru !== selang) { selang = baru; jadual(); }
            })
            .catch(function () {
                // Signed out (idle timeout) or the portal is down: stop polling; the next page load starts again.
                akar.setAttribute("data-ralat", "1");
                tamat = true;
            })
            .finally(function () { sibuk = false; });
    }

    function jadual() {
        if (pemasa) clearInterval(pemasa);
        pemasa = setInterval(function () { if (!document.hidden) muat(); }, selang);
    }

    function buka(ya) {
        panel.hidden = !ya;
        butang.setAttribute("aria-expanded", ya ? "true" : "false");
        if (ya) muat();
    }

    butang.addEventListener("click", function (e) {
        e.preventDefault();
        buka(panel.hidden);
    });
    document.addEventListener("click", function (e) {
        if (!panel.hidden && !akar.contains(e.target)) buka(false);
    });
    document.addEventListener("keydown", function (e) {
        if (e.key === "Escape" && !panel.hidden) { buka(false); butang.focus(); }
    });
    tandaSemua.addEventListener("click", function () {
        tandaSemua.disabled = true;
        fetch("/notifikasi/data/dibaca-semua", { method: "POST", credentials: "same-origin", headers: { "X-Pmhs-Notifikasi": "1" } })
            .finally(muat);
    });
    document.addEventListener("visibilitychange", function () { if (!document.hidden) muat(); });

    muat();
    jadual();
})();

// Shared "Cetak / PDF" button on list pages (ButangEksport.razor): the browser's print dialog saves as PDF.
// A delegated listener, because page scripts do not run again on enhanced navigation.
document.addEventListener('click', e => {
    if (e.target instanceof Element && e.target.closest('[data-cetak]')) window.print();
});

// Replacements for inline handlers, which the Content-Security-Policy (script-src 'self') blocks:
//   data-sahkan="question"  on a submit button: asks before sending the form
//   data-hantar-auto        on a select: sends its form when the choice changes
//   data-tiada-hantar       on a form: never sent (filters handled by the page script)
document.addEventListener('click', e => {
    const b = e.target instanceof Element ? e.target.closest('[data-sahkan]') : null;
    if (b && !window.confirm(b.getAttribute('data-sahkan'))) { e.preventDefault(); e.stopPropagation(); }
}, true);
document.addEventListener('change', e => {
    const s = e.target instanceof Element ? e.target.closest('[data-hantar-auto]') : null;
    if (s && s.form) s.form.requestSubmit ? s.form.requestSubmit() : s.form.submit();
});
//   data-undur              on a link: goes back in the history when there is one, else follows its href
//   data-menu               opens and closes the main menu on narrow screens
//   data-enter-baris        on a form with one save button per table row: Enter saves the row being edited, not the first row
document.addEventListener('click', e => {
    if (!(e.target instanceof Element)) return;
    if (e.target.closest('[data-undur]') && history.length > 1) {
        e.preventDefault();
        history.back();
    }
    const m = e.target.closest('[data-menu]');
    if (m) m.setAttribute('aria-expanded', m.getAttribute('aria-expanded') === 'true' ? 'false' : 'true');
}, true);
document.addEventListener('keydown', e => {
    if (e.key !== 'Enter' || !(e.target instanceof HTMLInputElement) || !e.target.closest('form[data-enter-baris]')) return;
    const b = e.target.closest('tr')?.querySelector('button[type=submit]');
    if (b) { e.preventDefault(); b.click(); }
});
document.addEventListener('submit', e => {
    if (e.target instanceof HTMLFormElement && e.target.hasAttribute('data-tiada-hantar')) e.preventDefault();
}, true);

// WCAG 2.1 (2.1.1 keyboard): a table wrapper that scrolls sideways must be reachable with the keyboard, so it gets a
// tab stop and a name taken from the section heading. Runs again after enhanced navigation.
(function () {
    function capaiSkrol() {
        document.querySelectorAll('.jadual-skrol:not([tabindex]), main :has(> table):not([tabindex])').forEach(function (el) {
            if (el.scrollWidth <= el.clientWidth + 1 && el.scrollHeight <= el.clientHeight + 1) return;
            var tajuk = el.closest('section, main');
            var h = tajuk ? tajuk.querySelector('h2, h1') : null;
            el.setAttribute('tabindex', '0');
            el.setAttribute('role', 'region');
            el.setAttribute('aria-label', (h ? h.textContent.trim() + ': ' : '') + pmhsT("jadual, tatal ke sisi"));
        });
    }
    document.addEventListener('DOMContentLoaded', function () {
        capaiSkrol();
        if (window.Blazor && window.Blazor.addEventListener) window.Blazor.addEventListener('enhancedload', capaiSkrol);
    });
    window.addEventListener('load', capaiSkrol);
    window.addEventListener('resize', capaiSkrol);
})();
