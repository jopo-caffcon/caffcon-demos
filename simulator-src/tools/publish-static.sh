#!/usr/bin/env bash
# Publishes the Blazor app as plain static files that any static host can serve,
# with the framework folder renamed from "_framework" to "fw" (some hosts reserve names starting with "_").
# Usage: tools/publish-static.sh [output-folder]    (default: ./site)
set -euo pipefail
here="$(cd "$(dirname "$0")/.." && pwd)"
out="${1:-$here/site}"
tmp="$(mktemp -d)"
dotnet publish "$here/src/RoomSim.Web" -c Release -o "$tmp" >/dev/null
rm -rf "$out"; mkdir -p "$out"
cp -r "$tmp/wwwroot/." "$out/"
rm -rf "$tmp"
mv "$out/_framework" "$out/fw"
idx="$out/index.html"
# point the import map, preload and loader script at the renamed folder (file contents are unchanged, so integrity hashes still hold)
sed -i 's#\./_framework/#./fw/#g; s#href="_framework/#href="fw/#g' "$idx"
sed -i 's#<script src="_framework/\(blazor\.webassembly[^"]*\)"></script>#<script src="fw/\1" autostart="false"></script>\n    <script>\n      (function () {\n        const remap = (type, name, url) => typeof url === "string" ? url.replace("_framework/", "fw/") : url;\n        Blazor.start({ loadBootResource: remap, webAssembly: { loadBootResource: remap } });\n      })();\n    </script>#' "$idx"
grep -v 'remap' "$idx" | grep -q '_framework' && { echo "index.html still mentions _framework" >&2; exit 1; }
echo "Static site written to $out ($(find "$out" -type f | wc -l) files)"
