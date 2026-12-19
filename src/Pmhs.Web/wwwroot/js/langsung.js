// Live refresh for server-rendered pages. Mark the page container with data-langsung-selang="<seconds>"
// and each block to refresh with data-langsung="<unique name>". Every interval the script fetches the
// same URL and swaps those blocks in place, so filters, forms (with fresh antiforgery tokens) and
// labels stay exactly as the server renders them. It pauses while the tab is hidden or the user is
// typing in a refreshed block, and stops if the session has ended.
(function () {
    "use strict";
    var root = document.querySelector("[data-langsung-selang]");
    if (!root) return;
    var selang = Math.max(10, parseInt(root.getAttribute("data-langsung-selang"), 10) || 30) * 1000;
    var sibuk = false;

    function sedangMenaip() {
        var a = document.activeElement;
        return a && a.closest && a.closest("[data-langsung]") && /^(INPUT|SELECT|TEXTAREA)$/.test(a.tagName);
    }

    function muat() {
        if (sibuk || document.hidden || sedangMenaip()) return;
        sibuk = true;
        fetch(window.location.href, { credentials: "same-origin", headers: { "X-Langsung": "1" } })
            .then(function (r) {
                if (!r.ok || new URL(r.url).origin !== window.location.origin) throw new Error("sesi");
                return r.text();
            })
            .then(function (html) {
                var baru = new DOMParser().parseFromString(html, "text/html");
                document.querySelectorAll("[data-langsung]").forEach(function (el) {
                    var ganti = baru.querySelector('[data-langsung="' + el.getAttribute("data-langsung") + '"]');
                    if (ganti) el.innerHTML = ganti.innerHTML;
                });
                root.removeAttribute("data-langsung-ralat");
            })
            .catch(function () { root.setAttribute("data-langsung-ralat", "1"); })
            .finally(function () { sibuk = false; });
    }

    setInterval(muat, selang);
    document.addEventListener("visibilitychange", function () { if (!document.hidden) muat(); });
})();
