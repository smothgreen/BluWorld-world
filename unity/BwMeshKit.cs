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
        public const int Ground = 0, Walls = 1, Roofs = 2, Roads = 3, Water = 4, SubCount = 5;
        public readonly List<V3> V = new List<V3>();
        public readonly List<C4> C = new List<C4>();
        public readonly List<int>[] T = new List<int>[SubCount];
        public readonly List<V3> TreePos = new List<V3>();
        public readonly List<float> TreeScale = new List<float>();
        public BwMeshData() { for (int i = 0; i < SubCount; i++) T[i] = new List<int>(); }
        public int Add(V3 p, C4 c) { V.Add(p); C.Add(c); return V.Count - 1; }
        public void Tri(int sub, int a, int b, int c) { T[sub].Add(a); T[sub].Add(b); T[sub].Add(c); }
        public int TriangleCount { get { int n = 0; foreach (var l in T) n += l.Count; return n / 3; } }
    }

    public static class BwMeshKit
    {
        // Land-cover palette (index = BWT1 land-cover class). Tuned to the Madison look: rich park greens, warm paving.
        public static readonly C4[] LandColors = {
            new C4(196,190,160), new C4(54,104,170), new C4(58,98,52), new C4(118,128,74), new C4(132,166,82), new C4(188,176,108),
            new C4(88,128,100), new C4(176,162,132), new C4(158,152,142), new C4(124,160,78), new C4(104,156,70), new C4(150,146,140),
            new C4(222,204,150), new C4(110,170,80), new C4(126,170,86), new C4(170,154,112) };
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
            var order = new List<BwRoad>(t.Roads); order.Sort((a, b) => b.Code.CompareTo(a.Code));   // paths first, motorways on top
            foreach (var r in order)
            {
                float lift = 0.06f + (r.Code <= 5 ? 0.03f : 0f);
                C4 c = r.Code <= 9 ? new C4(92, 96, 104) : r.Code == 20 ? new C4(110, 96, 86) : new C4(204, 196, 182);
                Ribbon(t, x, m, r.Pts, r.Width, lift, c, BwMeshData.Roads, r.Bridge);
            }
            if (buildings) foreach (var b in t.Buildings) Building(t, x, m, b);
            foreach (var tr in t.Trees)
            {
                float s = 0.75f + tr.Size / 255f * 0.6f;
                m.TreePos.Add(x.P(tr.E, tr.N, t.GroundAt(tr.E, tr.N))); m.TreeScale.Add(s);
            }
            return m;
        }

        // ---------------- terrain ----------------
        static void Terrain(BwTile t, Xf x, BwMeshData m, int stride)
        {
            int start = m.V.Count; int N = t.HmN; int n = (N - 1) / stride + 1;   // stride 2 on a 129 grid -> 65x65
            for (int r = 0; r < n; r++)
                for (int c = 0; c < n; c++)
                {
                    float e = (c / (float)(n - 1) - 0.5f) * t.WidthM, nn = (0.5f - r / (float)(n - 1)) * t.HeightM;
                    m.Add(x.P(e, nn, t.Height[r * stride * N + c * stride]), LandColors[Math.Min(t.LandCoverAt(e, nn), (byte)(LandColors.Length - 1))]);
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

        public static void Building(BwTile t, Xf x, BwMeshData m, BwBuilding b)
        {
            if (b.Rings.Count == 0 || b.Rings[0].Length < 6) return;
            var set = BwStyleSet.Current;
            if (set != null)
            {
                var st = set.Resolve(b, Math.Abs(Area(b.Rings[0])), t.Lon0, t.Lat0);
                if (st != null) { StyledBuilding(t, x, m, b, st); return; }
            }
            float g = t.HMin + b.Base; float top = g + Math.Max(b.Height, 2.5f); float bottom = g + b.MinHeight - (b.MinHeight > 0 ? 0 : 0.5f);
            var wall = WallColor(b);
            float roofH = 0; float[] ridge = null;
            if ((b.Roof == 2 || b.Roof == 3 || b.Roof == 5 || b.Roof == 7) && b.Rings.Count == 1) ridge = RidgeFor(b.Rings[0], b.Height, out roofH);
            float eave = top - roofH;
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
                    float ha = eave, hb = eave;
                    if (ridge != null) { ha = Math.Max(eave, RoofZ(ridge, ax, ay, eave, roofH)); hb = Math.Max(eave, RoofZ(ridge, bx, by, eave, roofH)); }
                    int v0 = m.Add(x.P(ax, ay, bottom), c), v1 = m.Add(x.P(bx, by, bottom), c), v2 = m.Add(x.P(bx, by, hb), c), v3 = m.Add(x.P(ax, ay, ha), c);
                    if (flip) { m.Tri(BwMeshData.Walls, v0, v2, v1); m.Tri(BwMeshData.Walls, v0, v3, v2); }
                    else { m.Tri(BwMeshData.Walls, v0, v1, v2); m.Tri(BwMeshData.Walls, v0, v2, v3); }
                }
            }
            if (ridge == null) { Flat(m, x, b.Rings, eave, Pick(RoofFlat, b.Seed >> 5), BwMeshData.Roofs); return; }
            PitchedRoof(m, x, b.Rings[0], ridge, eave, roofH, Pick(RoofDark, b.Seed >> 5), b.Roof == 3);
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

        // ridge = {cx, cy, ux, uy (long axis unit), halfLong, halfShort}
        static float[] RidgeFor(float[] r, float h, out float roofH)
        {
            roofH = 0; int n = r.Length / 2; if (n < 4 || n > 12) return null;
            // longest edge sets the axis
            int bi = 0; float bl = 0;
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; float dx = r[2 * j] - r[2 * i], dy = r[2 * j + 1] - r[2 * i + 1]; float l = dx * dx + dy * dy; if (l > bl) { bl = l; bi = i; } }
            int bj = (bi + 1) % n; float ux = r[2 * bj] - r[2 * bi], uy = r[2 * bj + 1] - r[2 * bi + 1]; float L = (float)Math.Sqrt(ux * ux + uy * uy); ux /= L; uy /= L;
            float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
            for (int i = 0; i < n; i++) { float u = r[2 * i] * ux + r[2 * i + 1] * uy, v = -r[2 * i] * uy + r[2 * i + 1] * ux; minU = Math.Min(minU, u); maxU = Math.Max(maxU, u); minV = Math.Min(minV, v); maxV = Math.Max(maxV, v); }
            float rectA = (maxU - minU) * (maxV - minV); if (rectA < 1f || Math.Abs(Area(r)) / rectA < 0.82f) return null;   // only near-rectangles get pitched roofs
            float hl = (maxU - minU) / 2, hs = (maxV - minV) / 2; if (hs > hl) return null;
            roofH = Math.Min(hs * 0.75f, h * 0.42f); if (roofH < 0.8f) return null;
            float cu = (minU + maxU) / 2, cv = (minV + maxV) / 2;
            return new[] { cu * ux - cv * uy, cu * uy + cv * ux, ux, uy, hl, hs };
        }
        static float RoofZ(float[] R, float px, float py, float eave, float roofH)
        {
            float dx = px - R[0], dy = py - R[1]; float v = Math.Abs(-dx * R[3] + dy * R[2]);
            return eave + roofH * Math.Max(0, 1 - v / R[5]);
        }
        static void PitchedRoof(BwMeshData m, Xf x, float[] ring, float[] R, float eave, float roofH, C4 col, bool hipped)
        {
            float cx = R[0], cy = R[1], ux = R[2], uy = R[3], hl = R[4], hs = R[5]; float vx = -uy, vy = ux; float o = 0.35f;   // eave overhang
            float inset = hipped ? Math.Min(hs, hl * 0.9f) : 0f;
            Func<float, float, float, V3> C = (u, v, h) => x.P(cx + ux * u + vx * v, cy + uy * u + vy * v, h);
            float top = eave + roofH; float lo = eave - o * roofH / hs;
            var a = C(-hl - o, -hs - o, lo); var b = C(hl + o, -hs - o, lo); var c = C(hl + o, hs + o, lo); var d = C(-hl - o, hs + o, lo);
            var r0 = C(-hl + inset, 0, top); var r1 = C(hl - inset, 0, top);
            var cS = Shade(col, 1.08f); var cN = Shade(col, 0.86f);
            Quad(m, a, b, r1, r0, cS); Quad(m, c, d, r0, r1, cN);
            if (hipped) { TriF(m, b, c, r1, Shade(col, 0.97f)); TriF(m, d, a, r0, Shade(col, 0.95f)); }
            else
            {   // gable ends: triangles of wall colour would need the wall palette; keep roof colour slightly darker
                var ga = C(-hl, -hs, eave); var gb = C(-hl, hs, eave); var gc = C(-hl, 0, top); TriF(m, gb, ga, gc, Shade(col, 0.8f));
                var ha = C(hl, -hs, eave); var hb = C(hl, hs, eave); var hc = C(hl, 0, top); TriF(m, ha, hb, hc, Shade(col, 0.8f));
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
        static float Area(float[] r)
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
                m.Tri(BwMeshData.Walls, v0, v2, v1); m.Tri(BwMeshData.Walls, v0, v3, v2);
            }
            int a = m.Add(x.P(e0, n0, y1), Shade(c, 1.1f)), bb = m.Add(x.P(e1, n0, y1), Shade(c, 1.1f)), cc2 = m.Add(x.P(e1, n1, y1), Shade(c, 1.1f)), d = m.Add(x.P(e0, n1, y1), Shade(c, 1.1f));
            m.Tri(BwMeshData.Roofs, a, d, cc2); m.Tri(BwMeshData.Roofs, a, cc2, bb);
        }
    }
}
