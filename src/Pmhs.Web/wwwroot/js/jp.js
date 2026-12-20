// Journey Planner public pages: location autofill, "my location", nearby stops, text size and contrast.
// The pages work without this script (plain GET forms); it only adds the conveniences.
(function () {
    "use strict";

    // ---- accessibility: text size (A-/A+) and high contrast, remembered on this device ----
    var html = document.documentElement;
    function terapkan() {
        var saiz = parseInt(localStorage.getItem("jp.saiz") || "0", 10);
        html.style.fontSize = (100 + saiz * 12.5) + "%";
        var kontras = localStorage.getItem("jp.kontras") === "1";
        html.classList.toggle("kontras-tinggi", kontras);
        document.querySelectorAll("[data-kontras]").forEach(function (b) { b.setAttribute("aria-pressed", kontras ? "true" : "false"); });
    }
    document.querySelectorAll("[data-saiz]").forEach(function (b) {
        b.addEventListener("click", function () {
            var s = parseInt(localStorage.getItem("jp.saiz") || "0", 10) + parseInt(b.dataset.saiz, 10);
            localStorage.setItem("jp.saiz", String(Math.max(-2, Math.min(4, s))));
            terapkan();
        });
    });
    document.querySelectorAll("[data-kontras]").forEach(function (b) {
        b.addEventListener("click", function () {
            localStorage.setItem("jp.kontras", localStorage.getItem("jp.kontras") === "1" ? "0" : "1");
            terapkan();
        });
    });
    terapkan();

    // ---- location autofill: stops and places from /perancang/data/cari ----
    document.querySelectorAll("input[data-cari]").forEach(function (input) {
        var senarai = document.createElement("ul");
        senarai.className = "jp-cadangan-lokasi";
        senarai.setAttribute("role", "listbox");
        senarai.hidden = true;
        input.parentNode.appendChild(senarai);
        input.setAttribute("aria-autocomplete", "list");
        var lat = input.dataset.lat ? document.getElementById(input.dataset.lat) : null;
        var lon = input.dataset.lon ? document.getElementById(input.dataset.lon) : null;
        var pemasa = null, hasil = [];

        function pilih(x) {
            if (input.dataset.pautan) {
                if (x.kod) window.location.href = input.dataset.pautan + encodeURIComponent(x.kod);
                return;
            }
            input.value = x.nama;
            if (lat) lat.value = x.latitud;
            if (lon) lon.value = x.longitud;
            senarai.hidden = true;
        }

        input.addEventListener("input", function () {
            if (lat) lat.value = "";
            if (lon) lon.value = "";
            clearTimeout(pemasa);
            var q = input.value.trim();
            if (q.length < 2) { senarai.hidden = true; return; }
            pemasa = setTimeout(function () {
                fetch("/perancang/data/cari?q=" + encodeURIComponent(q))
                    .then(function (r) { return r.ok ? r.json() : []; })
                    .then(function (d) {
                        hasil = input.dataset.cari === "hentian" ? d.filter(function (x) { return x.jenis === "HENTIAN" || x.jenis === "STESEN"; }) : d;
                        senarai.innerHTML = "";
                        hasil.forEach(function (x) {
                            var li = document.createElement("li");
                            li.setAttribute("role", "option");
                            li.tabIndex = -1;
                            li.textContent = (x.jenis === "HENTIAN" ? "🚏 " : x.jenis === "STESEN" ? "🚉 " : "📍 ") + x.nama;
                            var k = document.createElement("span");
                            k.className = "kecil";
                            k.textContent = " " + (x.kategori || "");
                            li.appendChild(k);
                            li.addEventListener("mousedown", function (e) { e.preventDefault(); pilih(x); });
                            senarai.appendChild(li);
                        });
                        senarai.hidden = hasil.length === 0;
                    })
                    .catch(function () { senarai.hidden = true; });
            }, 200);
        });
        input.addEventListener("keydown", function (e) {
            if (e.key === "Enter" && !senarai.hidden && hasil.length > 0) { e.preventDefault(); pilih(hasil[0]); }
            if (e.key === "Escape") senarai.hidden = true;
        });
        input.addEventListener("blur", function () { setTimeout(function () { senarai.hidden = true; }, 150); });
    });

    // ---- "my location" for the origin ----
    document.querySelectorAll("[data-lokasi-saya]").forEach(function (b) {
        if (!navigator.geolocation) { b.hidden = true; return; }
        b.addEventListener("click", function () {
            var awalan = b.dataset.lokasiSaya;
            navigator.geolocation.getCurrentPosition(function (p) {
                document.querySelector('input[name="' + awalan + '"]').value = b.dataset.nama;
                document.getElementById(awalan + "Lat").value = p.coords.latitude.toFixed(6);
                document.getElementById(awalan + "Lon").value = p.coords.longitude.toFixed(6);
            });
        });
    });

    // ---- nearby stops on the departure board ----
    document.querySelectorAll("[data-berdekatan]").forEach(function (b) {
        if (!navigator.geolocation) { b.hidden = true; return; }
        b.addEventListener("click", function () {
            navigator.geolocation.getCurrentPosition(function (p) {
                window.location.href = "/perancang/hentian?" + b.dataset.berdekatan + "lat=" + p.coords.latitude.toFixed(6) + "&lon=" + p.coords.longitude.toFixed(6);
            });
        });
    });

    // ---- the search form needs coordinates, not just names ----
    var borang = document.getElementById("borang-jp");
    if (borang) {
        borang.addEventListener("submit", function (e) {
            var kosong = ["dariLat", "keLat"].some(function (id) { return !document.getElementById(id).value; });
            if (kosong) {
                e.preventDefault();
                var m = borang.querySelector(".jp-mesej") || borang.insertBefore(document.createElement("p"), borang.firstChild);
                m.className = "jp-mesej notis penting";
                m.setAttribute("role", "alert");
                m.textContent = borang.dataset.mesejTiadaLokasi;
            }
        });
    }
})();
