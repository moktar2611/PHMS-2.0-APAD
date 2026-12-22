// Peta Penjejakan Langsung (live GPS tracking map).
// Data: the portal proxies /peta-langsung/strim (Server-Sent Events: "snapshot", then "kedudukan" and "amaran" batches),
// /peta-langsung/data (same snapshot, used when the stream is unavailable), /peta-langsung/kenderaan/{no} (details) and
// /telematik/data/jejak (track history). Every tunable value (push and poll intervals, trail length, clustering,
// animation, follow zoom, playback range) comes from Parameter sistem through the snapshot's "tetapan".
(function () {
    "use strict";
    var el = document.getElementById("peta-langsung");
    if (!el || typeof maplibregl === "undefined") return;

    // ------------------------------------------------------------------ helpers
    function $(id) { return document.getElementById(id); }
    function buat(tag, kelas, teks) {
        var n = document.createElement(tag);
        if (kelas) n.className = kelas;
        if (teks !== undefined && teks !== null) n.textContent = teks;
        return n;
    }
    var fmtMasa = new Intl.DateTimeFormat(pmhsT.lokal, { timeZone: "Asia/Kuala_Lumpur", hour: "2-digit", minute: "2-digit", second: "2-digit", hour12: false });
    var fmtPenuh = new Intl.DateTimeFormat(pmhsT.lokal, { timeZone: "Asia/Kuala_Lumpur", day: "2-digit", month: "short", hour: "2-digit", minute: "2-digit", second: "2-digit", hour12: false });
    var LABEL_STATUS = { BERGERAK: pmhsT("Bergerak"), BERHENTI: pmhsT("Berhenti"), TIADA_ISYARAT: pmhsT("Tiada isyarat") };
    var WARNA = { BERGERAK: "#2e7d32", BERHENTI: "#f9a825", TIADA_ISYARAT: "#78909c" };
    var ARAH = pmhsT("U TL T TG S BD B BL").split(" ");

    function lalu(ms) {
        if (!ms) return "-";
        var s = Math.max(0, Math.round((Date.now() - ms) / 1000));
        if (s < 60) return pmhsT("{0} s lalu", s);
        if (s < 3600) return pmhsT("{0} min lalu", Math.floor(s / 60));
        if (s < 86400) return pmhsT("{0} jam lalu", Math.floor(s / 3600));
        return pmhsT("{0} hari lalu", Math.floor(s / 86400));
    }
    function laju(v) { return v === null || v === undefined ? "-" : Math.round(v) + " " + pmhsT("km/j"); }
    function arahTeks(d) { return d === null || d === undefined ? "-" : Math.round(d) + "° (" + ARAH[Math.round(d / 45) % 8] + ")"; }

    // datetime-local values are Malaysia time (UTC+8, no daylight saving).
    function keInputMyt(ms) { return new Date(ms + 8 * 3600000).toISOString().slice(0, 16); }
    function dariInputMyt(s) { return s ? Date.parse(s + ":00+08:00") : NaN; }

    function ambil(url) {
        return fetch(url, { credentials: "same-origin", headers: { Accept: "application/json", "X-Pmhs-Tinjau": "1" } }).then(function (r) {
            if (r.status === 401) { window.location.reload(); throw new Error("sesi tamat"); }
            if (!r.ok) throw new Error("HTTP " + r.status);
            return r.json();
        });
    }
    // A click by the user (details, history) counts as activity for the idle timeout, so no X-Pmhs-Tinjau here.
    function ambilAktif(url) {
        return fetch(url, { credentials: "same-origin", headers: { Accept: "application/json" } }).then(function (r) {
            if (r.status === 401) { window.location.reload(); throw new Error("sesi tamat"); }
            if (r.status === 404) throw new Error(pmhsT("Kenderaan tidak dijumpai atau di luar skop syarikat anda."));
            if (r.status === 400) return r.json().then(function (p) {
                var m = p && p.errors ? Object.keys(p.errors).map(function (k) { return p.errors[k].join(" "); }).join(" ") : pmhsT("Permintaan tidak sah.");
                throw new Error(m);
            });
            if (!r.ok) throw new Error("HTTP " + r.status);
            return r.json();
        });
    }

    // ------------------------------------------------------------------ state
    var tetapan = null;
    var kenderaan = new Map();      // no -> vehicle
    var amaran = [];                // unacknowledged alerts, newest first
    var amaranId = new Set();
    var nama = { mod: {}, negeri: {}, syarikat: {} };
    var penapis = { mod: "", syarikat: "", negeri: "", status: "", cari: "" };
    var pilihan = null, butiran = null, ikut = false;
    var lapis = { zon: true, amaran: true, jejak: false };
    var mainSemula = null;
    var petaSedia = false, snapshotPertama = true;
    var amaranBaharu = 0;
    var ukur = { aktif: false, titik: [], label: null };
    var haba = { data: null, pemasa: null };
    var kiosk = { aktif: false, indeks: 0, pemasa: null, jam: null, nadi: null, jeda: false };

    function status(v) {
        if (!v.masa || Date.now() - v.masa > tetapan.minitAktif * 60000) return "TIADA_ISYARAT";
        return (v.laju || 0) >= tetapan.lajuBergerakKmj ? "BERGERAK" : "BERHENTI";
    }

    function lulus(v) {
        if (penapis.mod && v.mod !== penapis.mod) return false;
        if (penapis.syarikat && v.syarikat !== penapis.syarikat) return false;
        if (penapis.negeri && v.negeri !== penapis.negeri) return false;
        if (penapis.status === "AMARAN") { if (!(v.amaran > 0)) return false; }
        else if (penapis.status && status(v) !== penapis.status) return false;
        if (penapis.cari && v.no.indexOf(penapis.cari) < 0) return false;
        return true;
    }

    // ------------------------------------------------------------------ map
    var map = new maplibregl.Map({
        container: el,
        style: PmhsPeta.gaya(el),
        center: [109.5, 4.0], // Malaysia
        zoom: 4.6
    });
    map.addControl(new maplibregl.NavigationControl({ showCompass: true }));
    map.addControl(new maplibregl.ScaleControl({ unit: "metric" }), "bottom-left");
    map.addControl(new maplibregl.FullscreenControl());

    // Vehicle icons drawn on a canvas (no external sprite): a coloured disc with a white arrow for moving vehicles
    // that report a heading, a disc with a dot otherwise. One image per status colour.
    function ikon(warna, panah) {
        var s = 48, c = document.createElement("canvas");
        c.width = s; c.height = s;
        var g = c.getContext("2d");
        g.beginPath(); g.arc(24, 24, 15, 0, Math.PI * 2);
        g.fillStyle = warna; g.fill();
        g.lineWidth = 4; g.strokeStyle = "#ffffff"; g.stroke();
        g.fillStyle = "#ffffff";
        if (panah) {
            g.beginPath(); g.moveTo(24, 12); g.lineTo(32, 30); g.lineTo(24, 26); g.lineTo(16, 30); g.closePath(); g.fill();
            // pointer outside the disc so the heading reads at a glance
            g.beginPath(); g.moveTo(24, 1); g.lineTo(29, 9); g.lineTo(19, 9); g.closePath(); g.fillStyle = warna; g.fill();
        } else {
            g.beginPath(); g.arc(24, 24, 5, 0, Math.PI * 2); g.fill();
        }
        return g.getImageData(0, 0, s, s);
    }

    function kosong() { return { type: "FeatureCollection", features: [] }; }

    function sediakanLapisan() {
        Object.keys(WARNA).forEach(function (st) {
            map.addImage("pl-panah-" + st, ikon(WARNA[st], true), { pixelRatio: 2 });
            map.addImage("pl-bulat-" + st, ikon(WARNA[st], false), { pixelRatio: 2 });
        });

        map.addSource("zon", { type: "geojson", data: kosong() });
        var warnaZon = ["match", ["get", "jenis"], "LARANGAN", "#c62828", "PERMIT", "#2e7d32", "#1545b3"];
        map.addLayer({ id: "zon-isi", type: "fill", source: "zon", paint: { "fill-color": warnaZon, "fill-opacity": 0.12 } });
        map.addLayer({ id: "zon-garis", type: "line", source: "zon", paint: { "line-color": warnaZon, "line-width": 1.5 } });

        map.addSource("laluan-pilihan", { type: "geojson", data: kosong() });
        map.addLayer({ id: "laluan-pilihan", type: "line", source: "laluan-pilihan",
            paint: { "line-color": "#131949", "line-width": 3, "line-opacity": 0.45, "line-dasharray": [2, 2] } });

        map.addSource("jejak-semua", { type: "geojson", data: kosong() });
        map.addLayer({ id: "jejak-semua", type: "line", source: "jejak-semua", layout: { visibility: "none", "line-cap": "round", "line-join": "round" },
            paint: { "line-color": "#1545b3", "line-width": 2, "line-opacity": 0.45 } });

        map.addSource("jejak-pilihan", { type: "geojson", data: kosong() });
        map.addLayer({ id: "jejak-pilihan-latar", type: "line", source: "jejak-pilihan", layout: { "line-cap": "round", "line-join": "round" },
            paint: { "line-color": "#ffffff", "line-width": 7, "line-opacity": 0.9 } });
        map.addLayer({ id: "jejak-pilihan", type: "line", source: "jejak-pilihan", layout: { "line-cap": "round", "line-join": "round" },
            paint: { "line-color": "#1545b3", "line-width": 4 } });
        map.addSource("jejak-titik", { type: "geojson", data: kosong() });
        map.addLayer({ id: "jejak-titik", type: "circle", source: "jejak-titik",
            paint: { "circle-radius": 2.5, "circle-color": "#ffffff", "circle-stroke-color": "#1545b3", "circle-stroke-width": 1.5 } });

        // Incident heatmap (alerts in the last peta_langsung.haba_jam hours), under every marker.
        map.addSource("haba", { type: "geojson", data: kosong() });
        map.addLayer({ id: "haba", type: "heatmap", source: "haba", layout: { visibility: "none" }, paint: {
            "heatmap-weight": 1,
            "heatmap-intensity": ["interpolate", ["linear"], ["zoom"], 5, 0.6, 14, 2],
            "heatmap-radius": ["interpolate", ["linear"], ["zoom"], 5, tetapan.habaRadiusPx * 0.6, 14, tetapan.habaRadiusPx * 1.6],
            "heatmap-opacity": 0.75,
            "heatmap-color": ["interpolate", ["linear"], ["heatmap-density"],
                0, "rgba(255,235,59,0)", 0.15, "rgba(255,235,59,0.55)", 0.4, "#ffb300", 0.7, "#f4511e", 1, "#b71c1c"]
        } });

        // Measure-distance tool (line and vertices).
        map.addSource("ukur", { type: "geojson", data: kosong() });
        map.addLayer({ id: "ukur-garis", type: "line", source: "ukur", filter: ["==", ["geometry-type"], "LineString"],
            layout: { "line-cap": "round", "line-join": "round" },
            paint: { "line-color": "#131949", "line-width": 3, "line-dasharray": [2, 1.2] } });
        map.addLayer({ id: "ukur-titik", type: "circle", source: "ukur", filter: ["==", ["geometry-type"], "Point"],
            paint: { "circle-radius": 5, "circle-color": "#f5b800", "circle-stroke-color": "#131949", "circle-stroke-width": 2 } });

        map.addSource("amaran", { type: "geojson", data: kosong() });
        map.addLayer({ id: "amaran", type: "circle", source: "amaran", paint: {
            // alert locations: small red-ringed markers under the vehicles, so they never hide a vehicle icon
            "circle-radius": ["case", ["==", ["get", "tahap"], "KRITIKAL"], 5, 4],
            "circle-color": "#ffffff", "circle-stroke-color": "#c62828", "circle-stroke-width": 2.5
        } });

        var kluster = { type: "geojson", data: kosong() };
        if (tetapan.kluster) {
            kluster.cluster = true;
            kluster.clusterMaxZoom = tetapan.klusterZumMaks;
            kluster.clusterRadius = tetapan.klusterRadiusPx;
            kluster.clusterProperties = { amaran: ["+", ["case", [">", ["get", "amaran"], 0], 1, 0]] };
        }
        map.addSource("kenderaan", kluster);
        map.addLayer({ id: "kluster", type: "circle", source: "kenderaan", filter: ["has", "point_count"], paint: {
            "circle-color": "#1545b3",
            "circle-opacity": 0.88,
            "circle-radius": ["step", ["get", "point_count"], 16, 10, 20, 50, 25, 200, 31],
            // red ring: at least one vehicle in the cluster has an unacknowledged alert
            "circle-stroke-width": 3, "circle-stroke-color": ["case", [">", ["get", "amaran"], 0], "#c62828", "#ffffff"]
        } });
        map.addLayer({ id: "kenderaan-halo", type: "circle", source: "kenderaan", filter: ["all", ["!", ["has", "point_count"]], [">", ["get", "amaran"], 0]],
            paint: { "circle-radius": 17, "circle-color": "#c62828", "circle-opacity": 0.25, "circle-stroke-color": "#c62828", "circle-stroke-width": 2 } });
        map.addLayer({ id: "kenderaan-pilih", type: "circle", source: "kenderaan", filter: ["==", ["get", "no"], ""],
            paint: { "circle-radius": 19, "circle-color": "rgba(0,0,0,0)", "circle-stroke-color": "#f5b800", "circle-stroke-width": 4 } });
        map.addLayer({ id: "kenderaan", type: "symbol", source: "kenderaan", filter: ["!", ["has", "point_count"]], layout: {
            "icon-image": ["concat", ["case", ["get", "panah"], "pl-panah-", "pl-bulat-"], ["get", "status"]],
            "icon-rotate": ["coalesce", ["get", "arah"], 0],
            "icon-rotation-alignment": "map",
            "icon-allow-overlap": true,
            "icon-ignore-placement": true
        } });

        // History playback layers (above everything else).
        map.addSource("ms-jejak", { type: "geojson", data: kosong() });
        map.addLayer({ id: "ms-jejak", type: "line", source: "ms-jejak", layout: { "line-cap": "round", "line-join": "round" },
            paint: { "line-color": "#131949", "line-width": 4, "line-opacity": 0.8 } });
        map.addSource("ms-amaran", { type: "geojson", data: kosong() });
        map.addLayer({ id: "ms-amaran", type: "circle", source: "ms-amaran",
            paint: { "circle-radius": 6, "circle-color": "#c62828", "circle-stroke-color": "#fff", "circle-stroke-width": 2 } });
        map.addSource("ms-kini", { type: "geojson", data: kosong() });
        map.addLayer({ id: "ms-kini", type: "symbol", source: "ms-kini", layout: {
            "icon-image": "pl-panah-BERGERAK", "icon-rotate": ["coalesce", ["get", "arah"], 0],
            "icon-rotation-alignment": "map", "icon-allow-overlap": true, "icon-size": 1.25 } });

        // Interaction
        var tip = new maplibregl.Popup({ closeButton: false, closeOnClick: false, offset: 14, className: "pl-tip" });
        map.on("mouseenter", "kenderaan", function (e) {
            map.getCanvas().style.cursor = "pointer";
            var p = e.features[0].properties;
            tip.setLngLat(e.features[0].geometry.coordinates).setText(p.no + " · " + (LABEL_STATUS[p.status] || p.status) + " · " + laju(p.laju)).addTo(map);
        });
        map.on("mouseleave", "kenderaan", function () { map.getCanvas().style.cursor = ""; tip.remove(); });
        map.on("click", "kenderaan", function (e) { if (ukur.aktif) return; pilih(e.features[0].properties.no, false); });
        map.on("click", "kluster", function (e) {
            if (ukur.aktif) return;
            var f = e.features[0];
            map.getSource("kenderaan").getClusterExpansionZoom(f.properties.cluster_id).then(function (z) {
                map.easeTo({ center: f.geometry.coordinates, zoom: z + 0.5 });
            });
        });
        map.on("mouseenter", "kluster", function () { map.getCanvas().style.cursor = "pointer"; });
        map.on("mouseleave", "kluster", function () { map.getCanvas().style.cursor = ""; });
        ["amaran", "ms-amaran"].forEach(function (id) {
            map.on("click", id, function (e) {
                if (ukur.aktif) return;
                var p = e.features[0].properties;
                new maplibregl.Popup({ offset: 8 }).setLngLat(e.features[0].geometry.coordinates).setText(p.label).addTo(map);
            });
            map.on("mouseenter", id, function () { map.getCanvas().style.cursor = "pointer"; });
            map.on("mouseleave", id, function () { map.getCanvas().style.cursor = ""; });
        });
        // Dragging the map stops following, like navigation apps.
        map.on("dragstart", function () { if (ikut) setIkut(false); });
        map.on("moveend", labelKluster);
        map.on("sourcedata", function (e) { if (e.sourceId === "kenderaan" && e.isSourceLoaded) labelKluster(); });

        petaSedia = true;
    }

    // Cluster counts are HTML markers so they also work on the raster fallback style, which has no font glyphs.
    var penandaKluster = {};
    function labelKluster() {
        if (!petaSedia || !tetapan.kluster) return;
        var baru = {};
        map.querySourceFeatures("kenderaan").forEach(function (f) {
            var p = f.properties;
            if (!p.cluster) return;
            var id = p.cluster_id;
            if (baru[id]) return;
            var m = penandaKluster[id];
            if (!m) {
                var d = buat("div", "pl-kluster-bil");
                m = new maplibregl.Marker({ element: d });
                m.setLngLat(f.geometry.coordinates);
            }
            m.getElement().textContent = p.point_count_abbreviated;
            m.getElement().setAttribute("aria-label", pmhsT("{0} kenderaan", p.point_count_abbreviated));
            m.setLngLat(f.geometry.coordinates).addTo(map);
            baru[id] = m;
        });
        Object.keys(penandaKluster).forEach(function (id) { if (!baru[id]) penandaKluster[id].remove(); });
        penandaKluster = baru;
    }

    // Label above the selected vehicle (HTML, for the same reason).
    var labelPilihan = new maplibregl.Marker({ element: buat("div", "pl-label-kenderaan"), anchor: "bottom", offset: [0, -18] });

    // ------------------------------------------------------------------ data in
    function normal(k) {
        return {
            no: k.no, syarikat: k.syarikat, namaSyarikat: k.namaSyarikat || null, mod: k.mod || null, berdaftar: !!k.berdaftar,
            masa: k.masa ? Date.parse(k.masa) : null, lat: k.lat, lon: k.lon, laju: k.laju, arah: k.arah,
            negeri: k.negeri || null, amaran: k.amaran || 0, pemandu: k.pemandu || null, laluan: k.laluan || null
        };
    }

    function tambahJejak(v, lon, lat, t) {
        if (lon === null || lon === undefined) return;
        var j = v.jejak || (v.jejak = []);
        var akhir = j[j.length - 1];
        if (akhir && akhir[2] >= t) return;
        j.push([lon, lat, t]);
        var had = Date.now() - tetapan.minitJejak * 60000;
        while (j.length > 0 && (j[0][2] < had || j.length > tetapan.titikJejakMaks)) j.shift();
    }

    function terimaSnapshot(d) {
        var awal = tetapan === null;
        tetapan = d.tetapan;
        nama.mod = {}; d.mod.forEach(function (m) { nama.mod[m.kod] = m.nama; });
        nama.negeri = {}; d.negeri.forEach(function (m) { nama.negeri[m.kod] = m.nama; });
        nama.syarikat = {}; d.syarikat.forEach(function (m) { nama.syarikat[m.kod] = m.nama; });
        isiPilihan("pl-mod", d.mod);
        isiPilihan("pl-negeri", d.negeri);
        isiPilihan("pl-syarikat", d.syarikat);
        $("pl-syarikat-label").hidden = d.syarikat.length <= 1;

        var ada = new Set();
        d.kenderaan.forEach(function (k) {
            var baru = normal(k), lama = kenderaan.get(k.no);
            ada.add(k.no);
            if (lama) {
                baru.jejak = lama.jejak;
                if (lama.masa && baru.masa && lama.masa > baru.masa) { // the stream was ahead of the snapshot
                    baru.masa = lama.masa; baru.lat = lama.lat; baru.lon = lama.lon; baru.laju = lama.laju; baru.arah = lama.arah;
                }
            }
            if (baru.masa) tambahJejak(baru, baru.lon, baru.lat, baru.masa);
            kenderaan.set(k.no, baru);
        });
        kenderaan.forEach(function (_, no) { if (!ada.has(no)) kenderaan.delete(no); });

        amaran = []; amaranId = new Set();
        d.amaran.forEach(function (a) { if (!amaranId.has(a.id)) { amaranId.add(a.id); amaran.push(a); } });

        var senaraiCari = $("pl-cari-senarai");
        senaraiCari.replaceChildren();
        Array.from(kenderaan.keys()).sort().slice(0, 5000).forEach(function (no) { senaraiCari.appendChild(buat("option", null, no)); });

        if (awal) {
            sediakanLapisan();
            muatZon();
            if (el.dataset.pilih) pilih(el.dataset.pilih.toUpperCase().replace(/[^A-Z0-9]/g, ""), true);
        }
        if (snapshotPertama) {
            snapshotPertama = false;
            if (!el.dataset.pilih) muatKeSemua();
            if (el.dataset.kiosk) mulaKiosk(false);
        }
        jadual(true);
    }

    function isiPilihan(id, senarai) {
        var s = $(id), nilai = s.value, pertama = s.options[0];
        s.replaceChildren(pertama);
        senarai.forEach(function (m) { var o = buat("option", null, m.nama); o.value = m.kod; s.appendChild(o); });
        s.value = nilai;
    }

    function muatKeSemua() {
        var b = new maplibregl.LngLatBounds(), ada = false;
        kenderaan.forEach(function (v) { if (v.lat !== null && v.lat !== undefined && lulus(v)) { b.extend([v.lon, v.lat]); ada = true; } });
        if (ada) map.fitBounds(b, { padding: 60, maxZoom: 13, duration: 0 });
    }

    function terimaKedudukan(senarai) {
        var kini = performance.now();
        var dur = Math.min(1500, tetapan.selangTolakSaat * 1000);
        senarai.forEach(function (k) {
            var t = Date.parse(k.masa), v = kenderaan.get(k.no);
            if (!v) {
                v = { no: k.no, syarikat: k.syarikat, namaSyarikat: nama.syarikat[k.syarikat] || null, mod: null, berdaftar: false, amaran: 0,
                      pemandu: null, laluan: null, masa: null, lat: null, lon: null, laju: null, arah: null, negeri: null };
                kenderaan.set(k.no, v);
                $("pl-cari-senarai").appendChild(buat("option", null, k.no));
            }
            if (v.masa && t <= v.masa) return; // older or duplicate fix
            if (tetapan.animasi && v.lat !== null && v.lat !== undefined && Math.abs(v.lat - k.lat) + Math.abs(v.lon - k.lon) < 0.05) {
                var mula = kedudukanPapar(v);
                v.anim = { lon0: mula[0], lat0: mula[1], t0: kini, dur: dur };
            } else {
                v.anim = null;
            }
            v.masa = t; v.lat = k.lat; v.lon = k.lon; v.laju = k.laju; v.arah = k.arah;
            if (k.negeri !== undefined) v.negeri = k.negeri;
            tambahJejak(v, k.lon, k.lat, t);
        });
        jadual(false);
        if (pilihan && ikut && !mainSemula) ikutKenderaan();
    }

    function terimaAmaran(senarai) {
        senarai.forEach(function (a) {
            if (amaranId.has(a.id) || a.diakuiPada) return;
            amaranId.add(a.id);
            amaran.unshift(a);
            var v = kenderaan.get(a.noPendaftaran);
            if (v && !a.diakuiPada) v.amaran = (v.amaran || 0) + 1;
            if ($("pl-tab-amaran").getAttribute("aria-selected") !== "true") amaranBaharu++;
        });
        if (amaran.length > 500) amaran.length = 500;
        jadual(true);
        if (pilihan && senarai.some(function (a) { return a.noPendaftaran === pilihan; })) muatButiran(pilihan, false);
    }

    // ------------------------------------------------------------------ rendering
    var perluSenarai = false, dijadual = false, senaraiTerakhir = 0;
    function jadual(senaraiSegera) {
        if (senaraiSegera) senaraiTerakhir = 0;
        perluSenarai = true;
        if (dijadual) return;
        dijadual = true;
        requestAnimationFrame(lukis);
    }

    function kedudukanPapar(v, kini) {
        var a = v.anim;
        if (!a) return [v.lon, v.lat];
        var f = Math.min(1, ((kini || performance.now()) - a.t0) / a.dur);
        if (f >= 1) { v.anim = null; return [v.lon, v.lat]; }
        f = f * (2 - f); // ease-out
        return [a.lon0 + (v.lon - a.lon0) * f, a.lat0 + (v.lat - a.lat0) * f];
    }

    function lukis() {
        dijadual = false;
        if (!petaSedia) return;
        var kini = performance.now(), adaAnimasi = false;
        var ciri = [], jejakSemua = [];
        var bil = { jumlah: 0, BERGERAK: 0, BERHENTI: 0, TIADA_ISYARAT: 0, amaran: 0 };
        kenderaan.forEach(function (v) {
            if (!lulus(v)) return;
            var st = status(v);
            bil.jumlah++; bil[st]++;
            if (v.amaran > 0) bil.amaran++;
            if (v.lat === null || v.lat === undefined) return;
            var xy = kedudukanPapar(v, kini);
            if (v.anim) adaAnimasi = true;
            ciri.push({ type: "Feature", geometry: { type: "Point", coordinates: xy }, properties: {
                no: v.no, status: st, laju: v.laju, arah: v.arah, amaran: v.amaran || 0,
                panah: st === "BERGERAK" && v.arah !== null && v.arah !== undefined
            } });
            if (lapis.jejak && v.jejak && v.jejak.length > 1) {
                jejakSemua.push({ type: "Feature", properties: {}, geometry: { type: "LineString", coordinates: v.jejak.map(function (p) { return [p[0], p[1]]; }).concat([xy]) } });
            }
            if (v.no === pilihan) labelPilihan.setLngLat(xy);
        });
        map.getSource("kenderaan").setData({ type: "FeatureCollection", features: ciri });
        if (lapis.jejak) map.getSource("jejak-semua").setData({ type: "FeatureCollection", features: jejakSemua });
        lukisJejakPilihan(kini);

        // Counters and side lists are cheaper to refresh about once a second than on every animation frame.
        if (perluSenarai && kini - senaraiTerakhir > 900) {
            perluSenarai = false;
            senaraiTerakhir = kini;
            $("pl-bil-jumlah").textContent = bil.jumlah;
            $("pl-bil-bergerak").textContent = bil.BERGERAK;
            $("pl-bil-berhenti").textContent = bil.BERHENTI;
            $("pl-bil-tiada").textContent = bil.TIADA_ISYARAT;
            $("pl-bil-amaran").textContent = bil.amaran;
            lukisSenarai();
            lukisAmaran();
            if (butiran) lukisButiranLangsung();
        } else if (perluSenarai) {
            setTimeout(function () { jadual(false); }, 950);
        }

        if (adaAnimasi) {
            // ~12 frames per second is smooth enough for vehicles and keeps big fleets cheap. dijadual stays true so
            // jadual() does not start a second loop meanwhile.
            dijadual = true;
            setTimeout(function () { requestAnimationFrame(lukis); }, 80);
        }
    }

    function lukisJejakPilihan(kini) {
        var v = pilihan && kenderaan.get(pilihan);
        var fc = kosong(), titik = kosong();
        if (v && v.jejak && v.jejak.length > 0 && !mainSemula) {
            var garis = v.jejak.map(function (p) { return [p[0], p[1]]; });
            if (v.lat !== null) garis.push(kedudukanPapar(v, kini));
            fc.features.push({ type: "Feature", properties: {}, geometry: { type: "LineString", coordinates: garis } });
            titik.features = v.jejak.map(function (p) { return { type: "Feature", properties: {}, geometry: { type: "Point", coordinates: [p[0], p[1]] } }; });
        }
        map.getSource("jejak-pilihan").setData(fc);
        map.getSource("jejak-titik").setData(titik);
    }

    function lukisSenarai() {
        var ul = $("pl-senarai");
        var semua = [];
        kenderaan.forEach(function (v) { if (lulus(v)) semua.push(v); });
        semua.sort(function (a, b) { return (b.amaran > 0) - (a.amaran > 0) || (a.no < b.no ? -1 : a.no > b.no ? 1 : 0); });
        var tunjuk = semua.slice(0, 300);
        var frag = document.createDocumentFragment();
        if (tunjuk.length === 0) frag.appendChild(buat("li", "kosong", pmhsT("Tiada kenderaan sepadan dengan penapis.")));
        tunjuk.forEach(function (v) {
            var st = status(v);
            var li = buat("li", v.no === pilihan ? "dipilih" : "");
            var b = buat("button", "pl-baris");
            b.type = "button";
            b.dataset.no = v.no;
            var titik = buat("span", "titik " + (v.amaran > 0 ? "amaran" : st === "BERGERAK" ? "bergerak" : st === "BERHENTI" ? "berhenti" : "tiada"));
            var utama = buat("span", "pl-baris-utama");
            utama.appendChild(buat("strong", null, v.no));
            utama.appendChild(buat("span", "kecil", [nama.mod[v.mod] || (v.berdaftar ? v.mod : pmhsT("Belum didaftar")), v.syarikat].filter(Boolean).join(" · ")));
            var kanan = buat("span", "pl-baris-kanan");
            kanan.appendChild(buat("span", null, st === "TIADA_ISYARAT" ? LABEL_STATUS[st] : laju(v.laju)));
            kanan.appendChild(buat("span", "kecil", lalu(v.masa)));
            b.appendChild(titik); b.appendChild(utama); b.appendChild(kanan);
            if (v.amaran > 0) b.appendChild(buat("span", "pl-lencana", String(v.amaran)));
            li.appendChild(b);
            frag.appendChild(li);
        });
        if (semua.length > tunjuk.length) frag.appendChild(buat("li", "kosong", pmhsT("… dan {0} lagi. Gunakan penapis atau carian.", semua.length - tunjuk.length)));
        ul.replaceChildren(frag);
    }

    function lukisAmaran() {
        var lencana = $("pl-lencana-amaran");
        lencana.hidden = amaranBaharu === 0;
        lencana.textContent = amaranBaharu > 99 ? "99+" : String(amaranBaharu);

        var dipapar = amaran.filter(function (a) {
            var v = kenderaan.get(a.noPendaftaran);
            return !v || lulus(v);
        });
        // map overlay
        map.getSource("amaran").setData({ type: "FeatureCollection", features: lapis.amaran ? dipapar.filter(function (a) { return a.latitud !== null; }).map(function (a) {
            return { type: "Feature", geometry: { type: "Point", coordinates: [a.longitud, a.latitud] },
                properties: { tahap: a.tahap, label: a.noPendaftaran + " · " + fmtPenuh.format(new Date(a.masa)) + " · " + a.mesej } };
        }) : [] });

        var ul = $("pl-amaran");
        var frag = document.createDocumentFragment();
        if (dipapar.length === 0) frag.appendChild(buat("li", "kosong", pmhsT("Tiada amaran belum diakui dalam 24 jam lepas.")));
        dipapar.slice(0, 100).forEach(function (a) {
            var li = buat("li", "tahap-" + String(a.tahap).toLowerCase());
            var d1 = buat("div");
            var b = buat("button", "pautan", a.noPendaftaran);
            b.type = "button";
            b.addEventListener("click", function () { pilih(a.noPendaftaran, true, a); });
            d1.appendChild(b);
            d1.appendChild(document.createTextNode(" · " + a.jenis.replace(/_/g, " ").toLowerCase()));
            d1.appendChild(buat("span", "label-tahap", a.tahap));
            li.appendChild(d1);
            var d2 = buat("div", "kecil", a.mesej + " · " + fmtPenuh.format(new Date(a.masa)) + " ");
            var p = buat("a", null, pmhsT(a.rakamanId ? "Playback" : "Jejak"));
            p.href = a.rakamanId ? "/telematik/main-semula?rakaman=" + a.rakamanId
                : "/telematik/main-semula?no=" + encodeURIComponent(a.noPendaftaran) + "&dari=" + encodeURIComponent(new Date(Date.parse(a.masa) - 300000).toISOString())
                  + "&hingga=" + encodeURIComponent(new Date(Date.parse(a.masa) + 300000).toISOString());
            d2.appendChild(p);
            li.appendChild(d2);
            frag.appendChild(li);
        });
        ul.replaceChildren(frag);
    }

    // ------------------------------------------------------------------ selection, details, follow
    function pilih(no, zum, amaranDipilih) {
        if (!no) return;
        if (mainSemula && mainSemula.no !== no) tamatMainSemula();
        pilihan = no;
        map.setFilter("kenderaan-pilih", ["==", ["get", "no"], no]);
        tukarTab("butiran");
        $("pl-butiran-kosong").hidden = true;
        $("pl-butiran").hidden = false;
        $("pl-b-no").textContent = no;
        $("pl-b-dl").replaceChildren(buat("dt", null, pmhsT("Memuatkan…")));
        $("pl-b-amaran").replaceChildren();
        $("pl-ms-bantuan").textContent = pmhsT("Maksimum {0} jam.", tetapan.julatMainSemulaMaksJam);
        var kini = Date.now();
        $("pl-ms-dari").value = keInputMyt(kini - 3600000);
        $("pl-ms-hingga").value = keInputMyt(kini);
        kemaskiniPautanPenuh();

        var v = kenderaan.get(no);
        labelPilihan.getElement().textContent = no;
        if (v && v.lat !== null && v.lat !== undefined) labelPilihan.setLngLat([v.lon, v.lat]).addTo(map); else labelPilihan.remove();
        if (amaranDipilih && amaranDipilih.latitud !== null) {
            map.easeTo({ center: [amaranDipilih.longitud, amaranDipilih.latitud], zoom: Math.max(map.getZoom(), 14) });
        } else if (zum && v && v.lat !== null && v.lat !== undefined) {
            map.easeTo({ center: [v.lon, v.lat], zoom: Math.max(map.getZoom(), tetapan.zumIkut - 1) });
        }
        muatButiran(no, true);
        jadual(true);
    }

    function nyahPilih() {
        if (mainSemula) tamatMainSemula();
        pilihan = null; butiran = null;
        setIkut(false);
        map.setFilter("kenderaan-pilih", ["==", ["get", "no"], ""]);
        map.getSource("laluan-pilihan").setData(kosong());
        labelPilihan.remove();
        $("pl-butiran").hidden = true;
        $("pl-butiran-kosong").hidden = false;
        tukarTab("senarai");
        jadual(true);
    }

    function muatButiran(no, jejakJuga) {
        ambilAktif(el.dataset.butiran + encodeURIComponent(no)).then(function (d) {
            if (pilihan !== no) return;
            butiran = d;
            var v = kenderaan.get(no);
            if (!v && d.lat !== null) {
                v = { no: no, syarikat: d.syarikat, mod: d.mod, berdaftar: d.berdaftar, amaran: 0, masa: d.masa ? Date.parse(d.masa) : null,
                      lat: d.lat, lon: d.lon, laju: d.laju, arah: d.arah, negeri: null, pemandu: null, laluan: null };
                kenderaan.set(no, v);
            }
            var bentuk = d.perjalanan && d.perjalanan.bentukGeoJson ? JSON.parse(d.perjalanan.bentukGeoJson) : null;
            map.getSource("laluan-pilihan").setData(bentuk ? { type: "Feature", properties: {}, geometry: bentuk } : kosong());
            lukisButiranLangsung();
            var ul = $("pl-b-amaran");
            ul.replaceChildren();
            if (d.amaran.length === 0) ul.appendChild(buat("li", "kosong", pmhsT("Tiada amaran.")));
            d.amaran.forEach(function (a) {
                var li = buat("li", "tahap-" + String(a.tahap).toLowerCase());
                li.appendChild(buat("div", null, fmtPenuh.format(new Date(a.masa)) + " · " + pmhsT(a.jenis.replace(/_/g, " ").toLowerCase()) + (a.diakuiPada ? " " + pmhsT("(diakui)") : "")));
                li.appendChild(buat("div", "kecil", a.mesej));
                ul.appendChild(li);
            });
            if (jejakJuga) muatJejakTerkini(no);
        }).catch(function (e) {
            if (pilihan !== no) return;
            $("pl-b-dl").replaceChildren(buat("dt", "ralat", e.message));
        });
    }

    // Recent trail of the selected vehicle from the hub's history (the browser only holds what arrived since the page opened).
    function muatJejakTerkini(no) {
        var hingga = new Date(), dari = new Date(hingga.getTime() - tetapan.minitJejak * 60000);
        ambil(el.dataset.jejak + "?no=" + encodeURIComponent(no) + "&dari=" + encodeURIComponent(dari.toISOString()) + "&hingga=" + encodeURIComponent(hingga.toISOString()))
            .then(function (d) {
                var v = kenderaan.get(no);
                if (!v || pilihan !== no) return;
                var lama = v.jejak || [];
                var j = d.sampel.map(function (s) { return [s.longitud, s.latitud, Date.parse(s.masa)]; });
                var akhir = j.length ? j[j.length - 1][2] : 0;
                v.jejak = j.concat(lama.filter(function (p) { return p[2] > akhir; })).slice(-tetapan.titikJejakMaks);
                jadual(false);
            })
            .catch(function () { /* trail is optional */ });
    }

    function baris(dl, label, nilai) {
        dl.appendChild(buat("dt", null, label));
        dl.appendChild(buat("dd", null, nilai === null || nilai === undefined || nilai === "" ? "-" : nilai));
    }

    // Static details from the lookup, live values (speed, heading, position, status) from the stream.
    function lukisButiranLangsung() {
        var d = butiran;
        if (!d || d.no !== pilihan) return;
        var v = kenderaan.get(pilihan) || {};
        var st = v.masa ? status(v) : "TIADA_ISYARAT";
        var s = $("pl-b-status");
        s.className = "status status-" + st.toLowerCase();
        s.textContent = LABEL_STATUS[st];
        var dl = $("pl-b-dl");
        dl.replaceChildren();
        baris(dl, pmhsT("Syarikat"), (d.namaSyarikat || "-") + " (" + d.syarikat + ")");
        baris(dl, pmhsT("Mod"), d.namaMod || (d.berdaftar ? d.mod : pmhsT("Belum didaftarkan dalam Modul Pentadbiran")));
        var lebih = d.hadLajuKmj && v.laju > d.hadLajuKmj;
        baris(dl, pmhsT("Kelajuan"), laju(v.laju) + (d.hadLajuKmj ? " " + pmhsT("(had {0})", d.hadLajuKmj) : "") + (lebih ? " ⚠ " + pmhsT("melebihi had") : ""));
        baris(dl, pmhsT("Arah"), arahTeks(v.arah));
        baris(dl, pmhsT("Isyarat terakhir"), v.masa ? fmtPenuh.format(new Date(v.masa)) + " (" + lalu(v.masa) + ")" : "-");
        baris(dl, pmhsT("Lokasi"), v.lat !== null && v.lat !== undefined ? v.lat.toFixed(5) + ", " + v.lon.toFixed(5) : "-");
        baris(dl, pmhsT("Negeri / daerah"), [d.negeri, d.daerah].filter(Boolean).join(" / ") || (v.negeri ? nama.negeri[v.negeri] : null));
        baris(dl, pmhsT("Pemandu"), d.pemandu ? d.pemandu.nama + " " + pmhsT("(sejak {0})", fmtPenuh.format(new Date(d.pemandu.sejak))) : pmhsT("Tiada pemandu ditugaskan"));
        if (d.perjalanan) {
            var p = d.perjalanan;
            baris(dl, pmhsT("Laluan"), p.laluanKod + " · " + p.laluanNama);
            baris(dl, pmhsT("Perjalanan"), fmtMasa.format(new Date(p.rancangBertolak)).slice(0, 5) + "–" + fmtMasa.format(new Date(p.rancangTiba)).slice(0, 5)
                + " · " + pmhsT("hentian {0}/{1}", p.hentianDilawati, p.hentianJumlah));
        }
        if (d.kategoriPermit || d.noPermit) baris(dl, "Permit", [d.kategoriPermit, d.noPermit].filter(Boolean).join(" · "));
        baris(dl, pmhsT("Sumber data"), d.sumber);
    }

    function ikutKenderaan() {
        var v = kenderaan.get(pilihan);
        if (!v || v.lat === null || v.lat === undefined) return;
        map.easeTo({ center: [v.lon, v.lat], zoom: Math.max(map.getZoom(), tetapan.zumIkut), duration: Math.min(1000, tetapan.selangTolakSaat * 1000) });
    }

    function setIkut(ya) {
        ikut = ya;
        var b = $("pl-ikut");
        b.setAttribute("aria-pressed", ya ? "true" : "false");
        b.textContent = ya ? pmhsT("Berhenti ikut") : pmhsT("Ikut kenderaan");
        if (ya) ikutKenderaan();
    }

    // ------------------------------------------------------------------ history playback
    function kemaskiniPautanPenuh() {
        $("pl-ms-penuh").href = "/telematik/main-semula?no=" + encodeURIComponent(pilihan || "") + "&dari=" + encodeURIComponent($("pl-ms-dari").value)
            + "&hingga=" + encodeURIComponent($("pl-ms-hingga").value);
    }

    function muatMainSemula() {
        var dari = dariInputMyt($("pl-ms-dari").value), hingga = dariInputMyt($("pl-ms-hingga").value);
        var bantuan = $("pl-ms-bantuan");
        if (isNaN(dari) || isNaN(hingga) || dari >= hingga) { bantuan.textContent = pmhsT("Masa mula mesti sebelum masa tamat."); return; }
        if (hingga - dari > tetapan.julatMainSemulaMaksJam * 3600000) { bantuan.textContent = pmhsT("Julat maksimum {0} jam.", tetapan.julatMainSemulaMaksJam); return; }
        var no = pilihan;
        bantuan.textContent = pmhsT("Memuatkan jejak…");
        ambilAktif(el.dataset.jejak + "?no=" + encodeURIComponent(no) + "&dari=" + encodeURIComponent(new Date(dari).toISOString()) + "&hingga=" + encodeURIComponent(new Date(hingga).toISOString()))
            .then(function (d) {
                if (pilihan !== no) return;
                if (!d.sampel.length) { bantuan.textContent = pmhsT("Tiada data GPS dalam tempoh ini."); return; }
                bantuan.textContent = pmhsT("{0} titik, {1} amaran.", d.sampel.length, d.amaran.length);
                mulaMainSemula(no, d);
            })
            .catch(function (e) { bantuan.textContent = e.message; });
    }

    function mulaMainSemula(no, d) {
        if (mainSemula) hentiMain();
        setIkut(false);
        var masa = d.sampel.map(function (s) { return Date.parse(s.masa); });
        mainSemula = { no: no, sampel: d.sampel, masa: masa, jam: masa[0], indeks: 0, berjalan: false, akhir: null };
        ["kenderaan", "kenderaan-halo", "kenderaan-pilih", "kluster", "jejak-pilihan", "jejak-pilihan-latar", "jejak-titik", "jejak-semua", "amaran"].forEach(function (id) {
            map.setLayoutProperty(id, "visibility", "none");
        });
        Object.keys(penandaKluster).forEach(function (id) { penandaKluster[id].remove(); });
        labelPilihan.remove();
        map.getSource("ms-jejak").setData({ type: "Feature", properties: {}, geometry: { type: "LineString", coordinates: d.sampel.map(function (s) { return [s.longitud, s.latitud]; }) } });
        map.getSource("ms-amaran").setData({ type: "FeatureCollection", features: d.amaran.filter(function (a) { return a.latitud !== null; }).map(function (a) {
            return { type: "Feature", geometry: { type: "Point", coordinates: [a.longitud, a.latitud] }, properties: { label: fmtPenuh.format(new Date(a.masa)) + " · " + a.mesej } };
        }) });
        var b = new maplibregl.LngLatBounds();
        d.sampel.forEach(function (s) { b.extend([s.longitud, s.latitud]); });
        map.fitBounds(b, { padding: 60, maxZoom: 16 });
        $("pl-main-semula-bar").hidden = false;
        $("pl-ms-tajuk").textContent = pmhsT("Main semula {0}", no);
        $("pl-ms-gelangsar").max = String(d.sampel.length - 1);
        paparMain(masa[0]);
    }

    function kedudukanMain(t) {
        var m = mainSemula, s = m.sampel, ms = m.masa;
        while (m.indeks < s.length - 1 && ms[m.indeks + 1] <= t) m.indeks++;
        while (m.indeks > 0 && ms[m.indeks] > t) m.indeks--;
        var i = m.indeks, j = Math.min(i + 1, s.length - 1);
        var span = ms[j] - ms[i], f = span > 0 ? Math.min(1, Math.max(0, (t - ms[i]) / span)) : 0;
        var a = s[i], b = s[j];
        return { lon: a.longitud + (b.longitud - a.longitud) * f, lat: a.latitud + (b.latitud - a.latitud) * f,
            laju: a.kelajuanKmj === null ? null : a.kelajuanKmj + ((b.kelajuanKmj === null ? a.kelajuanKmj : b.kelajuanKmj) - a.kelajuanKmj) * f,
            arah: a.arahDarjah };
    }

    function paparMain(t) {
        var m = mainSemula;
        m.jam = Math.min(Math.max(t, m.masa[0]), m.masa[m.masa.length - 1]);
        var k = kedudukanMain(m.jam);
        map.getSource("ms-kini").setData({ type: "Feature", geometry: { type: "Point", coordinates: [k.lon, k.lat] }, properties: { arah: k.arah } });
        $("pl-ms-gelangsar").value = String(m.indeks);
        $("pl-ms-masa").textContent = fmtPenuh.format(new Date(m.jam));
        $("pl-ms-laju").textContent = laju(k.laju);
    }

    function langkahMain(sekarang) {
        var m = mainSemula;
        if (!m || !m.berjalan) return;
        if (m.akhir !== null) paparMain(m.jam + (sekarang - m.akhir) * parseFloat($("pl-ms-kadar").value));
        m.akhir = sekarang;
        if (m.jam >= m.masa[m.masa.length - 1]) { hentiMain(); return; }
        requestAnimationFrame(langkahMain);
    }

    function mainAtauJeda() {
        var m = mainSemula;
        if (!m) return;
        if (m.berjalan) { hentiMain(); return; }
        if (m.jam >= m.masa[m.masa.length - 1]) paparMain(m.masa[0]);
        m.berjalan = true; m.akhir = null;
        $("pl-ms-main").textContent = pmhsT("⏸ Jeda");
        requestAnimationFrame(langkahMain);
    }

    function hentiMain() {
        if (mainSemula) mainSemula.berjalan = false;
        $("pl-ms-main").textContent = pmhsT("▶ Main");
    }

    function tamatMainSemula() {
        hentiMain();
        mainSemula = null;
        ["ms-jejak", "ms-amaran", "ms-kini"].forEach(function (id) { map.getSource(id).setData(kosong()); });
        ["kenderaan", "kenderaan-halo", "kenderaan-pilih", "kluster", "jejak-pilihan", "jejak-pilihan-latar", "jejak-titik", "amaran"].forEach(function (id) {
            map.setLayoutProperty(id, "visibility", "visible");
        });
        map.setLayoutProperty("jejak-semua", "visibility", lapis.jejak ? "visible" : "none");
        $("pl-main-semula-bar").hidden = true;
        var v = pilihan && kenderaan.get(pilihan);
        if (v && v.lat !== null && v.lat !== undefined) { labelPilihan.setLngLat([v.lon, v.lat]).addTo(map); map.easeTo({ center: [v.lon, v.lat] }); }
        labelKluster();
        jadual(true);
    }

    // ------------------------------------------------------------------ zones
    function muatZon() {
        ambil(el.dataset.zon).then(function (fc) {
            if (fc && fc.features) map.getSource("zon").setData(fc);
        }).catch(function () { /* zones are optional */ });
    }

    // ------------------------------------------------------------------ live connection
    var sumber = null, tinjau = null, cubaStrim = null;
    function keadaan(k, teks) {
        var s = $("pl-sambungan");
        s.dataset.keadaan = k;
        s.textContent = teks;
    }

    function sambung() {
        if (!window.EventSource) { mulaTinjau(); return; }
        if (sumber) sumber.close();
        sumber = new EventSource(el.dataset.strim);
        sumber.addEventListener("snapshot", function (e) {
            hentiTinjau();
            terimaSnapshot(JSON.parse(e.data));
            keadaan("langsung", pmhsT("Langsung · dikemas kini setiap {0} saat", tetapan.selangTolakSaat));
        });
        sumber.addEventListener("kedudukan", function (e) { if (tetapan) terimaKedudukan(JSON.parse(e.data)); });
        sumber.addEventListener("amaran", function (e) { if (tetapan) terimaAmaran(JSON.parse(e.data)); });
        sumber.onopen = function () { if (tetapan) keadaan("langsung", pmhsT("Langsung · dikemas kini setiap {0} saat", tetapan.selangTolakSaat)); };
        sumber.onerror = function () {
            // CONNECTING: EventSource retries by itself (normal when the stream ends at token expiry).
            // CLOSED: the portal refused (session ended, proxy without streaming): fall back to polling and try again later.
            if (sumber.readyState === EventSource.CLOSED) {
                sumber = null;
                mulaTinjau();
                clearTimeout(cubaStrim);
                cubaStrim = setTimeout(sambung, 60000);
            } else {
                keadaan("menyambung", pmhsT("Menyambung semula…"));
            }
        };
    }

    function mulaTinjau() {
        if (tinjau) return;
        var sekali = function () {
            ambil(el.dataset.sumber).then(function (d) {
                terimaSnapshot(d);
                keadaan("tinjau", pmhsT("Tinjauan setiap {0} saat (tolakan langsung tidak tersedia)", tetapan.selangTinjauSaat));
            }).catch(function (e) { keadaan("terputus", "Terputus: " + e.message); });
        };
        sekali();
        tinjau = setInterval(sekali, Math.max(5, tetapan ? tetapan.selangTinjauSaat : 15) * 1000);
    }

    function hentiTinjau() {
        if (tinjau) { clearInterval(tinjau); tinjau = null; }
    }

    // Status goes stale without new data (pmhsT("Tiada isyarat") after minit_aktif): recount every 15 s.
    setInterval(function () { if (tetapan) jadual(true); }, 15000);

    // ------------------------------------------------------------------ controls
    function tukarTab(nama) {
        ["senarai", "butiran", "amaran"].forEach(function (n) {
            $("pl-tab-" + n).setAttribute("aria-selected", n === nama ? "true" : "false");
            $("pl-panel-" + n).hidden = n !== nama;
        });
        if (nama === "amaran") { amaranBaharu = 0; jadual(true); }
    }
    ["senarai", "butiran", "amaran"].forEach(function (n) {
        $("pl-tab-" + n).addEventListener("click", function () { tukarTab(n); });
    });

    [["pl-mod", "mod"], ["pl-syarikat", "syarikat"], ["pl-negeri", "negeri"], ["pl-status", "status"]].forEach(function (x) {
        // A new filter zooms the map to the vehicles it leaves; live updates never move the map by themselves.
        $(x[0]).addEventListener("change", function () { penapis[x[1]] = this.value; jadual(true); muatKeSemua(); });
    });
    var cari = $("pl-cari");
    cari.addEventListener("input", function () {
        penapis.cari = this.value.toUpperCase().replace(/[^A-Z0-9]/g, "");
        jadual(true);
        if (kenderaan.has(penapis.cari)) { var no = penapis.cari; penapis.cari = ""; cari.value = ""; pilih(no, true); }
    });
    cari.addEventListener("keydown", function (e) {
        if (e.key !== "Enter") return;
        var no = this.value.toUpperCase().replace(/[^A-Z0-9]/g, "");
        if (no) { penapis.cari = ""; this.value = ""; pilih(no, true); }
    });

    $("pl-lapis-zon").addEventListener("change", function () {
        lapis.zon = this.checked;
        ["zon-isi", "zon-garis"].forEach(function (id) { map.setLayoutProperty(id, "visibility", lapis.zon ? "visible" : "none"); });
    });
    $("pl-lapis-amaran").addEventListener("change", function () { lapis.amaran = this.checked; jadual(true); });
    $("pl-lapis-jejak").addEventListener("change", function () {
        lapis.jejak = this.checked;
        if (!mainSemula) map.setLayoutProperty("jejak-semua", "visibility", lapis.jejak ? "visible" : "none");
        jadual(false);
    });

    $("pl-senarai").addEventListener("click", function (e) {
        var b = e.target.closest("button[data-no]");
        if (b) pilih(b.dataset.no, true);
    });
    $("pl-ikut").addEventListener("click", function () { setIkut(!ikut); });
    $("pl-zum").addEventListener("click", function () {
        var v = pilihan && kenderaan.get(pilihan);
        if (v && v.lat !== null && v.lat !== undefined) map.easeTo({ center: [v.lon, v.lat], zoom: tetapan.zumIkut });
    });
    $("pl-tutup").addEventListener("click", nyahPilih);
    $("pl-ms-muat").addEventListener("click", muatMainSemula);
    $("pl-ms-dari").addEventListener("change", kemaskiniPautanPenuh);
    $("pl-ms-hingga").addEventListener("change", kemaskiniPautanPenuh);
    $("pl-ms-main").addEventListener("click", mainAtauJeda);
    $("pl-ms-tamat").addEventListener("click", tamatMainSemula);
    $("pl-ms-gelangsar").addEventListener("input", function () {
        if (!mainSemula) return;
        hentiMain();
        paparMain(mainSemula.masa[parseInt(this.value, 10)]);
    });

    // ------------------------------------------------------------------ incident heatmap
    function muatHaba() {
        var jenis = $("pl-haba-jenis").value;
        ambil(el.dataset.haba + (jenis ? "?jenis=" + encodeURIComponent(jenis) : "")).then(function (d) {
            haba.data = d;
            var pilih = $("pl-haba-jenis"), semasa = pilih.value;
            pilih.replaceChildren(buat("option", null, pmhsT("Semua jenis")));
            pilih.firstChild.value = "";
            d.jenis.forEach(function (j) { var o = buat("option", null, j.nama + " (" + j.bilangan + ")"); o.value = j.kod; pilih.appendChild(o); });
            pilih.value = semasa;
            map.getSource("haba").setData({ type: "FeatureCollection", features: d.titik.map(function (t) {
                return { type: "Feature", properties: {}, geometry: { type: "Point", coordinates: [t[0], t[1]] } };
            }) });
            $("pl-haba-ringkasan").textContent = pmhsT("({0} insiden, {1} jam lepas)", d.titik.length + (d.terpotong ? "+" : ""), d.jam);
        }).catch(function (e) { $("pl-haba-ringkasan").textContent = pmhsT("(gagal dimuatkan: {0})", e.message); });
    }
    $("pl-lapis-haba").addEventListener("change", function () {
        var ya = this.checked;
        $("pl-haba-jenis-label").hidden = !ya;
        $("pl-haba-petunjuk").hidden = !ya;
        if (!petaSedia) return;
        map.setLayoutProperty("haba", "visibility", ya ? "visible" : "none");
        clearInterval(haba.pemasa);
        if (ya) { muatHaba(); haba.pemasa = setInterval(muatHaba, 5 * 60000); }
    });
    $("pl-haba-jenis").addEventListener("change", muatHaba);

    // ------------------------------------------------------------------ measure distance
    function jarakM(a, b) {
        var R = 6371008.8, r = Math.PI / 180;
        var dLat = (b[1] - a[1]) * r, dLon = (b[0] - a[0]) * r;
        var h = Math.sin(dLat / 2) * Math.sin(dLat / 2) + Math.cos(a[1] * r) * Math.cos(b[1] * r) * Math.sin(dLon / 2) * Math.sin(dLon / 2);
        return 2 * R * Math.asin(Math.min(1, Math.sqrt(h)));
    }
    function teksJarak(m) { return m < 1000 ? Math.round(m) + " m" : (m / 1000).toFixed(m < 10000 ? 2 : 1) + " km"; }
    function lukisUkur() {
        var f = ukur.titik.map(function (t) { return { type: "Feature", properties: {}, geometry: { type: "Point", coordinates: t } }; });
        if (ukur.titik.length > 1) f.push({ type: "Feature", properties: {}, geometry: { type: "LineString", coordinates: ukur.titik } });
        if (petaSedia) map.getSource("ukur").setData({ type: "FeatureCollection", features: f });
        var jumlah = 0;
        for (var i = 1; i < ukur.titik.length; i++) jumlah += jarakM(ukur.titik[i - 1], ukur.titik[i]);
        if (ukur.label) { ukur.label.remove(); ukur.label = null; }
        if (ukur.titik.length) {
            var d = buat("div", "pl-ukur-label", ukur.titik.length > 1 ? teksJarak(jumlah) : pmhsT("Klik titik seterusnya"));
            d.dataset.testid = "pl-ukur-jarak";
            ukur.label = new maplibregl.Marker({ element: d, anchor: "bottom-left", offset: [8, -6] }).setLngLat(ukur.titik[ukur.titik.length - 1]).addTo(map);
        }
        butangUkur.setAttribute("aria-pressed", ukur.aktif ? "true" : "false");
        butangUkur.title = ukur.aktif ? "Selesai mengukur (Esc)" : ukur.titik.length ? "Padam ukuran" : pmhsT("Ukur jarak");
        butangUkur.textContent = ukur.aktif ? "✓" : ukur.titik.length ? "×" : "";
    }
    function tamatUkur() {
        ukur.aktif = false;
        map.getCanvas().style.cursor = "";
        map.doubleClickZoom.enable();
        lukisUkur();
    }
    var butangUkur = buat("button", "pl-ukur-butang");
    butangUkur.type = "button";
    butangUkur.id = "pl-ukur";
    butangUkur.setAttribute("aria-label", pmhsT("Ukur jarak"));
    butangUkur.addEventListener("click", function () {
        if (ukur.aktif) { tamatUkur(); return; }
        if (ukur.titik.length) { ukur.titik = []; lukisUkur(); return; }
        ukur.aktif = true;
        if (ikut) setIkut(false);
        map.doubleClickZoom.disable();
        map.getCanvas().style.cursor = "crosshair";
        lukisUkur();
    });
    map.addControl({
        onAdd: function () { var c = buat("div", "maplibregl-ctrl maplibregl-ctrl-group"); c.appendChild(butangUkur); return c; },
        onRemove: function () {}
    }, "top-right");
    lukisUkur();
    map.on("click", function (e) {
        if (!ukur.aktif) return;
        ukur.titik.push([e.lngLat.lng, e.lngLat.lat]);
        lukisUkur();
    });
    map.on("dblclick", function () { if (ukur.aktif) tamatUkur(); });
    document.addEventListener("keydown", function (e) { if (e.key === "Escape" && ukur.aktif) tamatUkur(); });

    // ------------------------------------------------------------------ track export (GPX / KML)
    function eksport(format) {
        var dari = dariInputMyt($("pl-ms-dari").value), hingga = dariInputMyt($("pl-ms-hingga").value);
        var bantuan = $("pl-ms-bantuan");
        if (!pilihan) return;
        if (isNaN(dari) || isNaN(hingga) || dari >= hingga) { bantuan.textContent = pmhsT("Masa mula mesti sebelum masa tamat."); return; }
        if (hingga - dari > tetapan.julatMainSemulaMaksJam * 3600000) { bantuan.textContent = pmhsT("Julat maksimum {0} jam.", tetapan.julatMainSemulaMaksJam); return; }
        var a = document.createElement("a");
        a.href = el.dataset.eksport + "?no=" + encodeURIComponent(pilihan) + "&dari=" + encodeURIComponent(new Date(dari).toISOString())
            + "&hingga=" + encodeURIComponent(new Date(hingga).toISOString()) + "&format=" + format;
        a.download = "";
        document.body.appendChild(a); a.click(); a.remove();
        bantuan.textContent = pmhsT("Fail {0} dimuat turun (direkod dalam jejak audit).", format.toUpperCase());
    }
    $("pl-eksport-gpx").addEventListener("click", function () { eksport("gpx"); });
    $("pl-eksport-kml").addEventListener("click", function () { eksport("kml"); });

    // ------------------------------------------------------------------ wall-screen (kiosk) mode
    function paparanKiosk() {
        // The whole country first, then every state that has a vehicle with a fix, in code order.
        var negeri = new Set();
        kenderaan.forEach(function (v) { if (v.negeri && v.lat !== null && v.lat !== undefined) negeri.add(v.negeri); });
        return [""].concat(Array.from(negeri).sort());
    }
    function tunjukPaparanKiosk() {
        var senarai = paparanKiosk();
        if (kiosk.indeks >= senarai.length) kiosk.indeks = 0;
        var kod = senarai[kiosk.indeks];
        penapis.negeri = kod;
        $("pl-negeri").value = kod;
        $("pl-kiosk-paparan").textContent = kod ? (nama.negeri[kod] || kod) : pmhsT("Seluruh negara");
        jadual(true);
        muatKeSemua();
    }
    function jamKiosk() {
        $("pl-kiosk-jam").textContent = new Date().toLocaleString(pmhsT.lokal, { timeZone: "Asia/Kuala_Lumpur", weekday: "short", day: "numeric", month: "short", hour: "2-digit", minute: "2-digit", second: "2-digit" });
        var belum = amaran.filter(function (a) { return !a.diakuiPada; });
        var t = $("pl-kiosk-amaran");
        t.textContent = belum.length ? pmhsT("{0} amaran belum diakui · terkini: {1}", belum.length, belum[0].noPendaftaran + " " + belum[0].mesej) : pmhsT("Tiada amaran belum diakui");
        t.dataset.ada = belum.length ? "1" : "";
    }
    function mulaKiosk(skrinPenuh) {
        if (kiosk.aktif || !tetapan) return;
        kiosk.aktif = true; kiosk.indeks = 0; kiosk.jeda = false;
        nyahPilih();
        document.documentElement.classList.add("pl-kiosk");
        $("pl-kiosk-bar").hidden = false;
        $("pl-kiosk-jeda").setAttribute("aria-pressed", "false");
        $("pl-kiosk-jeda").textContent = pmhsT("Jeda putaran");
        if (skrinPenuh && document.documentElement.requestFullscreen) document.documentElement.requestFullscreen().catch(function () { /* not allowed */ });
        setTimeout(function () { map.resize(); tunjukPaparanKiosk(); }, 150);
        jamKiosk();
        kiosk.jam = setInterval(jamKiosk, 1000);
        kiosk.pemasa = setInterval(function () { if (!kiosk.jeda) { kiosk.indeks++; tunjukPaparanKiosk(); } }, Math.max(10, tetapan.kioskSelangSaat) * 1000);
        if (tetapan.kioskKekalAktif) {
            kiosk.nadi = setInterval(function () {
                fetch(el.dataset.nadi, { method: "POST", credentials: "same-origin", headers: { "X-Pmhs-Kiosk": "1" } }).catch(function () { /* next try */ });
            }, 4 * 60000);
        }
    }
    function keluarKiosk() {
        if (!kiosk.aktif) return;
        kiosk.aktif = false;
        [kiosk.jam, kiosk.pemasa, kiosk.nadi].forEach(function (t) { clearInterval(t); });
        document.documentElement.classList.remove("pl-kiosk");
        $("pl-kiosk-bar").hidden = true;
        penapis.negeri = ""; $("pl-negeri").value = "";
        if (document.fullscreenElement && document.exitFullscreen) document.exitFullscreen().catch(function () { /* ignore */ });
        setTimeout(function () { map.resize(); jadual(true); muatKeSemua(); }, 150);
    }
    $("pl-kiosk-mula").addEventListener("click", function () { mulaKiosk(true); });
    $("pl-kiosk-keluar").addEventListener("click", keluarKiosk);
    $("pl-kiosk-jeda").addEventListener("click", function () {
        kiosk.jeda = !kiosk.jeda;
        this.setAttribute("aria-pressed", kiosk.jeda ? "true" : "false");
        this.textContent = kiosk.jeda ? pmhsT("Sambung putaran") : pmhsT("Jeda putaran");
    });

    map.on("load", sambung);
})();
