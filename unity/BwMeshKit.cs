// Builds generic meshes for BWT1 / BWO1 tiles. Pure C# (no UnityEngine) so it runs on worker threads and in tests.
// Coordinates out: x = East, y = Up, z = North, metres, relative to the world frame (BwFrame) passed in.
using System;
using System.Collections.Generic;

namespace BluWorld.World
{
    public struct V3 { public float x, y, z; public V3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; } }
    public struct C4 { public byte r, g, b, a; public C4(byte r, byte g, byte b, byte a = 255) { this.r = r; this.g = g; this.b = b; this.a = a; } }

    // One mesh, vertex-coloured, several submeshes (0 ground, 1 walls, 2 roofs, 3 roads, 4 water).
    public sealed class BwMeshData
    {
        public const int Ground = 0, Walls = 1, Roofs = 2, Roads = 3, Water = 4, Mass = 5, SubCount = 6;   // Mass = z12 overview building masses (hidden under loaded street tiles)
        public readonly List<V3> V = new List<V3>();
        public readonly List<C4> C = new List<C4>();
        public readonly List<int>[] T = new List<int>[SubCount];
        public readonly List<V3> TreePos = new List<V3>();
        public readonly List<float> TreeScale = new List<float>();
        public readonly List<byte> TreeKind = new List<byte>();   // 0 green, 1 red, 2 gold (kit trees); parallel to TreePos
        // Street tiles with kit houses: Near = LOD0 detail (window depth, trim, columns), Far = flat window/door quads.
        // The shell (this mesh) keeps every roofline and silhouette, so swapping Near/Far by distance never pops a roof.
        public BwMeshData Near, Far;
        public BwMeshData() { for (int i = 0; i < SubCount; i++) T[i] = new List<int>(); }
        public int Add(V3 p, C4 c) { V.Add(p); C.Add(c); return V.Count - 1; }
        public void Tri(int sub, int a, int b, int c) { T[sub].Add(a); T[sub].Add(b); T[sub].Add(c); }
        /// One-sided quad a-b-c-d whose visible side faces (dx, dy, dz) (Unity frame). Never emit both windings on shared vertices:
        /// the normals average to zero and the face renders black on device (the black front paths, porch decks and steps).
        public void QuadToward(int sub, int a, int b, int c, int d, float dx, float dy, float dz)
        {
            var A = V[a]; var B = V[b]; var C = V[c];
            float ux = B.x - A.x, uy = B.y - A.y, uz = B.z - A.z, vx = C.x - A.x, vy = C.y - A.y, vz = C.z - A.z;
            float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;   // Unity's front-face normal for (a, b, c)
            if (nx * dx + ny * dy + nz * dz >= 0) { Tri(sub, a, b, c); Tri(sub, a, c, d); } else { Tri(sub, a, c, b); Tri(sub, a, d, c); }
        }
        public int TriangleCount { get { int n = 0; foreach (var l in T) n += l.Count; return n / 3; } }
    }

    public static class BwMeshKit
    {
        // Land-cover palette (index = BWT1 land-cover class). Tuned to the Madison look: rich park greens, warm paving.
        public static readonly C4[] LandColors = {
            new C4(196,190,160), new C4(54,104,170), new C4(58,98,52), new C4(118,128,74), new C4(132,166,82), new C4(188,176,108),
            new C4(88,128,100), new C4(176,162,132), new C4(158,152,142), new C4(124,160,78), new C4(104,156,70), new C4(150,146,140),
            new C4(222,204,150), new C4(110,170,80), new C4(126,170,86), new C4(170,154,112) };
        // Kit look (house kit loaded): residential ground reads as mown lawn, parks a deeper green, paving warm grey.
        public static readonly C4[] KitLand = {
            new C4(112,148,70), new C4(54,104,170), new C4(62,104,54), new C4(108,138,72), new C4(122,160,76), new C4(178,168,110),
            new C4(88,128,100), new C4(170,158,130), new C4(150,146,138), new C4(116,156,72), new C4(102,152,68), new C4(160,154,146),
            new C4(222,204,150), new C4(110,166,78), new C4(120,164,80), new C4(166,152,112) };
        static readonly C4[] Brick = { new C4(158,82,62), new C4(142,72,56), new C4(176,104,78), new C4(128,66,52) };
        static readonly C4[] Stone = { new C4(206,186,150), new C4(190,172,140), new C4(214,200,172), new C4(176,164,146) };
        static readonly C4[] Siding = { new C4(232,226,214), new C4(196,206,214), new C4(214,200,170), new C4(176,190,170), new C4(222,214,196), new C4(160,170,184) };
        static readonly C4[] Industrial = { new C4(176,178,176), new C4(160,164,168), new C4(196,192,182) };
        static readonly C4[] RoofDark = { new C4(84,80,78), new C4(102,86,78), new C4(74,78,86), new C4(118,104,92) };
        static readonly C4[] RoofFlat = { new C4(150,148,144), new C4(132,130,128), new C4(170,166,158) };

        // Per-tile transform into the world frame: the tile's own frame is linear in lon/lat, so world = offset + scale * local.
        public struct Xf { public double OffE, OffN; public double SE, SN; public float H0;
            public V3 P(float e, float n, float h) { return new V3((float)(OffE + SE * e), (float)(h - H0), (float)(OffN + SN * n)); } }

        public static Xf TileXf(BwTile t, BwFrame world)
        {
            var tf = BwFrame.At(t.Lon0, t.Lat0, 0);
            double e, n; world.ToEN(t.Lon0, t.Lat0, out e, out n);
            return new Xf { OffE = e, OffN = n, SE = world.EM / tf.EM, SN = world.NM / tf.NM, H0 = (float)world.H0 };
        }

        public static BwMeshData Build(BwTile t, BwFrame world, bool buildings = true)
        {
            var m = new BwMeshData(); var x = TileXf(t, world);
            if (t.Magic == "BWO1") { BuildOverview(t, x, m); return m; }
            Terrain(t, x, m, 1);
            foreach (var w in t.Water) WaterPoly(t, x, m, w);
            foreach (var wl in t.WaterLines) Ribbon(t, x, m, wl.Pts, Math.Max(wl.Width, 2f), 0.05f, new C4(54, 104, 170), BwMeshData.Water, false);
            bool kit = BwKit.Loaded && buildings;
            if (kit) { m.Near = new BwMeshData(); m.Far = new BwMeshData(); BwStreetKit.Roads(t, x, m); }
            else
            {
                var order = new List<BwRoad>(t.Roads); order.Sort((a, b) => b.Code.CompareTo(a.Code));   // paths first, motorways on top
                foreach (var r in order)
                {
                    float lift = 0.06f + (r.Code <= 5 ? 0.03f : 0f);
                    C4 c = r.Code <= 9 ? new C4(92, 96, 104) : r.Code == 20 ? new C4(110, 96, 86) : new C4(204, 196, 182);
                    Ribbon(t, x, m, r.Pts, r.Width, lift, c, BwMeshData.Roads, r.Bridge);
                }
            }
            if (buildings) foreach (var b in t.Buildings) Building(t, x, m, b);
            foreach (var tr in t.Trees)
            {
                float s = 0.75f + tr.Size / 255f * 0.6f;
                if (kit && !BwStreetKit.TreeClear(t, tr.E, tr.N, s)) continue;   // no canopies through roofs
                m.TreePos.Add(x.P(tr.E, tr.N, t.GroundAt(tr.E, tr.N))); m.TreeScale.Add(s);
                uint hh = (uint)(tr.E * 73.0f) * 2654435761u ^ (uint)(tr.N * 37.0f) * 40503u; uint k = (hh >> 12) % 10;
                m.TreeKind.Add((byte)(k < 2 ? 1 : k < 4 ? 2 : 0));   // woods and yards: mostly green, some red and gold
            }
            if (kit) BwStreetKit.StreetTrees(t, x, m);
            return m;
        }

        // ---------------- terrain ----------------
        // Gentle lawn mottling (brighter/darker and a little warmer in patches, ~60-150 m), continuous across tiles because it
        // runs on tile-index metres. Keeps big lawns from reading as one flat lime sheet from above.
        static C4 LawnVary(C4 c, float X, float Y)
        {
            float f1 = 0.5f * (float)Math.Sin(0.041f * X + 1.3f * Math.Sin(0.027f * Y)) + 0.5f * (float)Math.Sin(0.035f * Y + 1.1f * Math.Sin(0.033f * X));
            float f2 = (float)Math.Sin(0.071f * X + 0.6f) * (float)Math.Sin(0.063f * Y + 1.9f);
            float k = 1f + 0.08f * f1; float warm = Math.Max(0, f2) * 12f;
            return new C4((byte)Math.Min(255, c.r * k + warm), (byte)Math.Min(255, c.g * k + warm * 0.3f), (byte)Math.Min(255, c.b * k * (1f - 0.04f * Math.Max(0, f2))));
        }
        static void Terrain(BwTile t, Xf x, BwMeshData m, int stride)
        {
            int start = m.V.Count; int N = t.HmN; int n = (N - 1) / stride + 1;   // stride 2 on a 129 grid -> 65x65
            for (int r = 0; r < n; r++)
                for (int c = 0; c < n; c++)
                {
                    float e = (c / (float)(n - 1) - 0.5f) * t.WidthM, nn = (0.5f - r / (float)(n - 1)) * t.HeightM;
                    byte lc = Math.Min(t.LandCoverAt(e, nn), (byte)(LandColors.Length - 1));
                    var col = (BwKit.Loaded ? KitLand : LandColors)[lc];
                    if (BwKit.Loaded && (lc == 0 || lc == 4 || lc == 8 || lc == 9 || lc == 10)) col = LawnVary(col, t.X * t.WidthM + e, -t.Y * t.HeightM + nn);
                    m.Add(x.P(e, nn, t.Height[r * stride * N + c * stride]), col);
                }
            for (int r = 0; r < n - 1; r++)
                for (int c = 0; c < n - 1; c++)
                {
                    int a = start + r * n + c, b = a + 1, d = a + n, f = d + 1;
                    m.Tri(BwMeshData.Ground, a, b, d); m.Tri(BwMeshData.Ground, b, f, d);   // clockwise seen from above (Unity front face)
                }
            // 2 m skirts on all four edges hide hairline cracks against neighbours at a different LOD.
            for (int side = 0; side < 4; side++)
                for (int i = 0; i < n - 1; i++)
                {
                    int i0, i1;
                    switch (side) { case 0: i0 = i; i1 = i + 1; break; case 1: i0 = i * n + n - 1; i1 = (i + 1) * n + n - 1; break;
                        case 2: i0 = (n - 1) * n + i + 1; i1 = (n - 1) * n + i; break; default: i0 = (i + 1) * n; i1 = i * n; break; }
                    var p0 = m.V[start + i0]; var p1 = m.V[start + i1];
                    int a = start + i0, b = start + i1;
                    int c = m.Add(new V3(p0.x, p0.y - 2f, p0.z), m.C[a]), d = m.Add(new V3(p1.x, p1.y - 2f, p1.z), m.C[b]);
                    m.Tri(BwMeshData.Ground, a, c, b); m.Tri(BwMeshData.Ground, b, c, d);
                }
        }

        // ---------------- water ----------------
        static void WaterPoly(BwTile t, Xf x, BwMeshData m, BwWater w)
        {
            if (w.Rings.Count == 0) return;
            float h = float.MaxValue; var o = w.Rings[0];
            for (int i = 0; i < o.Length; i += 2) h = Math.Min(h, t.GroundAt(o[i], o[i + 1]));
            h += w.Kind == 2 ? 0.3f : 0.08f;
            Flat(m, x, w.Rings, h, w.Kind == 2 ? new C4(96, 196, 226) : new C4(54, 104, 170), BwMeshData.Water);
        }

        static void Flat(BwMeshData m, Xf x, List<float[]> rings, float h, C4 col, int sub)
        {
            var flat = new List<float>(); var holes = new List<int>();
            for (int k = 0; k < rings.Count; k++) { if (k > 0) holes.Add(flat.Count / 2); flat.AddRange(rings[k]); }
            var tri = Earcut.Triangulate(flat.ToArray(), holes.ToArray());
            int start = m.V.Count;
            for (int i = 0; i < flat.Count; i += 2) m.Add(x.P(flat[i], flat[i + 1], h), col);
            // earcut output winding follows the input; force clockwise-from-above (Unity front face up)
            for (int i = 0; i < tri.Count; i += 3)
            {
                int a = tri[i], b = tri[i + 1], c = tri[i + 2];
                float cross = (flat[2 * b] - flat[2 * a]) * (flat[2 * c + 1] - flat[2 * a + 1]) - (flat[2 * b + 1] - flat[2 * a + 1]) * (flat[2 * c] - flat[2 * a]);
                if (cross > 0) m.Tri(sub, start + a, start + c, start + b); else m.Tri(sub, start + a, start + b, start + c);
            }
        }

        // ---------------- roads and rivers ----------------
        public static void RibbonPublic(BwTile t, Xf x, BwMeshData m, float[] p, float width, float lift, C4 col, int sub, bool bridge) { Ribbon(t, x, m, p, width, lift, col, sub, bridge); }
        static void Ribbon(BwTile t, Xf x, BwMeshData m, float[] p, float width, float lift, C4 col, int sub, bool bridge, float step = 8f)
        {
            int n = p.Length / 2; if (n < 2) return;
            // resample every `step` m (8 m on street tiles) so the ribbon drapes over the terrain
            var pts = new List<float>();
            for (int i = 0; i < n - 1; i++)
            {
                float ax = p[2 * i], ay = p[2 * i + 1], bx = p[2 * i + 2], by = p[2 * i + 3];
                float L = (float)Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay)); int k = Math.Max(1, (int)(L / step));
                for (int j = 0; j < k; j++) { pts.Add(ax + (bx - ax) * j / k); pts.Add(ay + (by - ay) * j / k); }
            }
            pts.Add(p[2 * n - 2]); pts.Add(p[2 * n - 1]);
            int cnt = pts.Count / 2; float hw = width / 2;
            float h0 = t.GroundAt(pts[0], pts[1]), h1 = t.GroundAt(pts[2 * cnt - 2], pts[2 * cnt - 1]);
            int prevL = -1, prevR = -1;
            for (int i = 0; i < cnt; i++)
            {
                int ia = Math.Max(0, i - 1), ib = Math.Min(cnt - 1, i + 1);
                float dx = pts[2 * ib] - pts[2 * ia], dy = pts[2 * ib + 1] - pts[2 * ia + 1]; float L = (float)Math.Sqrt(dx * dx + dy * dy);
                if (L < 1e-4f) continue;
                float nx = -dy / L * hw, ny = dx / L * hw; float e = pts[2 * i], nn = pts[2 * i + 1];
                float h = bridge ? h0 + (h1 - h0) * i / (cnt - 1f) + 0.4f : t.GroundAt(e, nn);
                int l = m.Add(x.P(e + nx, nn + ny, (bridge ? h : t.GroundAt(e + nx, nn + ny)) + lift), col);
                int r = m.Add(x.P(e - nx, nn - ny, (bridge ? h : t.GroundAt(e - nx, nn - ny)) + lift), col);
                if (prevL >= 0) { m.Tri(sub, prevL, l, prevR); m.Tri(sub, prevR, l, r); }
                prevL = l; prevR = r;
            }
        }

        // ---------------- buildings ----------------
        static C4 Pick(C4[] pal, uint seed) { return pal[seed % (uint)pal.Length]; }
        static C4 WallColor(BwBuilding b)
        {
            switch (b.Kind)
            {
                case 1: case 6: case 7: return Pick(Siding, b.Seed);
                case 5: case 8: case 19: return Pick(Industrial, b.Seed);
                case 10: case 11: case 12: case 13: case 17: return (b.Seed & 4) != 0 ? Pick(Stone, b.Seed >> 3) : Pick(Brick, b.Seed >> 3);
                case 2: case 4: case 9: case 15: return (b.Seed & 1) != 0 ? Pick(Brick, b.Seed >> 1) : Pick(Stone, b.Seed >> 1);
                default: return (b.Seed & 2) != 0 ? Pick(Brick, b.Seed >> 2) : Pick(Siding, b.Seed >> 2);
            }
        }
        static C4 Shade(C4 c, float k) { return new C4((byte)Math.Min(255, c.r * k), (byte)Math.Min(255, c.g * k), (byte)Math.Min(255, c.b * k)); }

        static bool hippedProbe;
        public static void Building(BwTile t, Xf x, BwMeshData m, BwBuilding b)
        {
            if (b.Rings.Count == 0 || b.Rings[0].Length < 6) return;
            float area = Math.Abs(Area(b.Rings[0]));
            // style rules (styles/building-styles.json, restyling without rebuilds) win; then the kit dresses houses and blocks
            var set = BwStyleSet.Current;
            if (set != null)
            {
                var st = set.Resolve(b, area, t.Lon0, t.Lat0);
                if (st != null) { StyledBuilding(t, x, m, b, st); return; }
            }
            if (m.Near != null && BwHouseKit.Applies(b, area)) { BwHouseKit.House(t, x, m, b, area); return; }
            if (m.Near != null && BwHouseKit.BlockApplies(b, area) && !(b.Rings.Count == 1 && WantsPitch(b, area, out hippedProbe))) { BwHouseKit.Block(t, x, m, b, area); return; }
            float g = t.HMin + b.Base; float top = g + Math.Max(b.Height, 2.5f); float bottom = g + b.MinHeight - (b.MinHeight > 0 ? 0 : 0.5f);
            var wall = WallColor(b);
            List<float[]> rects = null; bool hipped = false; float roofH = 0;
            if (b.Rings.Count == 1 && WantsPitch(b, area, out hipped)) rects = RoofRects(b.Rings[0], area);
            if (rects != null)
            {   // main roof sets the eave; smaller wings get lower ridges (cross gables)
                float hsMain = 0; foreach (var q in rects) hsMain = Math.Max(hsMain, q[5]);
                float pitch = b.Kind == 12 ? 1.3f : (b.Kind == 6 || b.Kind == 7) ? 0.55f : 0.62f + 0.18f * ((b.Seed >> 9) % 3) / 2f;   // rise per half-span
                roofH = Math.Min(hsMain * pitch, Math.Max(b.Height, 2.5f) * 0.45f);
                if (roofH < 0.8f) rects = null;
            }
            float eave = top - roofH; int wins = 0;
            for (int k = 0; k < b.Rings.Count; k++)
            {
                var r = b.Rings[k]; int n = r.Length / 2; bool ccw = Area(r) > 0; bool outer = k == 0;
                bool flip = outer ? ccw : !ccw;   // outward-facing walls
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n; float ax = r[2 * i], ay = r[2 * i + 1], bx = r[2 * j], by = r[2 * j + 1];
                    float dx = bx - ax, dy = by - ay; float len = (float)Math.Sqrt(dx * dx + dy * dy); if (len < 0.05f) continue;
                    float light = 0.82f + 0.18f * (flip ? -dy : dy) / len;   // cheap baked sun from the south-west
                    var c = Shade(wall, light);
                    int v0 = m.Add(x.P(ax, ay, bottom), c), v1 = m.Add(x.P(bx, by, bottom), c), v2 = m.Add(x.P(bx, by, eave), c), v3 = m.Add(x.P(ax, ay, eave), c);
                    if (flip) { m.Tri(BwMeshData.Walls, v0, v2, v1); m.Tri(BwMeshData.Walls, v0, v3, v2); }
                    else { m.Tri(BwMeshData.Walls, v0, v1, v2); m.Tri(BwMeshData.Walls, v0, v2, v3); }
                    if (rects != null && outer && b.Kind != 6 && b.Kind != 7 && b.Kind != 8)
                        HouseWindows(m, x, b, ax, ay, dx / len, dy / len, len, flip, g, eave, ref wins);
                }
            }
            if (rects == null) { Flat(m, x, b.Rings, eave, Pick(RoofFlat, b.Seed >> 5), BwMeshData.Roofs); return; }
            var roofCol = Pick(RoofHouse, b.Seed >> 5);
            Flat(m, x, b.Rings, eave, Shade(roofCol, 0.7f), BwMeshData.Roofs);   // closes the top under the roof planes
            float hsMax = 0; foreach (var q in rects) hsMax = Math.Max(hsMax, q[5]);
            foreach (var q in rects)
            {
                float rh = roofH * q[5] / hsMax; if (rh < 0.5f) continue;
                PitchedRoof(m, x, q, eave, rh, roofCol, wall, hipped || q[4] < q[5] * 1.15f);
            }
        }

        /// <summary>Kit-house roof over an oriented box: ridge along (rx, ry), halfAlong/halfAcross, deep eaves and fascia.</summary>
        public static void HouseRoof(BwMeshData m, Xf x, float cx, float cy, float rx, float ry, float halfAlong, float halfAcross, float eave, float roofH, C4 roof, C4 wall, bool hipped, bool fascia)
        {
            PitchedRoof(m, x, new[] { cx, cy, rx, ry, halfAlong, halfAcross }, eave, roofH, roof, wall, hipped || halfAlong < halfAcross * 1.1f, fascia);
        }
        public static void FlatRing(BwMeshData m, Xf x, float[] ring, float h, C4 col, int sub) { Flat(m, x, new List<float[]> { ring }, h, col, sub); }
        public static void FlatRings(BwMeshData m, Xf x, List<float[]> rings, float h, C4 col, int sub) { Flat(m, x, rings, h, col, sub); }

        static readonly C4[] Glass = { new C4(46,54,66), new C4(58,64,74), new C4(40,48,58), new C4(66,72,80) };
        // Windows on pitched-roof buildings: one row per ~2.9 m storey, evenly spaced on walls long enough, as thin quads just
        // proud of the wall (2 tris each, at most 28 per building). Reads as a house from the street and from the bird's-eye camera.
        static void HouseWindows(BwMeshData m, Xf x, BwBuilding b, float ax, float ay, float ux, float uy, float len, bool flip, float g, float eave, ref int wins)
        {
            if (wins >= 28 || len < 2.6f) return;
            float nx = flip ? uy : -uy, ny = flip ? -ux : ux; const float off = 0.06f;   // outward normal
            int floors = Math.Max(1, Math.Min(4, (int)((eave - g - 0.4f) / 2.9f))); if (eave - g < 2.4f) return;
            int count = Math.Min(6, (int)((len - 0.8f) / 2.7f)); if (count < 1) count = len > 3.2f ? 1 : 0; if (count == 0) return;
            float w = 0.95f, step = len / count; var col = Glass[(b.Seed >> 17) % (uint)Glass.Length];
            for (int f = 0; f < floors && wins < 28; f++)
            {
                float z0 = g + 0.95f + f * 2.9f, z1 = Math.Min(z0 + 1.45f, eave - 0.25f); if (z1 - z0 < 0.6f) break;
                for (int i = 0; i < count && wins < 28; i++, wins++)
                {
                    float c = step * (i + 0.5f), s0 = c - w / 2, s1 = c + w / 2;
                    float e0 = ax + ux * s0 + nx * off, n0 = ay + uy * s0 + ny * off, e1 = ax + ux * s1 + nx * off, n1 = ay + uy * s1 + ny * off;
                    int a0 = m.Add(x.P(e0, n0, z0), col), a1 = m.Add(x.P(e1, n1, z0), col), a2 = m.Add(x.P(e1, n1, z1), col), a3 = m.Add(x.P(e0, n0, z1), col);
                    if (flip) { m.Tri(BwMeshData.Walls, a0, a2, a1); m.Tri(BwMeshData.Walls, a0, a3, a2); }
                    else { m.Tri(BwMeshData.Walls, a0, a1, a2); m.Tri(BwMeshData.Walls, a0, a2, a3); }
                }
            }
        }

        static readonly C4[] RoofHouse = { new C4(66,64,64), new C4(84,80,78), new C4(102,86,78), new C4(74,78,86), new C4(118,104,92), new C4(58,60,66),
                                           new C4(92,92,90), new C4(110,72,60), new C4(78,88,74), new C4(132,124,112) };

        // Which buildings get a pitched roof. Tiles store untagged roofs as flat (1), so 0 and 1 are both "unknown" here;
        // explicit pitched tags always win. Houses, garages, sheds, barns, churches and small generic or low apartment buildings
        // are inferred pitched (gabled or hipped by seed). Everything else stays flat.
        public static bool WantsPitch(BwBuilding b, float area, out bool hipped)
        {
            hipped = false;
            if (b.Roof == 2 || b.Roof == 5 || b.Roof == 7) return true;
            if (b.Roof == 3 || b.Roof == 4) { hipped = true; return true; }
            if (b.Roof > 1) return false;
            if (b.Tier >= 4) return false;   // hand-made landmarks keep their own roofs
            if (area < 8f || area > 900f) return false;
            float h = b.Height; bool ok;
            switch (b.Kind)
            {
                case 1: case 6: case 7: case 8: case 19: ok = h <= 14f; break;           // house, garage, shed, barn, farm
                case 12: ok = area <= 900f; break;                                         // church
                case 0: ok = h <= 12f && area <= 320f; break;                              // generic: most untagged houses
                case 3: ok = h <= 13f && area <= 520f; break;                              // low apartments, duplexes
                default: ok = false; break;
            }
            if (!ok) return false;
            hipped = b.Kind != 6 && b.Kind != 7 && b.Kind != 8 && b.Kind != 12 && (b.Seed >> 13) % 5 < 2;   // ~40% hipped
            return true;
        }

        // Splits a footprint into roof rectangles along its main axis (slabs between vertex rows, merged when aligned).
        // Each rect = {cx, cy, ux, uy (ridge axis), halfLong, halfShort}. Null when the rectangles don't cover the footprint well.
        public static List<float[]> RoofRects(float[] r, float area)
        {
            int n = r.Length / 2; if (n < 3 || n > 40) return null;
            int bi = 0; float bl = 0;
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; float dx = r[2 * j] - r[2 * i], dy = r[2 * j + 1] - r[2 * i + 1]; float l = dx * dx + dy * dy; if (l > bl) { bl = l; bi = i; } }
            int bj = (bi + 1) % n; float ux = r[2 * bj] - r[2 * bi], uy = r[2 * bj + 1] - r[2 * bi + 1]; float L = (float)Math.Sqrt(ux * ux + uy * uy); if (L < 1e-3f) return null; ux /= L; uy /= L;
            var U = new float[n]; var Vv = new float[n];
            for (int i = 0; i < n; i++) { U[i] = r[2 * i] * ux + r[2 * i + 1] * uy; Vv[i] = -r[2 * i] * uy + r[2 * i + 1] * ux; }
            var vs = new List<float>(Vv); vs.Sort(); var rows = new List<float>();
            foreach (var v in vs) if (rows.Count == 0 || v - rows[rows.Count - 1] > 0.9f) rows.Add(v); else rows[rows.Count - 1] = Math.Max(rows[rows.Count - 1], v);
            if (rows.Count < 2) return null;
            var slabs = new List<float[]>();   // u0, u1, v0, v1
            for (int s = 0; s + 1 < rows.Count; s++)
            {
                float v0 = rows[s], v1 = rows[s + 1], vm = (v0 + v1) / 2; var xs = new List<float>();
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n; float va = Vv[i], vb = Vv[j];
                    if ((va <= vm && vb > vm) || (vb <= vm && va > vm)) xs.Add(U[i] + (vm - va) / (vb - va) * (U[j] - U[i]));
                }
                xs.Sort();
                for (int k = 0; k + 1 < xs.Count; k += 2)
                {
                    float a0 = xs[k], a1 = xs[k + 1]; bool merged = false;
                    foreach (var q in slabs)
                        if (Math.Abs(q[3] - v0) < 0.05f && Math.Abs(q[0] - a0) < 1.2f && Math.Abs(q[1] - a1) < 1.2f) { q[3] = v1; q[0] = Math.Min(q[0], a0); q[1] = Math.Max(q[1], a1); merged = true; break; }
                    if (!merged) slabs.Add(new[] { a0, a1, v0, v1 });
                }
            }
            float cover = 0; var outR = new List<float[]>();
            foreach (var q in slabs)
            {
                float du = q[1] - q[0], dv = q[3] - q[2]; if (du < 1.5f || dv < 1.5f) continue; cover += du * dv;
                float cu = (q[0] + q[1]) / 2, cv = (q[2] + q[3]) / 2; float wx = cu * ux - cv * uy, wy = cu * uy + cv * ux;
                if (du >= dv) outR.Add(new[] { wx, wy, ux, uy, du / 2, dv / 2 }); else outR.Add(new[] { wx, wy, -uy, ux, dv / 2, du / 2 });
            }
            if (outR.Count == 0 || outR.Count > 6 || cover < area * 0.8f || cover > area * 1.2f) return null;
            return outR;
        }

        // ---------------- styled buildings (styles/building-styles.json) ----------------
        struct Band { public float Z0, Z1; public C4 Col; public bool Plain; }

        static void StyledBuilding(BwTile t, Xf x, BwMeshData m, BwBuilding b, BwStyle s)
        {
            float g = t.HMin + b.Base, H = Math.Max(b.Height, 2.5f), top = g + H;
            float bottom = g + b.MinHeight - (b.MinHeight > 0 ? 0 : 0.5f);
            var wall = s.Walls[b.Seed % (uint)s.Walls.Length]; var roof = s.Roof[(b.Seed >> 5) % (uint)s.Roof.Length];
            float cx, cy; Centroid(b.Rings[0], out cx, out cy);

            // Facade bands over the whole height: solid ground floor, floor-by-floor window/spandrel strips, crown.
            var bands = new List<Band>();
            float crownZ = s.CrownHeight > 0 ? top - H * s.CrownHeight : top;
            float gf = Math.Min(bottom + s.GroundFloor, crownZ);
            if (gf > bottom) bands.Add(new Band { Z0 = bottom, Z1 = gf, Col = wall });
            if (s.HasWindows && crownZ - gf > s.FloorHeight)
            {
                int n = (int)((crownZ - gf) / s.FloorHeight); if (n > s.MaxBands) n = Math.Max(1, s.MaxBands);
                float fh = (crownZ - gf) / n, wz = fh * Math.Max(0.05f, Math.Min(0.95f, s.WindowShare));
                for (int i = 0; i < n; i++)
                {
                    float z = gf + i * fh;
                    bands.Add(new Band { Z0 = z, Z1 = z + fh - wz, Col = wall });
                    bands.Add(new Band { Z0 = z + fh - wz, Z1 = z + fh, Col = s.Windows });
                }
            }
            else if (crownZ > gf) bands.Add(new Band { Z0 = gf, Z1 = crownZ, Col = wall });
            if (top > crownZ) bands.Add(new Band { Z0 = crownZ, Z1 = top, Col = s.CrownColor });

            // Setbacks: the footprint shrinks toward its centroid at each break.
            float z0 = bottom, k = 1f;
            foreach (var sb in s.Setbacks)
            {
                if (sb.At <= 0 || sb.At >= 1 || sb.Inset <= 0) continue;
                float zc = g + H * sb.At; if (zc < z0 + 3f || zc > top - 3f) continue;
                var rs = Scaled(b.Rings, cx, cy, k);
                StyledWalls(m, x, rs, z0, zc, bands, wall);
                k *= 1f - Math.Min(0.6f, sb.Inset);
                Flat(m, x, rs, zc, roof, BwMeshData.Roofs);   // ledge
                z0 = zc;
            }
            var topRings = Scaled(b.Rings, cx, cy, k);
            StyledWalls(m, x, topRings, z0, top, bands, wall);
            Flat(m, x, topRings, top, roof, BwMeshData.Roofs);

            if (s.RoofBoxScale > 0 && s.RoofBoxHeight > 0 && H > 12f)
            {
                var box = Scaled(new List<float[]> { b.Rings[0] }, cx, cy, k * s.RoofBoxScale);
                var one = new List<Band> { new Band { Z0 = top, Z1 = top + s.RoofBoxHeight, Col = s.RoofBoxColor } };
                StyledWalls(m, x, box, top, top + s.RoofBoxHeight, one, s.RoofBoxColor);
                Flat(m, x, box, top + s.RoofBoxHeight, Shade(s.RoofBoxColor, 0.9f), BwMeshData.Roofs);
            }
        }

        static void StyledWalls(BwMeshData m, Xf x, List<float[]> rings, float z0, float z1, List<Band> bands, C4 wall)
        {
            for (int k = 0; k < rings.Count; k++)
            {
                var r = rings[k]; int n = r.Length / 2; bool flip = k == 0 ? Area(r) > 0 : Area(r) <= 0;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n; float ax = r[2 * i], ay = r[2 * i + 1], bx = r[2 * j], by = r[2 * j + 1];
                    float dx = bx - ax, dy = by - ay; float len = (float)Math.Sqrt(dx * dx + dy * dy); if (len < 0.05f) continue;
                    float light = 0.82f + 0.18f * (flip ? -dy : dy) / len;
                    if (len < 2f) { WallQuad(m, x, ax, ay, bx, by, z0, z1, Shade(wall, light), flip); continue; }   // slivers stay plain
                    foreach (var bd in bands)
                    {
                        float a = Math.Max(bd.Z0, z0), c = Math.Min(bd.Z1, z1); if (c - a < 0.01f) continue;
                        WallQuad(m, x, ax, ay, bx, by, a, c, Shade(bd.Col, light), flip);
                    }
                }
            }
        }

        static void WallQuad(BwMeshData m, Xf x, float ax, float ay, float bx, float by, float za, float zb, C4 c, bool flip)
        {
            int v0 = m.Add(x.P(ax, ay, za), c), v1 = m.Add(x.P(bx, by, za), c), v2 = m.Add(x.P(bx, by, zb), c), v3 = m.Add(x.P(ax, ay, zb), c);
            if (flip) { m.Tri(BwMeshData.Walls, v0, v2, v1); m.Tri(BwMeshData.Walls, v0, v3, v2); }
            else { m.Tri(BwMeshData.Walls, v0, v1, v2); m.Tri(BwMeshData.Walls, v0, v2, v3); }
        }

        static List<float[]> Scaled(List<float[]> rings, float cx, float cy, float k)
        {
            if (k == 1f) return rings;
            var o = new List<float[]>(rings.Count);
            foreach (var r in rings) { var q = new float[r.Length]; for (int i = 0; i < r.Length; i += 2) { q[i] = cx + (r[i] - cx) * k; q[i + 1] = cy + (r[i + 1] - cy) * k; } o.Add(q); }
            return o;
        }

        static void Centroid(float[] r, out float cx, out float cy)
        {
            double a = 0, sx = 0, sy = 0; int n = r.Length / 2;
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; double c = (double)r[2 * i] * r[2 * j + 1] - (double)r[2 * j] * r[2 * i + 1]; a += c; sx += (r[2 * i] + r[2 * j]) * c; sy += (r[2 * i + 1] + r[2 * j + 1]) * c; }
            if (Math.Abs(a) < 1e-6) { cx = r[0]; cy = r[1]; return; }
            cx = (float)(sx / (3 * a)); cy = (float)(sy / (3 * a));
        }

        static void PitchedRoof(BwMeshData m, Xf x, float[] R, float eave, float roofH, C4 col, C4 wall, bool hipped, bool fascia = false)
        {
            float cx = R[0], cy = R[1], ux = R[2], uy = R[3], hl = R[4], hs = R[5]; float vx = -uy, vy = ux; float o = 0.4f;   // eave overhang
            float inset = hipped ? Math.Min(hs, hl * 0.9f) : 0f;
            Func<float, float, float, V3> C = (u, v, h) => x.P(cx + ux * u + vx * v, cy + uy * u + vy * v, h);
            float top = eave + roofH; float lo = eave - o * roofH / hs; float oe = hipped ? o : 0.15f;   // gables overhang a little at the ends
            var a = C(-hl - oe, -hs - o, lo); var b = C(hl + oe, -hs - o, lo); var c = C(hl + oe, hs + o, lo); var d = C(-hl - oe, hs + o, lo);
            var r0 = C(-hl + inset - (hipped ? 0 : oe), 0, top); var r1 = C(hl - inset + (hipped ? 0 : oe), 0, top);
            var cS = Shade(col, 1.08f); var cN = Shade(col, 0.86f);
            Quad(m, a, b, r1, r0, cS); Quad(m, c, d, r0, r1, cN);
            if (fascia)
            {   // fascia boards under the eave edges (white trim) read as deep eaves from the street and from above
                var fc = new C4(240, 236, 226); float fz = 0.2f;
                var a2 = C(-hl - oe, -hs - o, lo - fz); var b2 = C(hl + oe, -hs - o, lo - fz); var c2 = C(hl + oe, hs + o, lo - fz); var d2 = C(-hl - oe, hs + o, lo - fz);
                Quad(m, a2, b2, b, a, fc); Quad(m, c2, d2, d, c, Shade(fc, 0.9f));
                if (hipped) { Quad(m, b2, c2, c, b, Shade(fc, 0.95f)); Quad(m, d2, a2, a, d, Shade(fc, 0.95f)); }
                var so = Shade(fc, 0.72f); Quad(m, a2, b2, c2, d2, so);   // soffit
            }
            if (hipped) { TriF(m, b, c, r1, Shade(col, 0.97f)); TriF(m, d, a, r0, Shade(col, 0.95f)); }
            else
            {   // gable ends in wall colour
                var ga = C(-hl, -hs, eave); var gb = C(-hl, hs, eave); var gc = C(-hl, 0, top); TriF(m, gb, ga, gc, Shade(wall, 0.9f));
                var ha = C(hl, -hs, eave); var hb = C(hl, hs, eave); var hc = C(hl, 0, top); TriF(m, ha, hb, hc, Shade(wall, 0.95f));
            }
        }
        static void Quad(BwMeshData m, V3 a, V3 b, V3 c, V3 d, C4 col)
        {
            int i0 = m.Add(a, col), i1 = m.Add(b, col), i2 = m.Add(c, col), i3 = m.Add(d, col);
            m.Tri(BwMeshData.Roofs, i0, i2, i1); m.Tri(BwMeshData.Roofs, i0, i3, i2);
            // double-sided: generic roofs are thin. M1 fix: the back side needs its own vertices, or RecalculateNormals averages the two
            // opposite normals to zero and the roof renders black.
            int j0 = m.Add(a, col), j1 = m.Add(b, col), j2 = m.Add(c, col), j3 = m.Add(d, col);
            m.Tri(BwMeshData.Roofs, j0, j1, j2); m.Tri(BwMeshData.Roofs, j0, j2, j3);
        }
        static void TriF(BwMeshData m, V3 a, V3 b, V3 c, C4 col)
        {
            int i0 = m.Add(a, col), i1 = m.Add(b, col), i2 = m.Add(c, col);
            int j0 = m.Add(a, col), j1 = m.Add(b, col), j2 = m.Add(c, col);   // M1 fix: own vertices for the back side (see Quad)
            m.Tri(BwMeshData.Roofs, i0, i1, i2); m.Tri(BwMeshData.Roofs, j0, j2, j1);
        }
        public static float Area(float[] r)
        {
            double s = 0; int n = r.Length / 2;
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; s += (double)r[2 * i] * r[2 * j + 1] - (double)r[2 * j] * r[2 * i + 1]; }
            return (float)(s / 2);
        }

        // ---------------- overview (z12) ----------------
        public static int OverviewTerrainStride = 2;
        static void BuildOverview(BwTile t, Xf x, BwMeshData m)
        {
            Terrain(t, x, m, OverviewTerrainStride);
            foreach (var w in t.Water) WaterPoly(t, x, m, w);
            if (t.Z < 12)
            {   // regional (z8) / national (z5) fallback: roads drawn at terrain-cell resolution and wide enough to read from altitude,
                // no building mass boxes (a 1-2 km box per cell reads as noise); keeps a z8 tile to tens of thousands of triangles
                float cell = t.WidthM / (t.HmN - 1) * OverviewTerrainStride;
                foreach (var r in t.Roads) Ribbon(t, x, m, r.Pts, Math.Max(r.Width * 2.5f, cell * 0.12f), Math.Max(0.5f, cell * 0.02f), new C4(92, 96, 104), BwMeshData.Roads, false, cell);
                return;
            }
            foreach (var r in t.Roads) Ribbon(t, x, m, r.Pts, Math.Max(r.Width * 2.5f, 12f), 0.5f, new C4(92, 96, 104), BwMeshData.Roads, false);
            int n = t.LcN; float cw = t.WidthM / n, ch = t.HeightM / n;
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    float cov = t.MassCover[j * n + i], h = t.MassHeight[j * n + i]; if (cov < 0.04f || h < 2f) continue;
                    float e = (i + 0.5f) / n * t.WidthM - t.WidthM / 2, nn = t.HeightM / 2 - (j + 0.5f) / n * t.HeightM;
                    float s = (float)Math.Sqrt(Math.Min(cov * 1.4f, 0.9f)); float hw = cw * s / 2, hh = ch * s / 2;
                    float g = t.GroundAt(e, nn); float avgH = Math.Min(h, 6f + h * 0.5f);
                    var c = h > 20 ? new C4(196, 180, 160) : new C4(206, 194, 176);
                    Box(m, x, e - hw, nn - hh, e + hw, nn + hh, g - 0.5f, g + avgH, c);
                }
        }
        static void Box(BwMeshData m, Xf x, float e0, float n0, float e1, float n1, float y0, float y1, C4 c)
        {
            var ring = new[] { e0, n0, e1, n0, e1, n1, e0, n1 };
            var b = new BwBuilding { Height = y1 - y0, Base = 0, Seed = 0 }; b.Rings.Add(ring);
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4; var cc = Shade(c, i == 0 ? 1.05f : i == 2 ? 0.85f : 0.95f);
                int v0 = m.Add(x.P(ring[2 * i], ring[2 * i + 1], y0), cc), v1 = m.Add(x.P(ring[2 * j], ring[2 * j + 1], y0), cc);
                int v2 = m.Add(x.P(ring[2 * j], ring[2 * j + 1], y1), cc), v3 = m.Add(x.P(ring[2 * i], ring[2 * i + 1], y1), cc);
                m.Tri(BwMeshData.Mass, v0, v2, v1); m.Tri(BwMeshData.Mass, v0, v3, v2);
            }
            int a = m.Add(x.P(e0, n0, y1), Shade(c, 1.1f)), bb = m.Add(x.P(e1, n0, y1), Shade(c, 1.1f)), cc2 = m.Add(x.P(e1, n1, y1), Shade(c, 1.1f)), d = m.Add(x.P(e0, n1, y1), Shade(c, 1.1f));
            m.Tri(BwMeshData.Mass, a, d, cc2); m.Tri(BwMeshData.Mass, a, cc2, bb);
        }
    }
}
