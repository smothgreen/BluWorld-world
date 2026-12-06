# BluWorld world pipeline (national generic map)

Cloud-side bake of BluWorld map tiles for anywhere in the US, from open data, in the same frame as the Madison Unity pipeline.

## Run a region
```
pip install pyarrow shapely rasterio numpy pillow
B=<lon0,lat0,lon1,lat1>
python3 -I pipeline/fetch_layer.py buildings building $B data/<region>-buildings.parquet id,names,sources,height,num_floors,min_height,subtype,class,roof_shape,roof_height,is_underground,has_parts,geometry,bbox
python3 -I pipeline/fetch_layer.py transportation segment $B data/<region>-segments.parquet id,names,subtype,class,subclass,road_flags,width_rules,level_rules,geometry,bbox
python3 -I pipeline/fetch_layer.py base water $B data/<region>-water.parquet id,names,subtype,class,is_intermittent,geometry,bbox
python3 -I pipeline/fetch_layer.py base land_cover $B data/<region>-landcover.parquet id,subtype,geometry,bbox
python3 -I pipeline/fetch_layer.py base land_use $B data/<region>-landuse.parquet id,names,subtype,class,surface,geometry,bbox
# USGS 3DEP 1/3 arc-second tiles covering the region (named by NW corner): USGS_13_n44w090.tif ...
curl -O https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/13/TIFF/current/n44w090/USGS_13_n44w090.tif
python3 -I pipeline/q_county.py data/<region>.geojson          # boundary from Overture divisions (edit the name filter)
BW_PROCS=4 python3 -I pipeline/bake.py <region> data/<region>.geojson data out/<region> --madison-registry madison-registry.csv
python3 -I pipeline/render.py coverage out/<region> coverage.png
```
Overture release is pinned in `ov.py` (2026-11-18.0). Reads are anonymous S3 with bbox pushdown; nothing national is downloaded whole.

## Files
- `pipeline/ov.py`, `fetch_layer.py`, `q_county.py`: Overture readers (pyarrow; DuckDB extensions are blocked in the cloud sandbox).
- `pipeline/bake.py`: z16 street tiles + z12 overview tiles + manifest. Deterministic.
- `pipeline/decode.py`: reference decoder. `render.py`: top-down proof renders from decoded tiles.
- `unity/`: `BwTile.cs` (decoder), `BwMeshKit.cs` (generic meshes, worker-thread safe), `BwEarcut.cs`, `BwWorldStreamer.cs` (MonoBehaviour), `BwVertexColorLit.shader`.
- `test/`: `MeshDump.cs` (headless mesh build with the Unity code under mono) and `render3d.py` (offline preview, not a Unity capture).
- `docs/NOTES-SYSTEM.md`: landmark records, corrections and how re-bakes stay incremental.
- `docs/TILE-FORMAT-BWT1.md`: format spec. `docs/INTEGRATION.md`: how to drop it into the ArtPass project.

## Bake a whole state (resumable, county by county)
```
python3 -I pipeline/q_divisions.py US-WI county wi/counties      # one boundary per county
# download the state's USGS_13_*.tif tiles into dem/
BW_PROCS=2 python3 -I pipeline/run_state.py wi data-wi dem out/wi --registry madison-registry.csv   # run 2-3 copies with --only to parallelise
python3 -I pipeline/overview_from_tiles.py out/wi 4                # z12 overview tiles from the finished street tiles
python3 -I test/state_map.py out/wi state.png 24
```

## Status (2026-12-06)
- Format BWT2 (compact). Wisconsin: 904,548 street tiles, 3.84 million buildings, 0.97 GB (BWT1 was 5.4 GB). Minnesota: 1,237,732 street tiles, 3.35 million buildings, 1.24 GB. Dane County 27.5 MB; central Madison (about 180 km2) 3.0 MB.
- Coverage per county: `registry/COVERAGE-wisconsin.md`, `registry/COVERAGE-minnesota.md`. Landmarks: `registry/STATUS.md`.

## Status (2026-12-05)
- Wisconsin v1 baked: all 72 counties, 904,158 street tiles + 3,687 overview tiles, about 3.79 million buildings, 5.4 GB + 85 MB, about 45 minutes on 4 cores (most of it Overture fetches).
  Heights: Microsoft ML 74%, fallback by kind 24%, Esri 1.7%, OSM levels/height 0.2%, LiDAR 4,854 (Madison) + 173 (USGS).
- Dane County v1 baked: 16,837 street tiles + 86 overview tiles, 224,051 buildings, about 122 MB. Tiles are not in git (BluWorld project files: national-map/dane-tiles-v1.tar).
- Unity code is compile-checked (mono with stubs, `test/UnityStub.cs`) and the decoder matches `pipeline/decode.py`. It has not run inside Unity yet.

## Licences
Map data © OpenStreetMap contributors and Overture Maps Foundation (ODbL 1.0); elevation USGS 3DEP (public domain). `unity/BwEarcut.cs` is a port of mapbox/earcut (ISC).
