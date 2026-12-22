# Caffeinated Consulting demo site

Static files for demo.caffeinatedconsultingco.com, served by a Cloudflare Worker (static assets only) and protected by Cloudflare Access (email one-time code, set up in the Cloudflare dashboard).

`public/` is deployed as is (`npx wrangler deploy` from the repo root, no build step).

Each client project gets its own folder, named after the work rather than the client:

- `public/index.html`: landing page for the demo site; asks visitors to use the link they were sent.
- `public/room-placement/`: exam room placement project
    - `index.html`: project hub page
    - `simulator/`: room simulator (Blazor WebAssembly), built from `simulator-src/`
    - `prototype/`: the clickable prototype artboard from the mockups canvas, run standalone (support.js is the canvas runtime; inter font is OFL)
    - `mockups/mockups.pdf`: the mockups canvas printed to PDF, one page per artboard (re-make it when the canvas changes)
- `simulator-src/`: simulator source (C#/.NET 10)

The root page and hub pages are built from the caffcon-landing repo: from its `src/CaffCon.Site`, run `dotnet run -c Release -- --export-demos <this repo>/public`.

Rebuild the simulator after a change (from `simulator-src`):
1. `dotnet publish src/RoomSim.Web -c Release -o ../sim-build`
2. Replace the contents of `public/room-placement/simulator/` with `../sim-build/wwwroot/`, then delete `../sim-build`.
3. Commit and push. Cloudflare redeploys.
