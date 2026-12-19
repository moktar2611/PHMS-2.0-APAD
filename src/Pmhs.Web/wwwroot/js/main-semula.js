// Playback (SF-TB): a vehicle's track with a moving marker, speed graph and alerts. Used for the 3-minute
// pre-crash recordings and for ordinary track history. Data: the same JSON the page was rendered from.
(function () {
    "use strict";
    var el = document.getElementById("main-semula");
    if (!el || typeof maplibregl === "undefined") return;

    var butang = document.getElementById("ms-main");
    var gelangsar = document.getElementById("ms-gelangsar");
    var kadar = document.getElementById("ms-kadar");
    var labelMasa = document.getElementById("ms-masa");
    var labelLaju = document.getElementById("ms-laju");
    var carta = document.getElementById("ms-carta");
    var jubin = el.dataset.jubin || "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    var atribusi = el.dataset.atribusi || "© OpenStreetMap";
    var fmt = new Intl.DateTimeFormat("ms-MY", { timeZone: "Asia/Kuala_Lumpur", hour: "2-digit", minute: "2-digit", second: "2-digit", hour12: false });

    var map = new maplibregl.Map({
        container: el,
        style: {
            version: 8,
            sources: { osm: { type: "raster", tiles: [jubin], tileSize: 256, attribution: atribusi, maxzoom: 19 } },
            layers: [{ id: "osm", type: "raster", source: "osm" }]
        },
        center: [101.7, 3.1],
        zoom: 10
    });
    map.addControl(new maplibregl.NavigationControl({ showCompass: false }));

    var sampel = [], masa = [], hentaman = null, indeks = 0, jam = 0, berjalan = false, akhir = null;

    function titik(lon, lat, props) {
        return { type: "Feature", geometry: { type: "Point", coordinates: [lon, lat] }, properties: props || {} };
    }

    function ambil(url) {
        return fetch(url, { credentials: "same-origin", headers: { Accept: "application/json" } }).then(function (r) {
            if (r.status === 401) { window.location.reload(); throw new Error("sesi tamat"); }
            if (!r.ok) throw new Error("HTTP " + r.status);
            return r.json();
        });
    }

    // Position at playback time t (ms): linear interpolation between the two samples around it.
    function kedudukan(t) {
        while (indeks < sampel.length - 1 && masa[indeks + 1] <= t) indeks++;
        while (indeks > 0 && masa[indeks] > t) indeks--;
        var a = sampel[indeks], b = sampel[Math.min(indeks + 1, sampel.length - 1)];
        var span = masa[Math.min(indeks + 1, sampel.length - 1)] - masa[indeks];
        var f = span > 0 ? Math.min(1, Math.max(0, (t - masa[indeks]) / span)) : 0;
        return {
            lon: a.longitud + (b.longitud - a.longitud) * f,
            lat: a.latitud + (b.latitud - a.latitud) * f,
            laju: a.kelajuanKmj === null ? null : a.kelajuanKmj + ((b.kelajuanKmj || 0) - a.kelajuanKmj) * f,
            brek: a.brek
        };
    }

    function papar(t) {
        jam = Math.min(Math.max(t, masa[0]), masa[masa.length - 1]);
        var k = kedudukan(jam);
        var src = map.getSource("kini");
        if (src) src.setData(titik(k.lon, k.lat));
        gelangsar.value = String(indeks);
        var relatif = hentaman === null ? "" : " (T" + (jam >= hentaman ? "+" : "−") + Math.abs(Math.round((jam - hentaman) / 1000)) + " s)";
        labelMasa.textContent = fmt.format(new Date(jam)) + relatif;
        labelLaju.textContent = (k.laju === null ? "-" : Math.round(k.laju) + " km/j") + (k.brek ? " · BREK" : "");
        var kursor = document.getElementById("ms-kursor");
        if (kursor) {
            var x = skalaX(jam);
            kursor.setAttribute("x1", x);
            kursor.setAttribute("x2", x);
        }
    }

    function langkah(sekarang) {
        if (!berjalan) return;
        if (akhir !== null) papar(jam + (sekarang - akhir) * parseFloat(kadar.value));
        akhir = sekarang;
        if (jam >= masa[masa.length - 1]) { henti(); return; }
        requestAnimationFrame(langkah);
    }

    function main() {
        if (jam >= masa[masa.length - 1]) papar(masa[0]);
        berjalan = true;
        akhir = null;
        butang.textContent = "⏸ Jeda";
        requestAnimationFrame(langkah);
    }

    function henti() {
        berjalan = false;
        butang.textContent = "▶ Main";
    }

    // ---- speed graph (inline SVG) ----
    var W = 900, H = 140, P = 30, maksLaju = 10;
    function skalaX(t) { return P + (W - 2 * P) * (t - masa[0]) / Math.max(1, masa[masa.length - 1] - masa[0]); }
    function skalaY(v) { return H - P + 10 - (H - P) * (v / maksLaju); }

    function lukisCarta(amaran) {
        var ns = "http://www.w3.org/2000/svg";
        var svg = document.createElementNS(ns, "svg");
        svg.setAttribute("viewBox", "0 0 " + W + " " + H);
        svg.setAttribute("role", "img");
        svg.setAttribute("aria-label", "Graf kelajuan melawan masa");
        maksLaju = Math.max(10, Math.ceil(Math.max.apply(null, sampel.map(function (s) { return s.kelajuanKmj || 0; })) / 20) * 20);

        function garis(x1, y1, x2, y2, kelas) {
            var l = document.createElementNS(ns, "line");
            l.setAttribute("x1", x1); l.setAttribute("y1", y1); l.setAttribute("x2", x2); l.setAttribute("y2", y2);
            l.setAttribute("class", kelas);
            svg.appendChild(l);
            return l;
        }
        function teks(x, y, s, kelas) {
            var t = document.createElementNS(ns, "text");
            t.setAttribute("x", x); t.setAttribute("y", y); t.setAttribute("class", kelas || "paksi");
            t.textContent = s;
            svg.appendChild(t);
        }

        [0, maksLaju / 2, maksLaju].forEach(function (v) {
            garis(P, skalaY(v), W - P, skalaY(v), "grid");
            teks(2, skalaY(v) + 4, String(v));
        });
        teks(P, H - 2, fmt.format(new Date(masa[0])));
        teks(W - P - 60, H - 2, fmt.format(new Date(masa[masa.length - 1])));

        var d = sampel.filter(function (s) { return s.kelajuanKmj !== null; }).map(function (s, i) {
            return (i === 0 ? "M" : "L") + skalaX(Date.parse(s.masa)).toFixed(1) + "," + skalaY(s.kelajuanKmj).toFixed(1);
        }).join(" ");
        var path = document.createElementNS(ns, "path");
        path.setAttribute("d", d);
        path.setAttribute("class", "laju");
        svg.appendChild(path);

        amaran.forEach(function (a) {
            var x = skalaX(Date.parse(a.masa));
            garis(x, 10, x, H - P + 10, "amaran");
        });
        if (hentaman !== null) {
            garis(skalaX(hentaman), 0, skalaX(hentaman), H - P + 10, "hentaman");
            var xh = skalaX(hentaman);
            teks(xh > W - 90 ? xh - 66 : xh + 4, 12, "Hentaman", "label-hentaman");
        }
        var kursor = garis(P, 0, P, H - P + 10, "kursor");
        kursor.id = "ms-kursor";

        svg.addEventListener("click", function (e) {
            var r = svg.getBoundingClientRect();
            var x = (e.clientX - r.left) / r.width * W;
            papar(masa[0] + (x - P) / (W - 2 * P) * (masa[masa.length - 1] - masa[0]));
        });
        carta.appendChild(svg);
    }

    function lapisan(data, zon) {
        if (zon && zon.features && zon.features.length) {
            map.addSource("zon", { type: "geojson", data: zon });
            map.addLayer({ id: "zon-isi", type: "fill", source: "zon", paint: {
                "fill-color": ["match", ["get", "jenis"], "LARANGAN", "#c62828", "PERMIT", "#2e7d32", "#0b3d6b"], "fill-opacity": 0.12 } });
            map.addLayer({ id: "zon-garis", type: "line", source: "zon", paint: {
                "line-color": ["match", ["get", "jenis"], "LARANGAN", "#c62828", "PERMIT", "#2e7d32", "#0b3d6b"], "line-width": 1.5 } });
        }

        map.addSource("jejak", { type: "geojson", data: { type: "Feature", properties: {},
            geometry: { type: "LineString", coordinates: sampel.map(function (s) { return [s.longitud, s.latitud]; }) } } });
        map.addLayer({ id: "jejak", type: "line", source: "jejak", paint: { "line-color": "#0b3d6b", "line-width": 3, "line-opacity": 0.7 } });

        map.addSource("berdekatan", { type: "geojson", data: { type: "FeatureCollection", features: (data.berdekatan || []).map(function (k) {
            return titik(k.longitud, k.latitud, { label: k.noPendaftaran + " · " + Math.round(k.jarakM) + " m" });
        }) } });
        map.addLayer({ id: "berdekatan", type: "circle", source: "berdekatan", paint: {
            "circle-radius": 6, "circle-color": "#78909c", "circle-stroke-width": 1.5, "circle-stroke-color": "#fff" } });

        map.addSource("amaran", { type: "geojson", data: { type: "FeatureCollection", features: data.amaran
            .filter(function (a) { return a.latitud !== null; })
            .map(function (a) { return titik(a.longitud, a.latitud, { label: fmt.format(new Date(a.masa)) + " · " + a.mesej }); }) } });
        map.addLayer({ id: "amaran", type: "circle", source: "amaran", paint: {
            "circle-radius": 6, "circle-color": "#c62828", "circle-stroke-width": 1.5, "circle-stroke-color": "#fff" } });

        map.addSource("kini", { type: "geojson", data: titik(sampel[0].longitud, sampel[0].latitud) });
        map.addLayer({ id: "kini", type: "circle", source: "kini", paint: {
            "circle-radius": 9, "circle-color": "#2e7d32", "circle-stroke-width": 2, "circle-stroke-color": "#fff" } });

        ["amaran", "berdekatan"].forEach(function (id) {
            map.on("click", id, function (e) {
                new maplibregl.Popup().setLngLat(e.features[0].geometry.coordinates).setText(e.features[0].properties.label).addTo(map);
            });
        });

        var b = new maplibregl.LngLatBounds();
        sampel.forEach(function (s) { b.extend([s.longitud, s.latitud]); });
        (data.berdekatan || []).forEach(function (k) { b.extend([k.longitud, k.latitud]); });
        map.fitBounds(b, { padding: 50, maxZoom: 17, duration: 0 });
    }

    map.on("load", function () {
        Promise.all([ambil(el.dataset.sumber), ambil(el.dataset.zon).catch(function () { return null; })])
            .then(function (h) {
                var data = h[0];
                sampel = data.sampel;
                if (!sampel.length) return;
                masa = sampel.map(function (s) { return Date.parse(s.masa); });
                hentaman = data.masaHentaman ? Date.parse(data.masaHentaman) : null;
                lapisan(data, h[1]);
                lukisCarta(data.amaran);
                // Recordings start at the beginning of the 3-minute window; history starts at its first fix.
                papar(masa[0]);
                butang.disabled = false;
                gelangsar.disabled = false;
                butang.addEventListener("click", function () { if (berjalan) { henti(); } else { main(); } });
                gelangsar.addEventListener("input", function () { henti(); papar(masa[parseInt(gelangsar.value, 10)]); });
            })
            .catch(function (e) { el.setAttribute("data-ralat", e.message); });
    });
})();
