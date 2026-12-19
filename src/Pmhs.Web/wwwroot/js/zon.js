// Geofence admin map: shows existing zones and lets the administrator draw a polygon by clicking its corners.
// The result is written as GeoJSON into the form's textarea, which stays editable by hand.
(function () {
    "use strict";
    var el = document.getElementById("peta-zon");
    var teks = document.getElementById("zon-geojson");
    if (!el || !teks || typeof maplibregl === "undefined") return;

    var bMula = document.getElementById("zon-mula");
    var bSiap = document.getElementById("zon-siap");
    var bBuang = document.getElementById("zon-buang");
    var arahan = document.getElementById("zon-arahan");
    var edit = el.dataset.edit ? parseInt(el.dataset.edit, 10) : null;

    var map = new maplibregl.Map({
        container: el,
        style: {
            version: 8,
            sources: { osm: { type: "raster", tiles: [el.dataset.jubin || "https://tile.openstreetmap.org/{z}/{x}/{y}.png"], tileSize: 256,
                attribution: el.dataset.atribusi || "© OpenStreetMap", maxzoom: 19 } },
            layers: [{ id: "osm", type: "raster", source: "osm" }]
        },
        center: [101.69, 3.14],
        zoom: 10
    });
    map.addControl(new maplibregl.NavigationControl({ showCompass: false }));

    var bucu = [], melukis = false;
    var warna = ["match", ["get", "jenis"], "LARANGAN", "#c62828", "PERMIT", "#2e7d32", "#1545b3"];

    function draf() {
        var f = [];
        if (bucu.length >= 3) f.push({ type: "Feature", properties: {}, geometry: { type: "Polygon", coordinates: [bucu.concat([bucu[0]])] } });
        else if (bucu.length === 2) f.push({ type: "Feature", properties: {}, geometry: { type: "LineString", coordinates: bucu } });
        bucu.forEach(function (c) { f.push({ type: "Feature", properties: {}, geometry: { type: "Point", coordinates: c } }); });
        return { type: "FeatureCollection", features: f };
    }

    function dariTeks() {
        try {
            var g = JSON.parse(teks.value);
            return g && (g.type === "Polygon" || g.type === "MultiPolygon") ? g : null;
        } catch (e) { return null; }
    }

    function kemasKini() {
        map.getSource("draf").setData(draf());
        bSiap.disabled = !melukis || bucu.length < 3;
        bBuang.disabled = !melukis || bucu.length === 0;
    }

    function muatSemasa() {
        var g = dariTeks();
        map.getSource("semasa").setData(g ? { type: "Feature", properties: {}, geometry: g } : { type: "FeatureCollection", features: [] });
        return g;
    }

    function muatTurun(url) {
        return fetch(url, { credentials: "same-origin" }).then(function (r) { return r.ok ? r.json() : null; }).catch(function () { return null; });
    }

    map.on("load", function () {
        map.addSource("zon", { type: "geojson", data: { type: "FeatureCollection", features: [] } });
        map.addLayer({ id: "zon-isi", type: "fill", source: "zon", paint: { "fill-color": warna, "fill-opacity": 0.1 } });
        map.addLayer({ id: "zon-garis", type: "line", source: "zon", paint: { "line-color": warna, "line-width": 1 } });
        map.addSource("semasa", { type: "geojson", data: { type: "FeatureCollection", features: [] } });
        map.addLayer({ id: "semasa", type: "fill", source: "semasa", paint: { "fill-color": "#f9a825", "fill-opacity": 0.3 } });
        map.addLayer({ id: "semasa-garis", type: "line", source: "semasa", paint: { "line-color": "#8a6d00", "line-width": 2 } });
        map.addSource("draf", { type: "geojson", data: draf() });
        map.addLayer({ id: "draf-isi", type: "fill", source: "draf", filter: ["==", "$type", "Polygon"], paint: { "fill-color": "#f9a825", "fill-opacity": 0.3 } });
        map.addLayer({ id: "draf-garis", type: "line", source: "draf", paint: { "line-color": "#8a6d00", "line-width": 2, "line-dasharray": [2, 1] } });
        map.addLayer({ id: "draf-bucu", type: "circle", source: "draf", filter: ["==", "$type", "Point"], paint: { "circle-radius": 5, "circle-color": "#8a6d00" } });

        muatTurun(el.dataset.zon).then(function (fc) {
            if (!fc) return;
            // The zone being edited is shown from the textarea instead.
            fc.features = fc.features.filter(function (f) { return f.properties.id !== edit; });
            map.getSource("zon").setData(fc);
        });

        var g = muatSemasa();
        if (g) {
            var b = new maplibregl.LngLatBounds();
            (g.type === "Polygon" ? [g.coordinates] : g.coordinates).forEach(function (p) { p[0].forEach(function (c) { b.extend(c); }); });
            map.fitBounds(b, { padding: 40, duration: 0 });
        }
    });

    map.on("click", function (e) {
        if (!melukis) return;
        bucu.push([Math.round(e.lngLat.lng * 1e6) / 1e6, Math.round(e.lngLat.lat * 1e6) / 1e6]);
        kemasKini();
    });

    bMula.addEventListener("click", function () {
        melukis = true;
        bucu = [];
        map.getCanvas().style.cursor = "crosshair";
        arahan.textContent = "Klik pada peta untuk setiap bucu sempadan (sekurang-kurangnya 3).";
        kemasKini();
    });

    bBuang.addEventListener("click", function () {
        bucu.pop();
        kemasKini();
    });

    bSiap.addEventListener("click", function () {
        teks.value = JSON.stringify({ type: "Polygon", coordinates: [bucu.concat([bucu[0]])] });
        melukis = false;
        bucu = [];
        map.getCanvas().style.cursor = "";
        arahan.textContent = "Sempadan dimasukkan ke dalam borang. Simpan untuk menyemak dan merekodkannya.";
        kemasKini();
        muatSemasa();
    });

    teks.addEventListener("input", function () { if (map.getSource("semasa")) muatSemasa(); });
})();
