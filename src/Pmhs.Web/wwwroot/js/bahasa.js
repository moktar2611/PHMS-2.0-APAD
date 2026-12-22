// English for texts the scripts write. pmhsT("BM text {0}", value) returns the BM text, or its English when the page is
// in English (<html lang="en">, set by the BM | EN switch). A text missing here is shown in BM. Loaded in <head>, before
// every other script. Page texts are in TerjemahanEn*.cs.
(function () {
    "use strict";
    var EN = {
        // several scripts
        "Bergerak": "Moving", "Berhenti": "Stopped", "Tiada isyarat": "No signal", "km/j": "km/h",
        "Syarikat": "Company", "Kelajuan": "Speed", "Isyarat": "Signal", "Hentaman": "Crash",
        "⏸ Jeda": "⏸ Pause", "▶ Main": "▶ Play", "Memuatkan…": "Loading…",
        "{0} amaran belum diakui": "{0} unacknowledged alerts",
        // notifikasi.js
        "Makluman": "Information", "Rendah": "Low", "Sederhana": "Medium", "Tinggi": "High", "Kritikal": "Critical",
        "baru sahaja": "just now", "{0} minit lalu": "{0} min ago", "{0} jam lalu": "{0} h ago", "{0} hari lalu": "{0} days ago",
        "Notifikasi: tiada yang belum dibaca": "Notifications: none unread", "Notifikasi: {0} belum dibaca": "Notifications: {0} unread",
        "Tiada notifikasi.": "No notifications.", "Tutup": "Close", "jadual, tatal ke sisi": "table, scroll sideways",
        // cabaran.js
        "Mengesahkan anda bukan robot...": "Checking that you are not a robot...",
        "Pengesahan anti-robot gagal. Semak sambungan internet dan cuba lagi.": "The anti-robot check failed. Check your internet connection and try again.",
        // pembantu-ai.js
        "Rujukan": "References", "sumber": "source", "Sedang berfikir…": "Thinking…", "(Tiada jawapan.)": "(No answer.)", "Dihentikan.": "Stopped.",
        "Permintaan gagal ({0}).": "The request failed ({0}).", "Pelayan model gagal.": "The model server failed.",
        "Sesi anda telah tamat. Sila muat semula halaman dan log masuk.": "Your session has ended. Please reload the page and sign in.",
        "Sedang menjana… (boleh mengambil masa)": "Generating… (this may take a while)",
        "Fail terlalu besar (maksimum 500 KB teks).": "The file is too large (at most 500 KB of text).",
        // main-semula.js
        "BREK": "BRAKE", "Graf kelajuan melawan masa": "Graph of speed over time",
        // zon.js
        "Klik pada peta untuk setiap bucu sempadan (sekurang-kurangnya 3).": "Click on the map for each corner of the boundary (at least 3).",
        "Sempadan dimasukkan ke dalam borang. Simpan untuk menyemak dan merekodkannya.": "The boundary has been put in the form. Save to check and record it.",
        // peta-langsung.js
        "U TL T TG S BD B BL": "N NE E SE S SW W NW",
        "{0} s lalu": "{0} s ago", "{0} min lalu": "{0} min ago", "{0} kenderaan": "{0} vehicles",
        "Kenderaan tidak dijumpai atau di luar skop syarikat anda.": "Vehicle not found, or outside your company's scope.",
        "Permintaan tidak sah.": "Invalid request.",
        "Tiada kenderaan sepadan dengan penapis.": "No vehicles match the filter.",
        "… dan {0} lagi. Gunakan penapis atau carian.": "… and {0} more. Use the filter or search.",
        "Belum didaftar": "Not registered", "Belum didaftarkan dalam Modul Pentadbiran": "Not registered in the Administration Module",
        "Tiada amaran.": "No alerts.", "Tiada amaran belum diakui": "No unacknowledged alerts",
        "Tiada amaran belum diakui dalam 24 jam lepas.": "No unacknowledged alerts in the last 24 hours.",
        "{0} amaran belum diakui · terkini: {1}": "{0} unacknowledged alerts · latest: {1}", "(diakui)": "(acknowledged)",
        "Jejak": "Track", "Mod": "Mode", "Arah": "Heading", "Isyarat terakhir": "Last signal", "Lokasi": "Location",
        "Negeri / daerah": "State / district", "Pemandu": "Driver", "Laluan": "Route", "Perjalanan": "Trip", "Sumber data": "Data source",
        "(had {0})": "(limit {0})", "melebihi had": "over the limit", "(sejak {0})": "(since {0})",
        "Tiada pemandu ditugaskan": "No driver assigned", "hentian {0}/{1}": "stop {0}/{1}",
        "Ikut kenderaan": "Follow vehicle", "Berhenti ikut": "Stop following",
        "Maksimum {0} jam.": "At most {0} hours.", "Julat maksimum {0} jam.": "The range can be at most {0} hours.",
        "Masa mula mesti sebelum masa tamat.": "The start time must be before the end time.",
        "Memuatkan jejak…": "Loading the track…", "Tiada data GPS dalam tempoh ini.": "No GPS data in this period.",
        "{0} titik, {1} amaran.": "{0} points, {1} alerts.", "Main semula {0}": "Replay {0}",
        "Langsung · dikemas kini setiap {0} saat": "Live · updated every {0} seconds",
        "Tinjauan setiap {0} saat (tolakan langsung tidak tersedia)": "Checking every {0} seconds (live push not available)",
        "Menyambung semula…": "Reconnecting…", "Semua jenis": "All types",
        "({0} insiden, {1} jam lepas)": "({0} incidents, last {1} hours)", "(gagal dimuatkan: {0})": "(could not be loaded: {0})",
        "Klik titik seterusnya": "Click the next point", "Ukur jarak": "Measure distance",
        "Fail {0} dimuat turun (direkod dalam jejak audit).": "{0} file downloaded (recorded in the audit trail).",
        "Seluruh negara": "Whole country", "Jeda putaran": "Pause rotation", "Sambung putaran": "Resume rotation",
        // alert codes, as the live map lists them
        "laju berlebihan": "overspeeding", "brek kasar": "harsh braking", "pecutan kasar": "harsh acceleration", "belokan kasar": "harsh cornering",
        "hentaman disyaki": "suspected crash", "hentaman": "crash", "masuk zon larangan": "entered a restricted zone", "keluar zon permit": "left the permit zone",
        "keletihan": "fatigue", "keletihan harian": "daily driving limit", "keletihan pemandu": "driver fatigue", "gangguan peranti": "device tampering",
        "lewat bertolak": "departed late", "perjalanan tidak dijalankan": "trip not run", "sisihan laluan": "route deviation", "hentian dilangkau": "stop skipped",
        "lebih muatan": "overloaded", "lewat tiba": "arriving late", "puspakom tamat": "PUSPAKOM expired", "permit tamat": "permit expired",
        "tobtab tidak sah": "invalid TOBTAB licence", "tambang berlebihan": "fare too high", "jarak tidak sepadan": "distance mismatch",
        "pemandu tidak sah": "invalid driver", "evp tidak sah": "invalid eVP", "semakan kenderaan gagal": "vehicle checklist failed",
        "tanpa semakan harian": "no daily checklist"
    };

    function inggeris() { return document.documentElement.lang === "en"; }

    window.pmhsT = function (ms) {
        var nilai = arguments;
        var teks = inggeris() && Object.prototype.hasOwnProperty.call(EN, ms) ? EN[ms] : ms;
        return teks.replace(/\{(\d)\}/g, function (_, i) { return String(nilai[Number(i) + 1]); });
    };
    // Locale for dates and times written by the scripts.
    Object.defineProperty(window.pmhsT, "lokal", { get: function () { return inggeris() ? "en-GB" : "ms-MY"; } });
})();
