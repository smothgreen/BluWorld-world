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
