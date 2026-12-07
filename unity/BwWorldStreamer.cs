// Streams BluWorld national tiles (BWT1 street tiles, BWO1 overview tiles) around a target and builds generic meshes.
// Decode and mesh building run on worker threads; the main thread only uploads meshes (time-sliced).
// World frame = the Madison frame by default (x = East, y = up, z = North, metres from the Terrace origin), so Madison
// content from MadisonRegionStreamer lines up. Floating origin beyond Madison is a later step (see INTEGRATION.md).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace BluWorld.World
{
    public class BwWorldStreamer : MonoBehaviour
    {
        [Header("Tiles")]
        [Tooltip("Folder holding 16/<x>/<y>.bwt and 12/<x>/<y>.bwo. Relative paths are under StreamingAssets.")]
        public string tileRoot = "bluworld-world/dane";
        [Header("World frame (defaults = Madison pipeline origin)")]
        public double originLon = -89.4004587, originLat = 43.0771048, originH0 = 261.526;
        [Header("Streaming")]
        public Transform target;                  // camera or Adam; defaults to Camera.main
        public int streetRadiusTiles = 2;         // 5x5 street tiles (~2.2 km) around the target
        public int overviewRadiusTiles = 2;       // 5x5 overview tiles (~36 km)
        public float streetMaxCameraHeight = 1800f;   // above this only overview tiles are shown
        public float overviewDrop = 1.5f;         // overview ground sits this far below street ground to avoid z-fighting
        public int maxCommitsPerFrame = 1;
        public int maxWorkers = 3;
        [Header("Madison handover")]
        [Tooltip("Skip buildings at or above this fidelity tier (crafted art comes from the Madison streamer). 0 = keep all.")]
        public int skipBuildingTierAtOrAbove = 4;
        [Tooltip("Street tiles whose centre falls inside these world rects (xMin, zMin, xMax, zMax) are left to the Madison streamer.")]
        public List<Vector4> excludeRects = new List<Vector4>();
        [Header("Look")]
        public Material groundMat, wallMat, roofMat, roadMat, waterMat, treeMat;
        public bool drawTrees = true;
        [Tooltip("styles/building-styles.json: rules that decide how categories of generic buildings look. Empty = built-in look.")]
        public TextAsset buildingStyles;
        [Header("Floating origin (off inside Madison; needed state-wide)")]
        [Tooltip("When the target is farther than this from the world origin (metres), re-anchor the world frame on it. 0 = off.")]
        public float floatingOriginDistance = 0f;
        /// Raised after a re-anchor with the exact old->new world mapping; move anything not parented to this streamer with it.
        public event Action<Func<Vector3, Vector3>> OriginShifted;
        public double OriginLon { get { return world.Lon0; } }
        public double OriginLat { get { return world.Lat0; } }

        BwFrame world;
        readonly Dictionary<long, Entry> live = new Dictionary<long, Entry>();
        readonly ConcurrentQueue<Built> done = new ConcurrentQueue<Built>();
        int inflight;
        Mesh treeMesh;
        public int LoadedStreet { get; private set; }
        public int LoadedOverview { get; private set; }
        public float LastCommitMs { get; private set; }

        class Entry { public int z, x, y; public GameObject go; public bool pending; public Matrix4x4[][] trees; public List<V3> treePos; public List<float> treeScale; }
        class Built { public long key; public int z, x, y; public BwMeshData mesh; public string error; }

        static long Key(int z, int x, int y) { return ((long)z << 56) | ((long)x << 28) | (long)y; }

        void Awake()
        {
            world = BwFrame.At(originLon, originLat, originH0);
            if (buildingStyles != null) { try { BwStyleSet.Current = BwStyleSet.Parse(buildingStyles.text); } catch (Exception ex) { Debug.LogError("[BwWorld] building styles: " + ex.Message); } }
            if (target == null && Camera.main != null) target = Camera.main.transform;
            var sh = Shader.Find("BluWorld/VertexColorLit");
            if (groundMat == null) groundMat = new Material(sh);
            if (wallMat == null) wallMat = new Material(sh);
            if (roofMat == null) roofMat = new Material(sh);
            if (roadMat == null) roadMat = new Material(sh);
            if (waterMat == null) { waterMat = new Material(sh); waterMat.SetFloat("_Gloss", 0.8f); }
            if (treeMat == null) { treeMat = new Material(sh); treeMat.enableInstancing = true; }
            treeMesh = BuildTreeMesh();
        }

        string PathFor(int z, int x, int y)
        {
            string root = Path.IsPathRooted(tileRoot) ? tileRoot : Path.Combine(Application.streamingAssetsPath, tileRoot);
            return Path.Combine(root, z.ToString(), x.ToString(), y + (z == 16 ? ".bwt" : ".bwo"));
        }

        void Update()
        {
            if (target == null) return;
            if (floatingOriginDistance > 0 && new Vector2(target.position.x, target.position.z).magnitude > floatingOriginDistance) Reanchor();
            Vector3 p = target.position;
            double lon, lat; world.ToLonLat(p.x, p.z, out lon, out lat);
            var want = new HashSet<long>();
            bool street = p.y < streetMaxCameraHeight;
            Want(16, lon, lat, street ? streetRadiusTiles : -1, want, true);
            Want(12, lon, lat, overviewRadiusTiles, want, false);

            foreach (var k in want)
            {
                if (live.ContainsKey(k) || inflight >= maxWorkers) continue;
                int z = (int)(k >> 56), x = (int)((k >> 28) & 0xfffffff), y = (int)(k & 0xfffffff);
                live[k] = new Entry { z = z, x = x, y = y, pending = true };
                Launch(k, z, x, y);
            }
            var drop = new List<long>();
            foreach (var kv in live) if (!want.Contains(kv.Key) && !kv.Value.pending) drop.Add(kv.Key);
            foreach (var k in drop) { var e = live[k]; if (e.go != null) { DestroyMeshes(e.go); Destroy(e.go); } live.Remove(k); }

            var sw = System.Diagnostics.Stopwatch.StartNew(); int commits = 0; Built b;
            while (commits < maxCommitsPerFrame && done.TryDequeue(out b))
            {
                Entry e;
                if (!live.TryGetValue(b.key, out e)) continue;   // unloaded while building
                e.pending = false;
                if (b.error != null) { Debug.LogWarning("[BwWorld] tile " + b.z + "/" + b.x + "/" + b.y + ": " + b.error); continue; }
                if (b.mesh == null) continue;                   // tile not baked (outside the region)
                e.go = Commit(b); e.treePos = b.mesh.TreePos; e.treeScale = b.mesh.TreeScale; e.trees = TreeBatches(e.treePos, e.treeScale); commits++;
            }
            if (commits > 0) LastCommitMs = (float)sw.Elapsed.TotalMilliseconds;
            int s = 0, o = 0; foreach (var e in live.Values) if (e.go != null) { if (e.z == 16) s++; else o++; }
            LoadedStreet = s; LoadedOverview = o;
            if (drawTrees && street)
                foreach (var e in live.Values)
                    if (e.trees != null) foreach (var batch in e.trees) Graphics.DrawMeshInstanced(treeMesh, 0, treeMat, batch, batch.Length, null, ShadowCastingMode.Off, false);
        }

        void Want(int z, double lon, double lat, int r, HashSet<long> want, bool streetLevel)
        {
            if (r < 0) return;
            double fx, fy; BwTile.LonLatToTile(lon, lat, z, out fx, out fy); int cx = (int)fx, cy = (int)fy;
            for (int dx = -r; dx <= r; dx++)
                for (int dy = -r; dy <= r; dy++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (streetLevel && Excluded(x, y)) continue;
                    want.Add(Key(z, x, y));
                }
        }

        bool Excluded(int x, int y)
        {
            if (excludeRects.Count == 0) return false;
            double lon, lat, e, n; BwTile.TileCenter(x, y, 16, out lon, out lat); world.ToEN(lon, lat, out e, out n);
            foreach (var r in excludeRects) if (e >= r.x && e <= r.z && n >= r.y && n <= r.w) return true;
            return false;
        }

        void Launch(long key, int z, int x, int y)
        {
            inflight++;
            string path = PathFor(z, x, y); var w = world; int skip = skipBuildingTierAtOrAbove;
            Task.Run(() =>
            {
                var res = new Built { key = key, z = z, x = x, y = y };
                try
                {
                    if (File.Exists(path))
                    {
                        var t = BwTile.Decode(File.ReadAllBytes(path));
                        if (skip > 0) t.Buildings.RemoveAll(bb => bb.Tier >= skip);
                        res.mesh = BwMeshKit.Build(t, w);
                    }
                }
                catch (Exception ex) { res.error = ex.Message; }
                done.Enqueue(res);
                System.Threading.Interlocked.Decrement(ref inflight);
            });
        }

        GameObject Commit(Built b)
        {
            var m = b.mesh; var mesh = new Mesh { indexFormat = IndexFormat.UInt32, name = "bw_" + b.z + "_" + b.x + "_" + b.y };
            var v = new Vector3[m.V.Count]; var c = new Color32[m.C.Count];
            float drop = b.z == 16 ? 0f : -overviewDrop;
            for (int i = 0; i < v.Length; i++) { v[i] = new Vector3(m.V[i].x, m.V[i].y + drop, m.V[i].z); c[i] = new Color32(m.C[i].r, m.C[i].g, m.C[i].b, 255); }
            mesh.vertices = v; mesh.colors32 = c;
            var mats = new List<Material>(); int sub = 0;
            var all = new[] { groundMat, wallMat, roofMat, roadMat, waterMat };
            for (int s = 0; s < BwMeshData.SubCount; s++) if (m.T[s].Count > 0) sub++;
            mesh.subMeshCount = sub; sub = 0;
            for (int s = 0; s < BwMeshData.SubCount; s++)
            {
                if (m.T[s].Count == 0) continue;
                mesh.SetTriangles(m.T[s], sub++, false); mats.Add(all[s]);
            }
            mesh.RecalculateBounds(); mesh.RecalculateNormals();
            var go = new GameObject(mesh.name); go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterials = mats.ToArray();
            mr.shadowCastingMode = b.z == 16 ? ShadowCastingMode.On : ShadowCastingMode.Off;
            return go;
        }

        static void DestroyMeshes(GameObject go) { var mf = go.GetComponent<MeshFilter>(); if (mf != null && mf.sharedMesh != null) Destroy(mf.sharedMesh); }

        // Re-anchor the world frame on the target. The frame is linear in lon/lat, so old -> new is exact:
        // new = S * old + T with S = (EMn/EMo, 1, NMn/NMo). Tiles get that scale and offset on their transforms (no rebuild),
        // trees are re-placed, and listeners move everything else.
        void Reanchor()
        {
            double lon, lat; world.ToLonLat(target.position.x, target.position.z, out lon, out lat);
            var nw = BwFrame.At(lon, lat, world.H0); var ow = world;
            float sx = (float)(nw.EM / ow.EM), sz = (float)(nw.NM / ow.NM);
            float tx = (float)((ow.Lon0 - nw.Lon0) * nw.EM), tz = (float)((ow.Lat0 - nw.Lat0) * nw.NM);
            Func<Vector3, Vector3> map = v => new Vector3(v.x * sx + tx, v.y, v.z * sz + tz);
            world = nw;
            foreach (var e in live.Values)
            {
                if (e.go != null) { var tr = e.go.transform; tr.localPosition = map(tr.localPosition); var ls = tr.localScale; tr.localScale = new Vector3(ls.x * sx, ls.y, ls.z * sz); }
                if (e.treePos != null)
                {
                    for (int i = 0; i < e.treePos.Count; i++) { var q = map(new Vector3(e.treePos[i].x, e.treePos[i].y, e.treePos[i].z)); e.treePos[i] = new V3(q.x, q.y, q.z); }
                    e.trees = TreeBatches(e.treePos, e.treeScale);
                }
            }
            target.position = map(target.position);
            // tiles still building use the old frame: drop them so they rebuild in the new one
            var stale = new List<long>(); foreach (var kv in live) if (kv.Value.pending) stale.Add(kv.Key);
            foreach (var k in stale) live.Remove(k);
            if (OriginShifted != null) OriginShifted(map);
        }

        Matrix4x4[][] TreeBatches(List<V3> pos, List<float> scale)
        {
            int n = pos.Count; if (n == 0) return null;
            var batches = new List<Matrix4x4[]>();
            for (int i = 0; i < n; i += 1023)
            {
                int k = Math.Min(1023, n - i); var a = new Matrix4x4[k];
                for (int j = 0; j < k; j++)
                {
                    var p = pos[i + j]; float s = scale[i + j];
                    a[j] = Matrix4x4.TRS(new Vector3(p.x, p.y, p.z), Quaternion.Euler(0, (i + j) * 47 % 360, 0), new Vector3(s, s, s));
                }
                batches.Add(a);
            }
            return batches.ToArray();
        }

        // Low-poly generic tree (trunk + two crown masses), vertex coloured; stands in until the crown-style-B atlas tree is hooked up.
        static Mesh BuildTreeMesh()
        {
            var v = new List<Vector3>(); var c = new List<Color32>(); var t = new List<int>();
            Action<Vector3, float, float, Color32, int> blob = (ctr, r, h, col, seg) =>
            {
                int b0 = v.Count; v.Add(ctr + new Vector3(0, h, 0)); c.Add(col); v.Add(ctr - new Vector3(0, h * 0.6f, 0)); c.Add(col);
                for (int i = 0; i < seg; i++) { float a = i * Mathf.PI * 2 / seg; v.Add(ctr + new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r)); c.Add(col); }
                for (int i = 0; i < seg; i++) { int p0 = b0 + 2 + i, p1 = b0 + 2 + (i + 1) % seg; t.Add(b0); t.Add(p1); t.Add(p0); t.Add(b0 + 1); t.Add(p0); t.Add(p1); }
            };
            var bark = new Color32(92, 70, 52, 255);
            int s0 = v.Count;
            for (int i = 0; i < 5; i++) { float a = i * Mathf.PI * 2 / 5; v.Add(new Vector3(Mathf.Cos(a) * 0.25f, 0, Mathf.Sin(a) * 0.25f)); c.Add(bark); v.Add(new Vector3(Mathf.Cos(a) * 0.18f, 4.2f, Mathf.Sin(a) * 0.18f)); c.Add(bark); }
            for (int i = 0; i < 5; i++) { int a = s0 + 2 * i, b = s0 + 2 * ((i + 1) % 5); t.Add(a); t.Add(a + 1); t.Add(b + 1); t.Add(a); t.Add(b + 1); t.Add(b); }
            blob(new Vector3(0, 5.6f, 0), 3.0f, 2.6f, new Color32(66, 108, 52, 255), 8);
            blob(new Vector3(0.8f, 7.4f, 0.4f), 2.0f, 1.8f, new Color32(84, 126, 60, 255), 7);
            var m = new Mesh { name = "bw_tree" }; m.SetVertices(v); m.SetColors(c); m.SetTriangles(t, 0); m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }

        // Swap the style rules at runtime (editor tweak, remote config). Loaded tiles are dropped and rebuild with the new look; no download.
        public void ApplyStyles(string json)
        {
            BwStyleSet.Current = string.IsNullOrEmpty(json) ? null : BwStyleSet.Parse(json);
            foreach (var e in live.Values) if (e.go != null) { DestroyMeshes(e.go); Destroy(e.go); }
            live.Clear();
        }

        void OnDestroy() { foreach (var e in live.Values) if (e.go != null) { DestroyMeshes(e.go); Destroy(e.go); } live.Clear(); }
    }
}
