# BluWorld national tile formats (BWT2 current; BWT1 / BWO1)

## BWT2 (current street tile, 2026-12-06): about 5.6x smaller than BWT1 at the same visible quality
Same addressing and tile frame as BWT1 below. zlib stream. `uv` = unsigned LEB128 varint, `sv` = zigzag varint.
```
char[4] 'BWT2'  u16 version(2)  u8 z  u8 pad  u32 x  u32 y  f64 lon0  f64 lat0  f32 widthM  f32 heightM
terrain:   u16 n(49)  f32 q(0.1 m)  i32 Q00  then n*n sv residuals of planar prediction (row 0 = north, col 0 = west; edges shared)
           Q[r][c] = res + Q[r][c-1] + Q[r-1][c] - Q[r-1][c-1] (first row/col: previous sample), h = Q * q. 49 samples ~ 9 m = the 10 m source's detail
landcover: u16 n(32)  u8[n*n]
buildings: uv count { sv base(ground under footprint, q units, minus Q00)  uv height(dm)  uv minHeight(dm)  u8 kind  u8 roof  u8 heightSource  u8 tier
           uv nRings { uv nPts  sv dx, sv dy ... (0.05 m units, first point from tile centre, then deltas) } }
roads:     uv count { u8 class  u8 width(0.5 m)  u8 bridge  points as above }
water:     uv count { u8 kind  uv nRings { points } }
waterLines:uv count { u8 width(0.5 m)  points }
```
- No trees in the file: the phone places them with `BwTrees.Scatter` (same rule and 32-bit hash as `decode.py scatter_trees`, so previews match).
- Sidecar `16/<x>/<y>.bwi` (zlib, 'BWI2'): uv n, n x 16-byte GERS ids, n names (u8 len + utf8), uv nRoads, road names. Fetched only when a building is tapped or labels are shown.

# BWT1 / BWO1 (v1)

All integers little-endian. Each file is one zlib stream (RFC 1950). Reference decoder: `decode.py`; Unity decoder: `unity/BwTile.cs` (must agree).

## Addressing
- Web Mercator XYZ tiles. Street tiles at **z16** (~447 m at 43°N): `16/<x>/<y>.bwt`. Overview tiles at **z12** (~7.2 km): `12/<x>/<y>.bwo`.
- Each tile has its own local frame: `E = (lon - lon0) * EM(lat0)`, `N = (lat - lat0) * NM(lat0)`, metres, with `(lon0, lat0)` = tile centre and `EM`/`NM` the WGS84 metres per degree at `lat0` (same formula as the Madison pipeline). Because the frame is linear in lon/lat, every tile maps into any world frame with one offset + per-axis scale, and neighbours meet exactly.
- Heights are absolute metres (NAVD88 from USGS 3DEP).

## BWT1 (street tile)
```
char[4] 'BWT1'  u16 version(1)  u8 z  u8 pad  u32 x  u32 y  f64 lon0  f64 lat0  f32 widthM  f32 heightM
heightmap: f32 hmin  u16 n(65)  f32 step(0.05)  u16[n*n]  (h = hmin + v*step; row 0 = north edge, col 0 = west edge; edges shared with neighbours)
landcover: u16 n(32)  u8[n*n]  (row 0 = north) classes below
buildings: u32 count { u8[16] GERS id (Overture, RFC 4122 order)  u32 seed(FNV-1a of id)  f32 base(ground under footprint - hmin)
           f32 height  f32 minHeight  f32 roofHeight(reserved 0)  u8 kind  u8 roof  u8 heightSource  u8 tier
           u8 nRings { u16 nPts  i16[2n] }  (units 0.02 m, E,N from tile centre; ring 0 outer)  u8 len utf8 name }
           buildings are assigned to the tile holding their representative point (no duplicates)
roads:     u32 count { u8 class  u8 width(0.1 m)  u8 bridge  u16 nPts i16[2n]  u8 len utf8 name }   clipped to the tile
water:     u16 count { u8 kind(1 water, 2 pool)  u8 nRings { u16 nPts i16[2n] } }                    clipped to the tile
waterLines:u16 count { u8 width(0.5 m)  u16 nPts i16[2n] }                                           streams, rivers as lines
trees:     u32 count { i16 e  i16 n  u8 size }                                                       deterministic placement
```

## BWO1 (overview tile)
```
header as BWT1 with 'BWO1'; heightmap n=129; landcover n=128
massH  u8[128*128]  max building height per cell (0.5 m units)
massCov u8[128*128] building footprint coverage per cell (0..255)
roads: u32 count { u8 class u8 width(0.1 m) u16 nPts i16[2n] (1 m units) }   motorway..tertiary and rail, simplified
water: u16 count { u16 nPts i16[2n] (1 m units) }                            lakes/rivers > 2000 m2, simplified, outer ring only
```

## Codes
- Land cover: 0 unknown, 1 water, 2 forest, 3 shrub, 4 grass, 5 crop, 6 wetland, 7 barren, 8 urban, 9 lawn, 10 park, 11 paved, 12 sand, 13 golf, 14 pitch, 15 farmyard. Priority: water > land use (smallest polygon wins) > land cover.
- Road class: 1 motorway, 2 trunk, 3 primary, 4 secondary, 5 tertiary, 6 residential/living street, 7 unclassified/unknown, 8 service, 9 track, 10 footway/sidewalk, 11 crosswalk, 12 path/bridleway, 13 cycleway, 14 steps, 15 pedestrian street, 20 rail. Tunnels are left out.
- Building kind: 0 generic, 1 house, 2 shop, 3 apartments, 4 commercial, 5 industrial, 6 garage, 7 shed, 8 barn, 9 office, 10 school, 11 university, 12 church, 13 civic, 14 hospital, 15 hotel, 16 roof/shelter, 17 dormitory, 18 stadium, 19 farm.
- Roof: 0 none, 1 flat, 2 gabled, 3 hipped, 4 pyramidal, 5 gambrel, 6 mansard, 7 saltbox, 8 dome, 9 onion, 10 round, 11 skillion, 12 spherical. Untagged: small houses/garages/sheds/barns (< 400 m2, < 14 m) get gabled, the rest flat.
- Height source: 0 LiDAR (Madison City 2022 DSM, from the Madison registry), 1 OSM height tag, 2 OSM levels x 3.2 m + 1 m, 3 Esri Community Maps, 4 Microsoft ML estimate, 5 fallback by kind (labelled), 6 USGS LiDAR (via Overture), 7 correction (registry/corrections.json).
- Tier: building-fidelity tier (0-5). 1 = generic. Sources, highest wins: Madison registry, landmark record (registry/landmarks), correction; the Unity streamer skips tier >= 4 where crafted art exists.
