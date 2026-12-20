// Mod Bas / Mod Barangan maps. The page renders a GeoJSON FeatureCollection into data-geojson (routes, stops, the
// vehicle's track, origin/destination); this script only draws it. With data-klik="latId,lonId" a click on the map
// fills those two inputs (placing a stop or a delivery destination).
(function () {
    "use strict";
    document.querySelectorAll(".peta[data-geojson]").forEach(function (el) {
        if (typeof maplibregl === "undefined") return;
        var data;
        try { data = JSON.parse(el.dataset.geojson); } catch (e) { data = { type: "FeatureCollection", features: [] }; }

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

        var warnaTitik = ["match", ["get", "kelas"],
            "terminal", "#1545b3", "dilawati", "#2e7d32", "dilangkau", "#c62828", "asal", "#1545b3", "destinasi", "#c62828",
            "kenderaan", "#ef6c00", "#1565c0"];

        map.on("load", function () {
            map.addSource("data", { type: "geojson", data: data });
            map.addLayer({ id: "laluan", type: "line", source: "data", filter: ["==", ["get", "kelas"], "laluan"],
                paint: { "line-color": ["coalesce", ["get", "warna"], "#1545b3"], "line-width": 4, "line-opacity": 0.7 } });
            // Taxi / e-hailing legs of a journey: thin solid line in the leg's colour.
            map.addLayer({ id: "kereta", type: "line", source: "data", filter: ["==", ["get", "kelas"], "kereta"],
                paint: { "line-color": ["coalesce", ["get", "warna"], "#c99700"], "line-width": 3 } });
            map.addLayer({ id: "jejak", type: "line", source: "data", filter: ["==", ["get", "kelas"], "jejak"],
                paint: { "line-color": "#ef6c00", "line-width": 3, "line-dasharray": [2, 1] } });
            map.addLayer({ id: "titik", type: "circle", source: "data", filter: ["==", ["geometry-type"], "Point"],
                paint: { "circle-radius": ["case", ["==", ["get", "kelas"], "terminal"], 8, 6], "circle-color": warnaTitik,
                    "circle-stroke-color": "#fff", "circle-stroke-width": 2 } });
            map.addLayer({ id: "label", type: "symbol", source: "data", filter: ["==", ["geometry-type"], "Point"],
                layout: { "text-field": ["get", "nama"], "text-size": 11, "text-offset": [0, 1.2], "text-anchor": "top" },
                paint: { "text-color": "#263238", "text-halo-color": "#fff", "text-halo-width": 1.5 } });

            var b = new maplibregl.LngLatBounds();
            data.features.forEach(function (f) {
                var g = f.geometry;
                if (!g) return;
                if (g.type === "Point") b.extend(g.coordinates);
                else if (g.type === "LineString") g.coordinates.forEach(function (c) { b.extend(c); });
            });
            if (!b.isEmpty()) map.fitBounds(b, { padding: 40, maxZoom: 15, duration: 0 });

            map.on("click", "titik", function (e) {
                var p = e.features[0].properties;
                new maplibregl.Popup().setLngLat(e.lngLat).setText(p.nama + (p.info ? " · " + p.info : "")).addTo(map);
            });
        });

        if (el.dataset.klik) {
            var id = el.dataset.klik.split(",");
            var lat = document.getElementById(id[0]), lon = document.getElementById(id[1]);
            var penanda = null;
            map.getCanvas().style.cursor = "crosshair";
            map.on("click", function (e) {
                if (!lat || !lon) return;
                lat.value = e.lngLat.lat.toFixed(6);
                lon.value = e.lngLat.lng.toFixed(6);
                if (penanda) penanda.setLngLat(e.lngLat); else penanda = new maplibregl.Marker({ color: "#c62828" }).setLngLat(e.lngLat).addTo(map);
            });
        }
    });
})();
