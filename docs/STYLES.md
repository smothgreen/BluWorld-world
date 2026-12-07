# Building styles: change whole categories without rebuilding tiles

Tiles store facts about each building (outline, height, min height, roof type, kind, fidelity tier, seed).
They never store a look. The device turns facts into meshes, and `styles/building-styles.json` decides the look.

## Three levels of change

| Change | Where | Rebuild |
|---|---|---|
| How a category looks (every tower over 90 m, every downtown office, every house in a region) | `styles/building-styles.json` | none; tiles reload from cache |
| One building's facts (height, roof, kind, hide) | `registry/corrections.json` (by GERS id) | only that building's tile, ~10 s |
| A landmark | `registry/landmarks/*.json` + hand model; tier >= 4 hides the generic shape | none for the map; model ships separately |

## Rules

Rules are checked top to bottom. The first match wins. Buildings that match no rule keep the built-in look.

`match` fields (all optional, all must hold):
- `minHeight`, `maxHeight` (m; max is exclusive), `minArea`, `maxArea` (m², footprint)
- `kinds`: names from `BwStyleSet.KindNames` (same list as `KIND` in pipeline/bake.py)
- `maxTier`: skip buildings above this fidelity tier
- `bbox`: `[W, S, E, N]` degrees (tested at the tile centre), for regional looks
- `ids`: GERS ids; a rule with ids matches only those buildings (overrides all other fields)

`style` fields:
- `walls`, `roof`: hex color palettes; each building picks one by its seed
- `windows`, `windowShare` (0–1 of each floor), `floorHeight`, `groundFloor` (solid base), `maxBands` (cap on floor strips, keeps vertex counts phone-safe)
- `setbacks`: `[{ "at": 0.62, "inset": 0.14 }]` the footprint shrinks toward its centroid at 62% of height
- `crown`: `{ "height": fraction of total, "color" }`
- `roofBox`: mechanical penthouse `{ "scale", "height" (m), "color" }`

## Trying a change

Offline (cloud, no Unity):
```
BW_STYLES=styles/building-styles.json mono test/MeshDump.exe /tmp/m.bin <lon> <lat> <h0> <tiles...>
python3 test/render3d.py /tmp/m.bin out.png <eye x y z> <target x y z>
```
In Unity: assign the JSON to `BwWorldStreamer.buildingStyles`, or call `ApplyStyles(json)` at runtime to swap rules live.
The style file can later be fetched with the tiles (it is a few KB), so looks can change without an app update.

Cost (downtown Minneapolis, 169 tiles): +18% vertices with the default rules. Without a style file the meshes are byte-identical to before.
