#!/usr/bin/env bash
# Rebuilds the vendored map library in src/Pmhs.Web/wwwroot/lib (MapLibre GL JS and PMTiles) from the npm packages.
# MapLibre 6 ships ES modules only, while the portal's map scripts are classic scripts that use the global "maplibregl".
# esbuild wraps the module as that global. The worker is served by the portal itself, so the CSP needs no extra source.
#
# Usage: scripts/bina_maplibre.sh [maplibre version] [pmtiles version]     (needs Node.js and npm)
set -euo pipefail

maplibre="${1:-6.23.1}"
pmtiles="${2:-4.5.0}"
esbuild="0.28.2"
lib="$(cd "$(dirname "$0")/.." && pwd)/src/Pmhs.Web/wwwroot/lib"
kerja="$(mktemp -d)"
trap 'rm -rf "$kerja"' EXIT

cd "$kerja"
npm init -y > /dev/null
npm install --silent --no-audit --no-fund "maplibre-gl@$maplibre" "pmtiles@$pmtiles" "esbuild@$esbuild"

cat > masuk.mjs <<JS
import { setWorkerUrl } from "maplibre-gl";
setWorkerUrl(new URL("maplibre-gl-worker.mjs?v=$maplibre", document.currentScript.src).href);
export * from "maplibre-gl";
JS
# import.meta.url is only MapLibre's fallback for finding the worker, which setWorkerUrl replaces.
npx esbuild masuk.mjs --bundle --minify --format=iife --global-name=maplibregl --log-override:empty-import-meta=silent \
  --outfile="$lib/maplibre-gl/maplibre-gl.js"
sed '/^\/\/# sourceMappingURL=/d' node_modules/maplibre-gl/dist/maplibre-gl-worker.mjs > "$lib/maplibre-gl/maplibre-gl-worker.mjs"
cp node_modules/maplibre-gl/dist/maplibre-gl.css "$lib/maplibre-gl/maplibre-gl.css"
cp node_modules/maplibre-gl/LICENSE.txt "$lib/maplibre-gl/LICENSE.txt"
echo "MapLibre GL JS $maplibre (BSD-3-Clause), built from the npm package maplibre-gl by scripts/bina_maplibre.sh." > "$lib/maplibre-gl/VERSION.txt"

sed '/^\/\/# sourceMappingURL=/d' node_modules/pmtiles/dist/pmtiles.js > "$lib/pmtiles/pmtiles.js"
echo "PMTiles $pmtiles (BSD-3-Clause), copied from the npm package pmtiles/dist by scripts/bina_maplibre.sh." > "$lib/pmtiles/VERSION.txt"
