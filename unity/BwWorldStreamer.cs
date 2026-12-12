// Streams the BluWorld national map around a target and builds generic meshes, anywhere in the US.
// Four levels, finest first: z16 street tiles (~600 m), z12 overview (~10 km), z8 regional (~150 km), z5 national (~1,250 km).
// z8/z5 come from the in-app pack (BWP1), so the ground under the camera is never blank, even offline; z16/z12 come from the
// tile host (BWB1 bundles) through an on-disk LRU cache (BwTileSource). Decode and mesh building run on worker threads;
// the main thread only uploads meshes (time-sliced).
// World frame: x = East, y = up (metres above originH0), z = North, metres from the frame origin. Defaults = the Madison
// pipeline frame, so Madison content from MadisonRegionStreamer lines up. For the whole country turn the floating origin on
// (floatingOriginDistance, e.g. 2000) and listen to OriginShifted to move anything not parented here.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace BluWorld.World
{
    public class BwWorldStreamer : MonoBehaviour
    {
        [Header("Tile sources")]
        [Tooltip("Public read-only tile set, no trailing slash, e.g. https://pub-xxxx.r2.dev/us/v2. Empty = offline (pack + cache only).")]
        public string tileBaseUrl = "";
        [Tooltip("In-app fallback pack (BWP1, z8 + z5) under StreamingAssets, from pipeline/lod_pack.py.")]
        public string fallbackPack = "bluworld-world/us-lod.bwp";
        [Tooltip("On-disk cache cap for downloaded bundles (MB). Lives in Application.temporaryCachePath, so iOS may purge it.")]
        public int cacheMegabytes = 64;
        [Tooltip("Optional folder of loose tiles (16/x/y.bwt, 12/x/y.bwo), relative to StreamingAssets. Editor tests only.")]
        public string tileRoot = "";
        [Header("World frame (defaults = Madison pipeline origin)")]
        public double originLon = -89.4004587, originLat = 43.0771048, originH0 = 261.526;
        [Header("Streaming")]
        public Transform target;                  // camera or Adam; defaults to Camera.main
        public int streetRadiusTiles = 2;         // 5x5 street tiles (~3 km) around the target
        public int overviewRadiusTiles = 2;       // 5x5 overview tiles (~50 km)
        public int regionalRadiusTiles = 1;       // 3x3 regional tiles near the ground, regionalRadiusHigh from altitude
        public int regionalRadiusHigh = 2;
        public int nationalRadiusTiles = 2;
        [Tooltip("Heights are above the ground under the target, in metres.")]
        public float streetMaxHeight = 1800f;     // above this only overview levels are shown
        public float overviewMaxHeight = 60000f;  // above this z12 is unloaded
        public float nationalMinHeight = 120000f; // above this z5 is shown
        public float[] levelDrop = { 0f, 1.5f, 6f, 40f };   // z16, z12, z8, z5: coarser ground sits lower to avoid z-fighting
        public int maxCommitsPerFrame = 1;
        public int maxWorkers = 4;
        public float retrySeconds = 8f;
        [Header("Madison handover")]
        [Tooltip("Skip buildings at or above this fidelity tier (crafted art comes from the Madison streamer). 0 = keep all.")]
        public int skipBuildingTierAtOrAbove = 4;
        [Tooltip("Street tiles whose centre falls inside these world rects (xMin, zMin, xMax, zMax) are left to the Madison streamer.")]
        public List<Vector4> excludeRects = new List<Vector4>();
        [Tooltip("Also cut the excluded rects out of the z12/z8 overview levels (triangles and trees inside are dropped), so the Madison overview is not drawn over.")]
        public bool excludeOverviewLevels = true;
        // M1 fix: the rects are kept in lon/lat (from the start frame) so they stay put across floating-origin shifts and JumpTo.
        readonly List<double[]> excludeLL = new List<double[]>();
        [Header("Look")]
        public Material groundMat, wallMat, roofMat, roadMat, waterMat, treeMat;
        [Tooltip("Overview (z12) building masses. They are clipped away wherever street tiles are loaded, so the coarse squares never stand on top of the real streets and houses.")]
        public Material massMat;
        public bool drawTrees = true;
        [Tooltip("Blender house kit (blender/house_kit.py -> house-kit.bwk, renamed house-kit.bytes). Empty = Resources/house-kit, else generic houses.")]
        public TextAsset houseKit;
        [Tooltip("Within this distance (m) of the camera, kit houses show modelled window depth, trim, columns and rails; beyond it flat quads. Rooflines and porches never change.")]
        public float detailRadius = 160f;
        [Tooltip("Modelled detail meshes are only kept on the GPU near the camera: created inside detailRadius, freed beyond detailRadius + this (m). The packed data stays in RAM.")]
        public float detailKeep = 60f;
        [Tooltip("Main-thread budget per frame for uploading prepared meshes (ms). Buffers are packed on worker threads; this only copies them.")]
        public float uploadBudgetMs = 3f;
        [Tooltip("Tree LOD bands (m): full canopy, then a lighter canopy, then a single rounded mass. Silhouettes keep their size.")]
        public float treeNear = 70f, treeMid = 220f;
        [Tooltip("Street tiles cast shadows. Off saves a shadow pass on phones (M2 heat).")]
        public bool streetShadows = true;
        [Tooltip("styles/building-styles.json: rules that decide how categories of generic buildings look. Empty = built-in look.")]
        public TextAsset buildingStyles;
        [Header("Floating origin (off inside Madison; needed state-wide)")]
        [Tooltip("When the target is farther than this from the world origin (metres), re-anchor the world frame on it. 0 = off.")]
        public float floatingOriginDistance = 0f;
        /// Raised after a re-anchor with the exact old->new world mapping; move anything not parented to this streamer with it.
        /// excludeRects are in the old frame too: update them (or leave the floating origin off where they matter).
        public event Action<Func<Vector3, Vector3>> OriginShifted;
        public double OriginLon { get { return world.Lon0; } }
        public double OriginLat { get { return world.Lat0; } }

        static readonly int[] Zooms = { 16, 12, 8, 5 };
        BwFrame world;
        BwTileSource source;
        BwPack pack;
        CancellationTokenSource cts = new CancellationTokenSource();
        readonly Dictionary<long, Entry> live = new Dictionary<long, Entry>();
        readonly Dictionary<long, float> retryAt = new Dictionary<long, float>();
        readonly ConcurrentQueue<Built> done = new ConcurrentQueue<Built>();
        int inflight, generation;
        Mesh treeMesh;
        public int LoadedStreet { get; private set; }
        public int LoadedOverview { get; private set; }
        public int LoadedRegional { get; private set; }
        public float LastCommitMs { get; private set; }
        /// Tiles requested but not yet built (0 = the area around the target has settled).
        public int Pending { get { int n = 0; foreach (var e in live.Values) if (e.pending) n++; return n; } }
        public float HeightAboveGround { get; private set; }
        public BwTileSource Source { get { return source; } }

        /// TEST ONLY (kit proof builds): popping/memory log hook, (kind, count). Null in normal builds = no cost.
        public static Action<string, int> TestEvent;
        /// Bytes of mesh data currently on the GPU for street/overview tiles (shell + detail), and packed detail kept in RAM.
        public long GpuMeshBytes { get; private set; }
        public long PackedDetailBytes { get; private set; }

        class Entry { public int z, x, y; public GameObject go; public bool pending, empty; public BwTile ground; public Matrix4x4[][] trees; public List<V3> treePos; public List<float> treeScale; public List<byte> treeKind; public List<Chunk> detail; public long gpuBytes, packBytes;
            public byte[] raw; public BwFrame frame; public int skip; public float[] grid; public bool nearBusy; }   // kit street tiles: compressed tile kept to rebuild near detail on demand
        class Chunk { public GameObject near, far; public Vector3 centre; public int index; public bool hasNear; public long nearBytes; }
        class Built { public long key; public int z, x, y, gen; public BwMeshData mesh; public BwPacked shell; public BwPacked[] farParts; public bool[] hasNear; public Vector3[] centres; public float[] grid; public byte[] raw; public BwFrame frame; public BwTile ground; public string error; public bool retry, empty; }
        class NearBuilt { public Entry e; public int gen; public int[] idx; public BwPacked[] packs; }
        readonly Queue<Action> uploads = new Queue<Action>();
        readonly ConcurrentQueue<NearBuilt> nearDone = new ConcurrentQueue<NearBuilt>();
        int nearInflight;

        static long Key(int z, int x, int y) { return ((long)z << 56) | ((long)x << 28) | (long)y; }
        static int Level(int z) { return z == 16 ? 0 : z == 12 ? 1 : z == 8 ? 2 : 3; }

        void Awake()
        {
            world = BwFrame.At(originLon, originLat, originH0);
            foreach (var r in excludeRects) { double a0, b0, a1, b1; world.ToLonLat(r.x, r.y, out a0, out b0); world.ToLonLat(r.z, r.w, out a1, out b1); excludeLL.Add(new[] { a0, b0, a1, b1 }); }
            if (buildingStyles != null) { try { BwStyleSet.Current = BwStyleSet.Parse(buildingStyles.text); } catch (Exception ex) { Debug.LogError("[BwWorld] building styles: " + ex.Message); } }
            if (target == null && Camera.main != null) target = Camera.main.transform;
            var sh = Shader.Find("BluWorld/VertexColorLit");
            if (groundMat == null) groundMat = new Material(sh);
            if (wallMat == null) wallMat = new Material(sh);
            if (roofMat == null) roofMat = new Material(sh);
            if (roadMat == null) roadMat = new Material(sh);
            if (waterMat == null) { waterMat = new Material(sh); waterMat.SetFloat("_Gloss", 0.8f); }
            if (massMat == null) { massMat = new Material(sh); }
            massMat.SetFloat("_StreetClip", 1f);
            if (treeMat == null) { treeMat = new Material(sh); treeMat.enableInstancing = true; }
            treeMesh = BuildTreeMesh();
            try
            {
                var kitAsset = houseKit != null ? houseKit : Resources.Load<TextAsset>("house-kit");
                if (kitAsset != null) { BwKit.Load(kitAsset.bytes); BuildKitTrees(); }
            }
            catch (Exception ex) { Debug.LogError("[BwWorld] house kit: " + ex.Message); }
            source = MakeSource();
        }

        BwTileSource MakeSource()
        {
            string sa = Application.streamingAssetsPath;
            if (!string.IsNullOrEmpty(fallbackPack))
            {
                string pp = Path.IsPathRooted(fallbackPack) ? fallbackPack : Path.Combine(sa, fallbackPack);
                try { if (File.Exists(pp)) pack = new BwPack(pp); else Debug.LogWarning("[BwWorld] no fallback pack at " + pp); }
                catch (Exception ex) { Debug.LogError("[BwWorld] fallback pack: " + ex.Message); }
            }
            BwDiskCache cache = null;
            try { cache = new BwDiskCache(Path.Combine(Application.temporaryCachePath, "bw-tiles"), (long)cacheMegabytes << 20); }
            catch (Exception ex) { Debug.LogWarning("[BwWorld] no tile cache: " + ex.Message); }
            string local = string.IsNullOrEmpty(tileRoot) ? null : Path.IsPathRooted(tileRoot) ? tileRoot : Path.Combine(sa, tileRoot);
            return new BwTileSource(tileBaseUrl, pack, cache, null, local);
        }

        void Update()
        {
            if (target == null) return;
            // M1 fix: the streamer may sit under a parent or at an offset (Madison Root = 6000,0,6000): work in its local space.
            Vector3 p = TargetLocal;
            if (floatingOriginDistance > 0 && new Vector2(p.x, p.z).magnitude > floatingOriginDistance) { Reanchor(null); p = TargetLocal; }
            double lon, lat; world.ToLonLat(p.x, p.z, out lon, out lat);
            float g; HeightAboveGround = TryGroundY(lon, lat, out g) ? p.y - g : p.y;
            float hag = HeightAboveGround;
            bool street = hag < streetMaxHeight, overview = hag < overviewMaxHeight, national = hag > nationalMinHeight;

            // what should be loaded, most urgent first: the coarse ground right under the target, then near-to-far by level
            var want = new List<KeyValuePair<long, double>>(); var wantSet = new HashSet<long>();
            Want(5, lon, lat, national ? nationalRadiusTiles : 0, want, wantSet, 0);
            Want(8, lon, lat, street ? regionalRadiusTiles : regionalRadiusHigh, want, wantSet, 1);
            if (overview) Want(12, lon, lat, overviewRadiusTiles, want, wantSet, 2);
            if (street) Want(16, lon, lat, streetRadiusTiles, want, wantSet, 2);
            want.Sort((p1, p2) => p1.Value.CompareTo(p2.Value));

            float now = Time.realtimeSinceStartup;
            foreach (var kv in want)
            {
                long k = kv.Key; if (inflight >= maxWorkers) break;
                if (live.ContainsKey(k)) continue;
                float t; if (retryAt.TryGetValue(k, out t) && t > now) continue;
                int z = (int)(k >> 56), x = (int)((k >> 28) & 0xfffffff), y = (int)(k & 0xfffffff);
                live[k] = new Entry { z = z, x = x, y = y, pending = true };
                Launch(k, z, x, y);
            }
            var drop = new List<long>();
            foreach (var kv in live) if (!wantSet.Contains(kv.Key) && !kv.Value.pending) drop.Add(kv.Key);
            foreach (var k in drop) { var e = live[k]; if (e.go != null) { DestroyMeshes(e.go); Destroy(e.go); if (TestEvent != null) TestEvent("unload-z" + e.z, 1); } Forget(e); live.Remove(k); }

            var sw = System.Diagnostics.Stopwatch.StartNew(); int commits = 0; Built b;
            while (commits < maxCommitsPerFrame && sw.Elapsed.TotalMilliseconds < uploadBudgetMs && done.TryDequeue(out b))
            {
                Entry e;
                if (b.gen != generation || !live.TryGetValue(b.key, out e)) continue;   // unloaded or re-anchored while building
                e.pending = false;
                if (b.retry) { live.Remove(b.key); retryAt[b.key] = now + retrySeconds; Debug.LogWarning("[BwWorld] tile " + b.z + "/" + b.x + "/" + b.y + " will retry: " + b.error); continue; }
                retryAt.Remove(b.key);
                if (b.error != null) { e.empty = true; Debug.LogWarning("[BwWorld] tile " + b.z + "/" + b.x + "/" + b.y + ": " + b.error); continue; }
                e.ground = b.ground;
                if (b.empty || b.mesh == null || b.shell == null) { e.empty = true; continue; }   // nothing baked there (ocean, outside the US)
                e.go = Commit(b, e); e.treePos = b.mesh.TreePos; e.treeScale = b.mesh.TreeScale; e.treeKind = b.mesh.TreeKind; commits++;
                if (kitTrees == null) e.trees = TreeBatches(e.treePos, e.treeScale);
                if (b.centres != null) e.detail = CommitDetail(b, e);
                if (TestEvent != null) TestEvent("load-z" + b.z, 1);
            }
            // prepared detail meshes upload a few per frame (time-sliced), never all of a tile at once (M-kit 98 ms load hitch)
            NearBuilt nb;
            while (nearDone.TryDequeue(out nb))
            {
                var ne = nb.e; ne.nearBusy = false; if (nb.gen != generation || ne.go == null || ne.detail == null || nb.packs == null) continue;
                for (int q = 0; q < nb.idx.Length; q++)
                {
                    var pk = nb.packs[q]; if (pk == null) continue; Chunk ch = null; foreach (var c in ne.detail) if (c.index == nb.idx[q]) ch = c;
                    if (ch == null || ch.near != null) continue; var cch = ch; var owner = ne; int g2 = nb.gen;
                    uploads.Enqueue(() =>
                    {
                        if (g2 != generation || owner.go == null || owner.detail == null || cch.near != null) return;
                        cch.near = MakeGo(owner.go, pk, "near", true, out cch.nearBytes); cch.near.SetActive(false); owner.gpuBytes += cch.nearBytes; GpuMeshBytes += cch.nearBytes;
                    });
                }
            }
            while (uploads.Count > 0 && sw.Elapsed.TotalMilliseconds < uploadBudgetMs) uploads.Dequeue()();
            if (commits > 0) LastCommitMs = (float)sw.Elapsed.TotalMilliseconds;

            // show a coarse level only where the finer one isn't covering yet (or from altitude)
            bool z12Here = Covered(12, lon, lat), z8Here = Covered(8, lon, lat);
            bool show8 = !street || !z12Here, show5 = national || !z8Here;
            int s = 0, o = 0, r = 0;
            foreach (var e in live.Values)
            {
                if (e.go == null) continue;
                bool vis = e.z == 16 ? street : e.z == 12 ? overview : e.z == 8 ? show8 : show5;
                if (e.go.activeSelf != vis) e.go.SetActive(vis);
                if (e.z == 16) s++; else if (e.z == 12) o++; else r++;
            }
            LoadedStreet = s; LoadedOverview = o; LoadedRegional = r;
            UpdateStreetClip(street);
            // kit detail: modelled windows near the camera, flat ones beyond (per ~110 m chunk, so the swap happens off-screen-small)
            var cam = Camera.main != null ? transform.InverseTransformPoint(Camera.main.transform.position) : TargetLocal;
            if (street)
                foreach (var e in live.Values)
                {
                    if (e.z != 16 || e.detail == null) continue;
                    bool wantNear = false;
                    foreach (var ch in e.detail)
                    {
                        float dx = ch.centre.x - cam.x, dz = ch.centre.z - cam.z, dy = cam.y - ch.centre.y, d2 = dx * dx + dz * dz + dy * dy; bool near = d2 < detailRadius * detailRadius;
                        float keep = detailRadius + detailKeep;
                        // modelled detail lives on the GPU only near the camera: rebuilt on a worker a little before it is needed
                        float pre = detailRadius + detailKeep * 0.5f;
                        if (ch.hasNear && ch.near == null && d2 < pre * pre) wantNear = true;
                        if (!near && ch.near != null && d2 > keep * keep)
                        { DestroyGo(ch.near); ch.near = null; e.gpuBytes -= ch.nearBytes; GpuMeshBytes -= ch.nearBytes; ch.nearBytes = 0; if (TestEvent != null) TestEvent("near-freed", 1); }
                        bool showNear = near && ch.near != null;   // until the near mesh exists, the flat detail stays up (no hole)
                        if (TestEvent != null && ch.near != null && ch.near.activeSelf != showNear) TestEvent(showNear ? "chunk-to-near" : "chunk-to-far", 1);
                        if (ch.near != null && ch.near.activeSelf != showNear) ch.near.SetActive(showNear);
                        if (ch.far != null && ch.far.activeSelf == showNear) ch.far.SetActive(!showNear);
                    }
                    if (wantNear && !e.nearBusy && e.raw != null && nearInflight < 1) RequestNear(e, cam);
                }
            if (drawTrees && street)
            {
                if (kitTrees != null) DrawKitTrees(cam, now);
                else foreach (var e in live.Values)
                    if (e.z == 16 && e.trees != null) foreach (var batch in e.trees) Graphics.DrawMeshInstanced(treeMesh, 0, treeMat, batch, batch.Length, null, ShadowCastingMode.Off, false, gameObject.layer);
            }
        }

        // World-space rectangle covered by loaded street tiles (built or confirmed empty). Overview masses (z12 mass boxes) are
        // clipped inside it by the shader, so a coarse 40 m square never stands over real houses and streets (Dec 12 phone shot).
        static readonly int StreetRectId = Shader.PropertyToID("_BwStreetRect");
        void UpdateStreetClip(bool street)
        {
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue; bool any = false;
            if (street)
                foreach (var e in live.Values)
                {
                    if (e.z != 16 || e.pending) continue;
                    double lonW, latN, lonE, latS; BwTile.TileBounds(e.x, e.y, 16, out lonW, out latS, out lonE, out latN);
                    double ea, na, eb, nb; world.ToEN(lonW, latS, out ea, out na); world.ToEN(lonE, latN, out eb, out nb);
                    var a = transform.TransformPoint(new Vector3((float)ea, 0, (float)na)); var b = transform.TransformPoint(new Vector3((float)eb, 0, (float)nb));
                    x0 = Math.Min(x0, Math.Min(a.x, b.x)); x1 = Math.Max(x1, Math.Max(a.x, b.x)); z0 = Math.Min(z0, Math.Min(a.z, b.z)); z1 = Math.Max(z1, Math.Max(a.z, b.z)); any = true;
                }
            Shader.SetGlobalVector(StreetRectId, any ? new Vector4(x0, z0, x1, z1) : new Vector4(1, 1, -1, -1));   // empty rect = nothing clipped
        }

        void Want(int z, double lon, double lat, int r, List<KeyValuePair<long, double>> want, HashSet<long> set, int rank)
        {
            if (r < 0) return;
            double fx, fy; BwTile.LonLatToTile(lon, lat, z, out fx, out fy); int cx = (int)fx, cy = (int)fy;
            for (int dx = -r; dx <= r; dx++)
                for (int dy = -r; dy <= r; dy++)
                {
                    int x = cx + dx, y = cy + dy;
                    if (z == 16 && Excluded(x, y)) continue;
                    long k = Key(z, x, y); if (!set.Add(k)) continue;
                    double ex = x + 0.5 - fx, ey = y + 0.5 - fy; double d = Math.Sqrt(ex * ex + ey * ey);   // in tiles of this level
                    double pri = (dx == 0 && dy == 0 && z <= 8) ? -1 : rank * 100 + d * (z == 16 ? 1 : 3);
                    want.Add(new KeyValuePair<long, double>(k, pri));
                }
        }

        bool Covered(int z, double lon, double lat)
        {
            double fx, fy; BwTile.LonLatToTile(lon, lat, z, out fx, out fy);
            Entry e; return live.TryGetValue(Key(z, (int)fx, (int)fy), out e) && e.go != null;   // a rendered mesh, not just a finished request (404/offline/error leave the coarser level showing)
        }

        Vector3 TargetLocal { get { return transform.InverseTransformPoint(target.position); } set { target.position = transform.TransformPoint(value); } }

        bool Excluded(int x, int y)
        {
            if (excludeLL.Count == 0) return false;
            double lon, lat; BwTile.TileCenter(x, y, 16, out lon, out lat);
            foreach (var r in excludeLL) if (lon >= r[0] && lon <= r[2] && lat >= r[1] && lat <= r[3]) return true;
            return false;
        }

        // Drops triangles (by centroid) and trees inside the excluded lon/lat rects, in the frame the mesh was built in.
        static void CutExcluded(BwMeshData m, BwFrame w, List<double[]> rects)
        {
            var en = new List<double[]>();
            foreach (var r in rects) { double e0, n0, e1, n1; w.ToEN(r[0], r[1], out e0, out n0); w.ToEN(r[2], r[3], out e1, out n1); en.Add(new[] { e0, n0, e1, n1 }); }
            Func<float, float, bool> inside = (e, n) => { foreach (var r in en) if (e >= r[0] && e <= r[2] && n >= r[1] && n <= r[3]) return true; return false; };
            for (int s = 0; s < BwMeshData.SubCount; s++)
            {
                var t = m.T[s]; var keep = new List<int>(t.Count);
                for (int i = 0; i + 2 < t.Count; i += 3)
                {
                    var a = m.V[t[i]]; var b = m.V[t[i + 1]]; var c = m.V[t[i + 2]];
                    if (inside((a.x + b.x + c.x) / 3f, (a.z + b.z + c.z) / 3f)) continue;
                    keep.Add(t[i]); keep.Add(t[i + 1]); keep.Add(t[i + 2]);
                }
                t.Clear(); t.AddRange(keep);
            }
            for (int i = m.TreePos.Count - 1; i >= 0; i--) if (inside(m.TreePos[i].x, m.TreePos[i].z)) { m.TreePos.RemoveAt(i); m.TreeScale.RemoveAt(i); }
        }

        void Launch(long key, int z, int x, int y)
        {
            inflight++;
            var w = world; int skip = skipBuildingTierAtOrAbove, gen = generation; var src = source; var ct = cts.Token; var drops = (float[])levelDrop.Clone();
            var cut = (excludeLL.Count > 0 && (z == 16 || (excludeOverviewLevels && (z == 12 || z == 8)))) ? new List<double[]>(excludeLL) : null;
            Task.Run(async () =>
            {
                var res = new Built { key = key, z = z, x = x, y = y, gen = gen };
                try
                {
                    var got = await src.GetTile(z, x, y, ct).ConfigureAwait(false);
                    if (got.Status == BwTileSource.Status.Retry) { res.retry = true; res.error = got.Error; }
                    else if (got.Status == BwTileSource.Status.Empty) res.empty = true;
                    else
                    {
                        var t = BwTile.Decode(got.Data);
                        if (skip > 0 && t.Buildings != null) t.Buildings.RemoveAll(bb => bb.Tier >= skip);
                        res.mesh = BwMeshKit.Build(t, w);
                        if (cut != null) { CutExcluded(res.mesh, w, cut); if (res.mesh.TriangleCount == 0 && res.mesh.TreePos.Count == 0) res.empty = true; }
                        if (!res.empty) PrepareGpu(res, drops[Math.Min(Level(z), drops.Length - 1)], drops[0]);
                        if (res.centres != null) { res.raw = got.Data; res.frame = w; }   // rebuilt on a worker when the camera comes near
                        // every level keeps only its height grid (ground lookups); the decoded buildings/roads/water are dropped (memory)
                        res.ground = new BwTile { Magic = t.Magic, Z = t.Z, X = t.X, Y = t.Y, Lon0 = t.Lon0, Lat0 = t.Lat0, WidthM = t.WidthM, HeightM = t.HeightM, HMin = t.HMin, HmN = t.HmN, Height = t.Height };
                    }
                }
                catch (OperationCanceledException) { res.retry = true; res.error = "cancelled"; }
                catch (Exception ex) { res.error = ex.Message; }
                done.Enqueue(res);
                Interlocked.Decrement(ref inflight);
            });
        }

        // Worker thread: pack the shell, and split + pack the kit detail into G x G chunks (about 110 m on a street tile).
        static void PrepareGpu(Built res, float drop, float detailDrop)
        {
            var m = res.mesh; res.shell = BwGpuPack.Pack(m, -drop);
            if (m.Near == null && m.Far == null) return;
            const int G = 4;
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (var q in m.V) { minX = Math.Min(minX, q.x); maxX = Math.Max(maxX, q.x); minZ = Math.Min(minZ, q.z); maxZ = Math.Max(maxZ, q.z); }
            if (m.V.Count == 0) return;
            float cw = Math.Max(1f, (maxX - minX) / G), cd = Math.Max(1f, (maxZ - minZ) / G);
            var np = BwGpuPack.Split(m.Near, minX, minZ, cw, cd, G); var fp = BwGpuPack.Split(m.Far, minX, minZ, cw, cd, G);
            res.farParts = new BwPacked[G * G]; res.hasNear = new bool[G * G]; res.centres = new Vector3[G * G]; res.grid = new[] { minX, minZ, cw, cd };
            for (int i = 0; i < G * G; i++)
            {
                // near (modelled) detail is NOT kept: at ~1 GB for a 5x5 street area it was the kit's memory cost. It is rebuilt from
                // the compressed tile for the few chunks near the camera (RequestNear).
                res.farParts[i] = BwGpuPack.Pack(fp[i], -detailDrop); res.hasNear[i] = np[i] != null;
                float cy = np[i] != null && np[i].V.Count > 0 ? np[i].V[0].y - detailDrop : res.farParts[i] != null ? res.farParts[i].MinY : 0f;
                res.centres[i] = new Vector3(minX + cw * (i % G + 0.5f), cy, minZ + cd * (i / G + 0.5f));
            }
            // the big CPU-side lists are not needed after packing (trees stay)
            m.V.Clear(); m.C.Clear(); for (int s = 0; s < BwMeshData.SubCount; s++) m.T[s].Clear(); m.Near = null; m.Far = null;
        }

        static readonly VertexAttributeDescriptor[] Layout = {
            new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.SNorm8, 4),
            new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4) };
        const MeshUpdateFlags Quiet = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontNotifyMeshUsers | MeshUpdateFlags.DontResetBoneBounds;

        // Main thread: copy prepared buffers into a GPU-only mesh (no CPU copy kept: MarkNoLongerReadable).
        Mesh Upload(BwPacked p, string name, out Material[] mats)
        {
            var mesh = new Mesh { name = name, indexFormat = p.Wide ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertexBufferParams(p.VCount, Layout);
            mesh.SetVertexBufferData(p.V, 0, 0, p.VCount, 0, Quiet);
            mesh.SetIndexBufferParams(p.ICount, p.Wide ? IndexFormat.UInt32 : IndexFormat.UInt16);
            if (p.Wide) mesh.SetIndexBufferData(p.I32, 0, 0, p.ICount, Quiet); else mesh.SetIndexBufferData(p.I16, 0, 0, p.ICount, Quiet);
            var bounds = new Bounds(new Vector3((p.MinX + p.MaxX) / 2, (p.MinY + p.MaxY) / 2, (p.MinZ + p.MaxZ) / 2), new Vector3(p.MaxX - p.MinX, p.MaxY - p.MinY, p.MaxZ - p.MinZ));
            int n = p.SubStart.Length; mesh.subMeshCount = n; var all = new[] { groundMat, wallMat, roofMat, roadMat, waterMat, massMat }; mats = new Material[n];
            for (int i = 0; i < n; i++) { mesh.SetSubMesh(i, new SubMeshDescriptor(p.SubStart[i], p.SubCount[i]) { bounds = bounds, firstVertex = 0, vertexCount = p.VCount }, Quiet); mats[i] = all[p.SubSlot[i]]; }
            mesh.bounds = bounds;
            mesh.UploadMeshData(true);
            return mesh;
        }

        GameObject Commit(Built b, Entry e)
        {
            Material[] mats; var mesh = Upload(b.shell, "bw_" + b.z + "_" + b.x + "_" + b.y, out mats);
            var go = new GameObject(mesh.name) { layer = gameObject.layer }; go.transform.SetParent(transform, false);   // M1 fix: tiles take the streamer's layer (host cameras cull by layer)
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterials = mats;
            mr.shadowCastingMode = b.z == 16 && streetShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            e.gpuBytes = b.shell.Bytes; GpuMeshBytes += e.gpuBytes;
            b.shell = null;
            return go;
        }

        void Forget(Entry e) { GpuMeshBytes -= e.gpuBytes; PackedDetailBytes -= e.packBytes; e.gpuBytes = 0; e.packBytes = 0; e.detail = null; }

        static void DestroyMeshes(GameObject go)
        {
            var mf = go.GetComponent<MeshFilter>(); if (mf != null && mf.sharedMesh != null) Destroy(mf.sharedMesh);
            foreach (Transform ch in go.transform) { var cf = ch.GetComponent<MeshFilter>(); if (cf != null && cf.sharedMesh != null) Destroy(cf.sharedMesh); }
        }
        static void DestroyGo(GameObject go) { var mf = go.GetComponent<MeshFilter>(); if (mf != null && mf.sharedMesh != null) Destroy(mf.sharedMesh); Destroy(go); }

        // ---------------- kit detail chunks ----------------
        // Far (flat window/door quads) chunks upload over the next frames; near (modelled) chunks stay packed in RAM and only get a
        // GPU mesh while the camera is within detailRadius (see Update). Rooflines and porches live in the shell, so nothing pops.
        List<Chunk> CommitDetail(Built b, Entry e)
        {
            var chunks = new List<Chunk>(); var parent = e.go; int gen = generation;
            e.raw = b.raw; e.frame = b.frame; e.grid = b.grid; e.skip = skipBuildingTierAtOrAbove;
            if (e.raw != null) { e.packBytes = e.raw.Length; PackedDetailBytes += e.packBytes; }
            for (int i = 0; i < b.centres.Length; i++)
            {
                var fp = b.farParts[i]; if (!b.hasNear[i] && fp == null) continue;
                var ch = new Chunk { centre = b.centres[i], index = i, hasNear = b.hasNear[i] }; chunks.Add(ch);
                if (fp != null)
                {
                    var cap = fp; var owner = e;
                    uploads.Enqueue(() =>
                    {
                        if (gen != generation || owner.go == null || owner.detail == null) return;   // unloaded or re-anchored meanwhile
                        long by; ch.far = MakeGo(owner.go, cap, "far", false, out by); owner.gpuBytes += by; GpuMeshBytes += by;
                        if (ch.near != null && ch.near.activeSelf) ch.far.SetActive(false);
                    });
                }
            }
            return chunks;
        }
        // Rebuild one street tile's kit detail on a worker (same frame and grid it was first built in) and pack only the chunks
        // the camera is about to reach. One tile at a time, so it never competes with loading.
        void RequestNear(Entry e, Vector3 cam)
        {
            var idx = new List<int>(); float pre = detailRadius + detailKeep * 0.5f;
            foreach (var ch in e.detail)
            {
                if (!ch.hasNear || ch.near != null) continue;
                float dx = ch.centre.x - cam.x, dz = ch.centre.z - cam.z, dy = cam.y - ch.centre.y;
                if (dx * dx + dz * dz + dy * dy < pre * pre) idx.Add(ch.index);
            }
            if (idx.Count == 0) return;
            e.nearBusy = true; nearInflight++; var raw = e.raw; var fr = e.frame; var grid = e.grid; int skip = e.skip, gen = generation; float dd = levelDrop[0]; var ia = idx.ToArray();
            Task.Run(() =>
            {
                var res = new NearBuilt { e = e, gen = gen, idx = ia };
                try
                {
                    var t = BwTile.Decode(raw); if (skip > 0 && t.Buildings != null) t.Buildings.RemoveAll(bb => bb.Tier >= skip);
                    var m = BwMeshKit.Build(t, fr); var parts = BwGpuPack.Split(m.Near, grid[0], grid[1], grid[2], grid[3], 4);
                    res.packs = new BwPacked[ia.Length]; for (int q = 0; q < ia.Length; q++) res.packs[q] = BwGpuPack.Pack(parts[ia[q]], -dd);
                }
                catch (Exception ex) { Debug.LogWarning("[BwWorld] near detail: " + ex.Message); }
                nearDone.Enqueue(res); Interlocked.Decrement(ref nearInflight);
            });
        }

        GameObject MakeGo(GameObject parent, BwPacked p, string name, bool shadows, out long bytes)
        {
            Material[] mats; var mesh = Upload(p, name, out mats); bytes = p.Bytes;
            var go = new GameObject(name) { layer = gameObject.layer }; go.transform.SetParent(parent.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh; var mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterials = mats;
            mr.shadowCastingMode = shadows && streetShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
            return go;
        }

        // ---------------- kit trees: 3 colours x 3 LODs, instanced, re-bucketed a few times a second ----------------
        Mesh[,] kitTrees; float nextTreeSort; readonly List<Matrix4x4>[,] treeLists = new List<Matrix4x4>[5, 3];
        static readonly string[,] TreeNames = { { "tree_green", "tree_mid_green", "tree_far_green" }, { "tree_red", "tree_mid_red", "tree_far_red" }, { "tree_gold", "tree_mid_gold", "tree_far_gold" }, { "tree_green2", "tree_mid_green", "tree_far_green" }, { "tree_far_green", "tree_far_green", "tree_far_green" } };   // kind 4 = shrub (always the light mesh, sunk into the lawn)
        static readonly Color32 Bark = new Color32(124, 98, 78, 255);   // warm grey-brown: the kit's darker bark read as pure black in shade
        void BuildKitTrees()
        {
            var meshes = new Mesh[5, 3];
            for (int k = 0; k < 5; k++)
                for (int l = 0; l < 3; l++)
                {
                    var p = BwKit.Get(TreeNames[k, l]); if (p == null) return;
                    var v = new List<Vector3>(); var c = new List<Color32>(); var t = new List<int>(p.T);
                    for (int i = 0; i < p.S.Length; i++) { v.Add(new Vector3(p.P[3 * i], p.P[3 * i + 2], p.P[3 * i + 1])); c.Add(p.S[i] == BwKit.Bark ? Shade32(Bark, 0.82f + 0.05f * p.P[3 * i + 2]) : new Color32(p.C[3 * i], p.C[3 * i + 1], p.C[3 * i + 2], 255)); }   // Blender z-up -> Unity y-up
                    var m = new Mesh { name = TreeNames[k, l] }; m.SetVertices(v); m.SetColors(c); m.SetTriangles(t, 0); m.RecalculateNormals(); m.RecalculateBounds(); meshes[k, l] = m;
                }
            kitTrees = meshes;
            for (int k = 0; k < 5; k++) for (int l = 0; l < 3; l++) treeLists[k, l] = new List<Matrix4x4>();
        }
        static Color32 Shade32(Color32 c, float k) { k = Math.Min(k, 1.15f); return new Color32((byte)Math.Min(255, c.r * k), (byte)Math.Min(255, c.g * k), (byte)Math.Min(255, c.b * k), 255);
        }
        void DrawKitTrees(Vector3 cam, float now)
        {
            if (now >= nextTreeSort)
            {
                nextTreeSort = now + 0.25f; var l2w = transform.localToWorldMatrix;
                for (int k = 0; k < 5; k++) for (int l = 0; l < 3; l++) treeLists[k, l].Clear();
                float n2 = treeNear * treeNear, m2 = treeMid * treeMid;
                foreach (var e in live.Values)
                {
                    if (e.z != 16 || e.go == null || e.treePos == null) continue;
                    for (int i = 0; i < e.treePos.Count; i++)
                    {
                        var p = e.treePos[i]; float dx = p.x - cam.x, dz = p.z - cam.z, dy = p.y - cam.y, d2 = dx * dx + dz * dz + dy * dy;
                        int band = d2 < n2 ? 0 : d2 < m2 ? 1 : 2; int kind = e.treeKind != null && i < e.treeKind.Count ? e.treeKind[i] : 0; if (kind == 0 && (i & 1) == 1) kind = 3;
                        float s = e.treeScale[i]; if (kind == 4 && band == 2 && d2 > m2 * 0.5f) continue;   // shrubs vanish where they'd be sub-pixel
                        treeLists[kind, band].Add(l2w * Matrix4x4.TRS(new Vector3(p.x, kind == 4 ? p.y - 0.75f * s / 0.3f : p.y, p.z), Quaternion.Euler(0, i * 137.5f % 360, 0), new Vector3(s, s, s)));
                    }
                }
            }
            var buf = new Matrix4x4[1023];
            for (int k = 0; k < 5; k++)
                for (int l = 0; l < 3; l++)
                {
                    var list = treeLists[k, l];
                    for (int i = 0; i < list.Count; i += 1023)
                    {
                        int n = Math.Min(1023, list.Count - i); list.CopyTo(i, buf, 0, n);
                        Graphics.DrawMeshInstanced(kitTrees[k, l], 0, treeMat, buf, n, null, l == 0 && streetShadows ? ShadowCastingMode.On : ShadowCastingMode.Off, true, gameObject.layer);
                    }
                }
        }

        // ---------------- location API (for the native bridge: GPS, event and quest placement) ----------------

        /// World position of a lon/lat on the ground (finest loaded level), plus `above` metres. False if no ground is loaded there yet
        /// (the y is then the frame's origin height; ask again once tiles arrive).
        public bool LonLatToWorld(double lon, double lat, float above, out Vector3 pos)
        {
            double e, n; world.ToEN(lon, lat, out e, out n); float g; bool ok = TryGroundY(lon, lat, out g);
            pos = transform.TransformPoint(new Vector3((float)e, (ok ? g : 0f) + above, (float)n)); return ok;   // Unity world space
        }

        /// Height datum of the current frame (local y = absolute metres - FrameH0).
        public double FrameH0 { get { return world.H0; } }
        /// Streamer-local east/north metres <-> lon/lat in the current (possibly re-anchored) frame.
        public void LonLatToLocalEN(double lon, double lat, out double e, out double n) { world.ToEN(lon, lat, out e, out n); }
        public void LocalENToLonLat(double e, double n, out double lon, out double lat) { world.ToLonLat(e, n, out lon, out lat); }

        /// Unity world position -> lon/lat.
        public void WorldToLonLat(Vector3 p, out double lon, out double lat) { p = transform.InverseTransformPoint(p); world.ToLonLat(p.x, p.z, out lon, out lat); }

        /// Ground height (streamer-local y) under a lon/lat from the finest loaded level (z16 street ground first, then z12, z8, z5).
        public bool TryGroundY(double lon, double lat, out float y)
        {
            for (int li = 0; li < Zooms.Length; li++)
            {
                int z = Zooms[li]; double fx, fy; BwTile.LonLatToTile(lon, lat, z, out fx, out fy);
                Entry e; if (!live.TryGetValue(Key(z, (int)fx, (int)fy), out e) || e.ground == null || e.ground.Height == null) continue;
                var t = e.ground; var tf = BwFrame.At(t.Lon0, t.Lat0, 0); double le, ln; tf.ToEN(lon, lat, out le, out ln);
                y = t.GroundAt((float)le, (float)ln) - (float)world.H0 - levelDrop[Math.Min(li, levelDrop.Length - 1)];
                return true;
            }
            y = 0; return false;
        }

        /// Move the target to a lon/lat anywhere in the country (first GPS fix, search result, "take me to"). The world frame is
        /// re-anchored there, so precision stays at centimetres; loaded tiles that are now far away unload on the next frame.
        /// The target keeps its height above the old ground; use LonLatToWorld once ground loads to settle it.
        public void JumpTo(double lon, double lat)
        {
            if (target == null) return;
            Reanchor(new[] { lon, lat });
            TargetLocal = new Vector3(0, TargetLocal.y, 0);
        }

        // Re-anchor the world frame on the target (or on `at`). The frame is linear in lon/lat, so old -> new is exact:
        // new = S * old + T with S = (EMn/EMo, 1, NMn/NMo). Tiles get that scale and offset on their transforms (no rebuild),
        // trees are re-placed, and listeners move everything else.
        void Reanchor(double[] at)
        {
            double lon, lat;
            if (at != null) { lon = at[0]; lat = at[1]; } else { var tl = TargetLocal; world.ToLonLat(tl.x, tl.z, out lon, out lat); }
            var nw = BwFrame.At(lon, lat, world.H0); var ow = world;
            float sx = (float)(nw.EM / ow.EM), sz = (float)(nw.NM / ow.NM);
            float tx = (float)((ow.Lon0 - nw.Lon0) * nw.EM), tz = (float)((ow.Lat0 - nw.Lat0) * nw.NM);
            Func<Vector3, Vector3> map = v => new Vector3(v.x * sx + tx, v.y, v.z * sz + tz);
            world = nw;
            foreach (var e in live.Values)
            {
                if (e.go != null) { var tr = e.go.transform; tr.localPosition = map(tr.localPosition); var ls = tr.localScale; tr.localScale = new Vector3(ls.x * sx, ls.y, ls.z * sz); }
                if (e.detail != null) foreach (var ch in e.detail) ch.centre = map(ch.centre);
                if (e.treePos != null)
                {
                    for (int i = 0; i < e.treePos.Count; i++) { var q = map(new Vector3(e.treePos[i].x, e.treePos[i].y, e.treePos[i].z)); e.treePos[i] = new V3(q.x, q.y, q.z); }
                    if (kitTrees == null) e.trees = TreeBatches(e.treePos, e.treeScale);
                }
            }
            TargetLocal = map(TargetLocal);
            // tiles still building use the old frame: forget them so they rebuild in the new one (results are dropped by generation)
            generation++;
            var stale = new List<long>(); foreach (var kv in live) if (kv.Value.pending) stale.Add(kv.Key);
            foreach (var k in stale) live.Remove(k);
            if (OriginShifted != null) OriginShifted(map);
        }

        Matrix4x4[][] TreeBatches(List<V3> pos, List<float> scale)
        {
            int n = pos.Count; if (n == 0) return null;
            var batches = new List<Matrix4x4[]>(); var l2w = transform.localToWorldMatrix;   // M1 fix: instanced matrices are world space
            for (int i = 0; i < n; i += 1023)
            {
                int k = Math.Min(1023, n - i); var a = new Matrix4x4[k];
                for (int j = 0; j < k; j++)
                {
                    var p = pos[i + j]; float s = scale[i + j];
                    a[j] = l2w * Matrix4x4.TRS(new Vector3(p.x, p.y, p.z), Quaternion.Euler(0, (i + j) * 47 % 360, 0), new Vector3(s, s, s));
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

        // Swap the style rules at runtime (editor tweak, remote config). Loaded tiles are dropped and rebuild with the new look; no download
        // beyond what the cache already holds.
        public void ApplyStyles(string json)
        {
            BwStyleSet.Current = string.IsNullOrEmpty(json) ? null : BwStyleSet.Parse(json);
            foreach (var e in live.Values) if (e.go != null) { DestroyMeshes(e.go); Destroy(e.go); }
            live.Clear(); generation++;
        }

        void OnDestroy()
        {
            cts.Cancel();
            foreach (var e in live.Values) if (e.go != null) { DestroyMeshes(e.go); Destroy(e.go); }
            live.Clear();
            if (pack != null) pack.Dispose();
        }
    }
}
