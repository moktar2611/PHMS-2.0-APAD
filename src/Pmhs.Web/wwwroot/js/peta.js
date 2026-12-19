// Dashboard live map (SF-DASH). Reads /papan-pemuka/data (same cookie session as the page) and refreshes it.
(function () {
    "use strict";
    var el = document.getElementById("peta");
    if (!el || typeof maplibregl === "undefined") return;

    var jubin = el.dataset.jubin || "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    var atribusi = el.dataset.atribusi || "© OpenStreetMap";
    var selang = Math.max(10, parseInt(el.dataset.selang || "30", 10)) * 1000;
    var label = { BERGERAK: "Bergerak", BERHENTI: "Berhenti", TIADA_ISYARAT: "Tiada isyarat" };

    var map = new maplibregl.Map({
        container: el,
        style: {
            version: 8,
            sources: { osm: { type: "raster", tiles: [jubin], tileSize: 256, attribution: atribusi, maxzoom: 19 } },
            layers: [{ id: "osm", type: "raster", source: "osm" }]
        },
        center: [109.5, 4.0], // Malaysia
        zoom: 4.6
    });
    map.addControl(new maplibregl.NavigationControl({ showCompass: false }));

    var pertama = true;

    function geojson(data) {
        return {
            type: "FeatureCollection",
            features: data.kenderaan
                .filter(function (k) { return k.latitud !== null && k.longitud !== null; })
                .map(function (k) {
                    return {
                        type: "Feature",
                        geometry: { type: "Point", coordinates: [k.longitud, k.latitud] },
                        properties: {
                            no: k.noPendaftaran, syarikat: k.syarikatId, status: k.status,
                            laju: k.kelajuanKmj, masa: k.masa, amaran: k.amaranAktif
                        }
                    };
                })
        };
    }

    function muat() {
        fetch(el.dataset.sumber, { credentials: "same-origin", headers: { Accept: "application/json" } })
            .then(function (r) {
                if (r.status === 401) { window.location.reload(); throw new Error("sesi tamat"); }
                if (!r.ok) throw new Error("HTTP " + r.status);
                return r.json();
            })
            .then(function (data) {
                var fc = geojson(data);
                var src = map.getSource("kenderaan");
                if (src) { src.setData(fc); } else { tambahLapisan(fc); }
                if (pertama && fc.features.length > 0) {
                    var b = new maplibregl.LngLatBounds();
                    fc.features.forEach(function (f) { b.extend(f.geometry.coordinates); });
                    map.fitBounds(b, { padding: 60, maxZoom: 13, duration: 0 });
                }
                pertama = false;
                el.removeAttribute("data-ralat");
            })
            .catch(function (e) { el.setAttribute("data-ralat", e.message); });
    }

    function tambahLapisan(fc) {
        map.addSource("kenderaan", { type: "geojson", data: fc });
        map.addLayer({
            id: "kenderaan",
            type: "circle",
            source: "kenderaan",
            paint: {
                "circle-radius": ["case", [">", ["get", "amaran"], 0], 8, 6],
                "circle-color": ["case",
                    [">", ["get", "amaran"], 0], "#c62828",
                    ["==", ["get", "status"], "BERGERAK"], "#2e7d32",
                    ["==", ["get", "status"], "BERHENTI"], "#f9a825",
                    "#78909c"],
                "circle-stroke-width": 1.5,
                "circle-stroke-color": "#ffffff"
            }
        });
        map.on("click", "kenderaan", function (e) {
            var p = e.features[0].properties;
            var div = document.createElement("div");
            [
                ["strong", p.no],
                ["div", "Syarikat: " + p.syarikat],
                ["div", "Status: " + (label[p.status] || p.status)],
                ["div", "Kelajuan: " + (p.laju === null || p.laju === "null" ? "-" : Math.round(p.laju) + " km/j")],
                ["div", "Isyarat: " + (p.masa ? new Date(p.masa).toLocaleString("ms-MY", { timeZone: "Asia/Kuala_Lumpur" }) : "-")],
                ["div", p.amaran > 0 ? p.amaran + " amaran belum diakui" : ""]
            ].forEach(function (x) {
                var n = document.createElement(x[0]);
                n.textContent = x[1];
                div.appendChild(n);
            });
            new maplibregl.Popup().setLngLat(e.features[0].geometry.coordinates).setDOMContent(div).addTo(map);
        });
        map.on("mouseenter", "kenderaan", function () { map.getCanvas().style.cursor = "pointer"; });
        map.on("mouseleave", "kenderaan", function () { map.getCanvas().style.cursor = ""; });
    }

    // Geofence zones under the vehicles (SF-TB). Optional: the map works without them.
    function muatZon() {
        if (!el.dataset.zon) return;
        fetch(el.dataset.zon, { credentials: "same-origin" })
            .then(function (r) { return r.ok ? r.json() : null; })
            .then(function (fc) {
                if (!fc || !fc.features.length) return;
                var warna = ["match", ["get", "jenis"], "LARANGAN", "#c62828", "PERMIT", "#2e7d32", "#0b3d6b"];
                map.addSource("zon", { type: "geojson", data: fc });
                var atas = map.getLayer("kenderaan") ? "kenderaan" : undefined;
                map.addLayer({ id: "zon-isi", type: "fill", source: "zon", paint: { "fill-color": warna, "fill-opacity": 0.12 } }, atas);
                map.addLayer({ id: "zon-garis", type: "line", source: "zon", paint: { "line-color": warna, "line-width": 1.5 } }, atas);
            })
            .catch(function () { /* zones are decoration here */ });
    }

    map.on("load", function () {
        muatZon();
        muat();
        setInterval(muat, selang);
    });
})();
