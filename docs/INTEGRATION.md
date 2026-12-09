# Dropping the national tiles into the Unity ArtPass project

Do this only when the Mac's Unity editor and the phone are free (one Unity writer at a time; the UFO and Bascom threads use them).
Work in a reversible copy of the ArtPass project, never the canonical project.

1. Copy `unity/*.cs` and `unity/BwVertexColorLit.shader` to `Assets/BluWorld/World/` (new folder; nothing existing is edited).
2. Unpack `dane-tiles-v1.tar` into `Assets/StreamingAssets/bluworld-world/dane/` (122 MB, 16,923 files). For phone builds keep it to the street tiles you need plus `12/` until hosting exists.
3. Add an empty GameObject `BwWorld` with `BwWorldStreamer`. Defaults use the Madison frame (Terrace origin, h0 261.526 m), so tiles line up with the existing Madison world: x = East, y = up, z = North.
   - The ArtPass runtime has a legacy axis swap (x = N, z = -E) in some scripts. If the Madison streamer content is under such a parent, parent `BwWorld` the same way, or rotate it -90 deg about Y. Check one landmark (the Capitol) lines up before anything else.
4. Madison handover, first version: set `excludeRects` to the Madison city cells' world bounds so the existing MadisonRegionStreamer keeps Madison, and the new streamer draws everything outside it. `skipBuildingTierAtOrAbove = 4` keeps crafted landmarks out of the generic layer in any case.
5. Proof (same gates as Madison): editor flight Madison -> Mount Horeb with no stalls; phone walk p95 <= 17 ms and no frame over 33 ms at a Dane County spot outside Madison; overview fly-out with only `12/` tiles loaded.

Known gaps for v1
- No floating origin yet: fine across Dane County (about 60 km); needed before Wisconsin.
- Overview terrain is 129x129 per tile (33k triangles). For the phone, decimate to 65x65 beyond the first ring.
- Land cover comes from Overture (ESA WorldCover-based) and OSM land use: coarse in farmland. Annual NLCD 30 m is the planned upgrade.
- Generic facades are vertex colours only; the Madison kit (MadisonRegionArt / kit_v3) should replace them by building kind as a quality pass.
- Trees are a placeholder low-poly mesh; hook up crown style B with LOD impostors.

## Update 2026-12-09: whole-US streaming (tile host + in-app fallback pack)

The streamer no longer needs tiles in StreamingAssets. It reads three sources (unity/BwTileSource.cs):
1. `fallbackPack`: `StreamingAssets/bluworld-world/us-lod.bwp`, the z8 regional + z5 national levels in one BWP1 file.
   Build it with `python3 -I pipeline/lod_pack.py <us-lod.sqlite.gz or its public URL> us-lod.bwp [--west-limit -130]`
   (`--west-limit -130` leaves Alaska's z8 out of the app; those tiles are fetched instead). This is what makes the ground
   under the camera appear in tens of milliseconds anywhere, even offline.
2. An on-disk LRU cache in `Application.temporaryCachePath/bw-tiles` (`cacheMegabytes`, default 64).
3. `tileBaseUrl`: the public read-only tile set, e.g. `https://pub-xxxx.r2.dev/us/v2` (David chose public read on 2026-12-09).
   z16 street tiles come from whole z12 bundles (`12/X/Y.bwb`); far overview tiles from two HTTP range reads per bundle.

Settings for the national map: `floatingOriginDistance = 2000`; subscribe to `OriginShifted` for anything not parented to
the streamer (Adam, UFO markers, route ribbon). Inside Madison keep it 0 until the Madison streamer listens to it too.

Location API for the native bridge: `JumpTo(lon, lat)` (first GPS fix, search), `LonLatToWorld(lon, lat, above, out pos)`,
`WorldToLonLat(pos, ...)`, `TryGroundY(lon, lat, out y)` (from loaded z12/z8/z5 terrain), `HeightAboveGround`.

Levels and visibility: z16 below `streetMaxHeight` (1800 m above ground), z12 below `overviewMaxHeight` (60 km), z8 shown from
altitude or wherever z12 under the target isn't loaded yet, z5 above `nationalMinHeight` (120 km) or where z8 is missing.
Network failures retry after `retrySeconds`; 404 = nothing baked there (ocean, outside the US).

Headless proof (no Unity): `test/StreamTest.cs` runs the real streamer against `test/UnityStub.cs` and a local range-capable
host (`rangeserve.py`-style). Results 2026-12-09 on real Wisconsin tiles: coarse ground under you in 57 ms (from the pack),
overview in ~230 ms, the street ring in a further ~50 ms after its 4 bundles (1.7 MB) land; relaunch from cache with zero
network; offline with an empty cache still shows the regional ground and retries; a 190 km jump re-anchors and streams the
new area; 250 km altitude swaps to the national level. Engine and phone proof are still to do on the Mac.

Real host, 2026-12-09 (cloud container, `test/SpotTest.cs`, public r2.dev address, empty cache per spot, lower-48 pack 32.6 MB
from `lod_pack.py --west-limit -130`): coarse ground 8-234 ms; overview under you 0.35-0.9 s; full 5x5 street ring + 5x5
overview settled in 2.7-4.2 s with 1.4-4.3 MB downloaded, at Madison, Minneapolis, the Nebraska Sandhills, Manhattan and
Anchorage (Alaska z8 fetched from the host). Phone networks and phone CPUs will be slower; measure on the device.
