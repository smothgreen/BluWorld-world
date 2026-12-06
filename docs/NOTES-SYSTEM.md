# How the map keeps improving without redoing work

Three layers, each changed on its own:

| Layer | Where it lives | What a change costs |
| --- | --- | --- |
| Generic base (footprints, heights, roads, water, terrain, land cover) | Bake from open data -> tiles | Re-bake; only tiles whose bytes change are rewritten and need re-uploading |
| Generic look (facade colours, roof forms, trees, materials) | Unity code (`BwMeshKit`, shaders, kit) | No re-bake: every tile picks it up on the next app build |
| Landmarks (hand-tuned and hero models) | Unity/Blender assets + `registry/landmarks/<slug>.json` | Only that landmark; the generic layer skips tier >= 4 |

## Landmark records (`registry/landmarks/<slug>.json`)
One file per landmark, keyed by the Overture GERS id (stable across monthly releases), with the OSM id as backup.
- `tier` 0-5 (generic massing ... hand-crafted hero), `status` todo / in-progress / needs-review / verified / perfect.
- `asset`: what renders it (Blender file, code, none) and where it lives.
- `checklist`: footprint, height, roof, facade, entrances, surroundings, colliders, lods, phone. Each is todo / in-progress / done / n/a with a note and date. A landmark is `perfect` only when every item is done.
- `references`: photos and documents used (shape and proportion only; original art, no logos), `issues` (opened/closed), `log` (dated, who, what).
- Tools: `python3 -I pipeline/landmarks.py new|log|validate|status`. `registry/STATUS.md` is regenerated from the records.

## Corrections (`registry/corrections.json`)
Fixes that must survive every re-bake: `height`, `minHeight`, `roof`, `kind`, `name`, `hide`, `tier`, by GERS id (or `osm:<id>`), each with a reason, source, date and author. A GERS-id entry wins over an `osm:` entry for the same building. Buildings with a corrected height carry height source 7 (correction) in the tiles.

## Iterating
- Fix one building: add a correction or edit its landmark record, then `bake.py <region> ... --for-buildings <id>` rewrites just its tile (seconds).
- Monthly Overture release: re-run the state (`run_state.py --rebake`); unchanged tiles are not rewritten, and the manifests' per-tile hashes say what to publish.
- Coverage: `pipeline/report.py <out> <title> registry/COVERAGE-<state>.md` lists buildings, tiles, size and the share with real heights per county.
