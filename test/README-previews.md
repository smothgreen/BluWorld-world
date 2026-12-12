Offline previews (not Unity captures): `test/spot.py` fetches z12 bundles from the live tile host, meshes the z16 street tiles with the
Unity mesh kit through `MeshDump.exe` (mono) and renders with `test/zraster.py` (numba z-buffer, sun shadows, 2x supersampling).
Build: `mcs -out:test/MeshDump.exe test/MeshDump.cs test/UnityStub.cs unity/BwTile.cs unity/BwMeshKit.cs unity/BwEarcut.cs unity/BwStyles.cs`
Roof check: same sources with `test/RoofStats.cs` -> `mono test/RoofStats.exe <tiles>` counts pitched vs flat and why.
Trees in previews are placeholders (octahedra); Unity draws crown style B.
