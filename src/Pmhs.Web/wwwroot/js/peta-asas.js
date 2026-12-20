// Shared basemap helper for every portal map. Load after maplibre-gl.js and lib/pmtiles/pmtiles.js.
// The style comes from /peta/gaya.json: the self-hosted vector map (PMTiles served by the portal) when it is
// installed, otherwise the raster fallback set in Peta:UrlJubin. See src/Pmhs.Web/PetaAsas.cs.
(function () {
    "use strict";
    if (typeof maplibregl === "undefined") return;
    if (typeof pmtiles !== "undefined" && !window.__pmhsPmtiles) {
        var protokol = new pmtiles.Protocol();
        maplibregl.addProtocol("pmtiles", protokol.tile);
        window.__pmhsPmtiles = true;
    }
    window.PmhsPeta = {
        // Style URL for a map container; data-gaya on the element overrides the default.
        gaya: function (el) {
            var url = (el && el.dataset && el.dataset.gaya) || "/peta/gaya.json";
            return new URL(url, window.location.href).href;
        }
    };
})();
