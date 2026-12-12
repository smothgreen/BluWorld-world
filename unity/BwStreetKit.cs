// Street dressing for street tiles when the house kit is loaded: blue-charcoal asphalt, pale raised curbs, continuous
// concrete sidewalks (the mapped walking routes are kept exactly), zebra crosswalks, centre lines on bigger streets,
// and street trees in the terrace between curb and sidewalk. Pure C#, no UnityEngine.
using System;
using System.Collections.Generic;

namespace BluWorld.World
{
    public static class BwStreetKit
    {
        public static readonly C4 Asphalt = new C4(62, 68, 82), AsphaltMajor = new C4(58, 63, 77), Curb = new C4(206, 202, 192),
            Sidewalk = new C4(214, 208, 196), Crosswalk = new C4(236, 234, 226), Yellow = new C4(226, 176, 52), Path = new C4(200, 188, 164), Rail = new C4(110, 96, 86);

        public static void Roads(BwTile t, BwMeshKit.Xf x, BwMeshData m)
        {
            var order = new List<BwRoad>(t.Roads); order.Sort((a, b) => b.Code.CompareTo(a.Code));   // paths first, big roads on top
            foreach (var r in order)
            {
                if (r.Code == 20) { BwMeshKit.RibbonPublic(t, x, m, r.Pts, r.Width, 0.08f, Rail, BwMeshData.Roads, r.Bridge); continue; }
                if (r.Code == 10 || r.Code == 15) { BwMeshKit.RibbonPublic(t, x, m, r.Pts, Math.Max(r.Width, 1.8f), 0.14f, Sidewalk, BwMeshData.Roads, r.Bridge); continue; }
                if (r.Code == 11) { Zebra(t, x, m, r.Pts); continue; }
                if (r.Code >= 12) { BwMeshKit.RibbonPublic(t, x, m, r.Pts, r.Width, 0.1f, Path, BwMeshData.Roads, r.Bridge); continue; }
                var col = r.Code <= 5 ? AsphaltMajor : Asphalt;
                if (r.Code <= 8 && r.Code != 8 && !r.Bridge)
                {   // pale raised curbs on both edges (drawn first, a little wider than the road and higher, so the asphalt sits inside)
                    BwMeshKit.RibbonPublic(t, x, m, r.Pts, r.Width + 0.6f, 0.16f, Curb, BwMeshData.Roads, false);
                }
                BwMeshKit.RibbonPublic(t, x, m, r.Pts, r.Width, 0.18f, col, BwMeshData.Roads, r.Bridge);
                if (r.Code <= 4) { Offset(t, x, m, r.Pts, 0.12f, 0.12f, Yellow, 0.19f); Offset(t, x, m, r.Pts, -0.12f, 0.12f, Yellow, 0.19f); }
                else if (r.Code == 5) Dashed(t, x, m, r.Pts, 0.14f, Yellow, 0.19f);
            }
        }

        // Street trees: along residential and minor streets, in the terrace (curb to sidewalk), every ~11 m, colour mix
        // 40% red maple, 30% gold, 30% green. Skips spots within 9 m of an intersection end and spots under buildings.
        public static void StreetTrees(BwTile t, BwMeshKit.Xf x, BwMeshData m)
        {
            foreach (var r in t.Roads)
            {
                if (r.Code < 5 || r.Code > 7) continue; var p = r.Pts; int n = p.Length / 2; float acc = 4f; uint h = (uint)(r.Pts.Length * 2654435761u);
                float total = 0; for (int i = 0; i + 1 < n; i++) total += Len(p, i);
                float run = 0;
                for (int i = 0; i + 1 < n; i++)
                {
                    float ax = p[2 * i], ay = p[2 * i + 1], dx = p[2 * i + 2] - ax, dy = p[2 * i + 3] - ay, L = (float)Math.Sqrt(dx * dx + dy * dy); if (L < 0.1f) continue;
                    float ux = dx / L, uy = dy / L;
                    for (; acc < L; acc += 11f)
                    {
                        float along = run + acc; if (along < 9f || total - along < 9f) continue;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            float off = r.Width / 2 + 1.7f; float e = ax + ux * acc - uy * off * side, nn = ay + uy * acc + ux * off * side;
                            if (Math.Abs(e) > t.WidthM / 2 || Math.Abs(nn) > t.HeightM / 2) continue;
                            h = h * 1664525u + 1013904223u; uint k = (h >> 16) % 10; float sc = 0.85f + ((h >> 8) & 255) / 255f * 0.35f;
                            if (!TreeClear(t, e, nn, sc)) continue;
                            m.TreePos.Add(x.P(e, nn, t.GroundAt(e, nn))); m.TreeScale.Add(sc);
                            m.TreeKind.Add((byte)(k < 4 ? 1 : k < 7 ? 2 : 0));
                        }
                    }
                    acc -= L; run += L;
                }
            }
        }

        static bool OnCarriageway(BwTile t, float e, float n)
        {
            foreach (var r in t.Roads)
            {
                if (r.Code < 1 || r.Code > 9) continue; var p = r.Pts; int c = p.Length / 2; float hw2 = (r.Width / 2 - 0.3f) * (r.Width / 2 - 0.3f);
                for (int i = 0; i + 1 < c; i++)
                {
                    float ax = p[2 * i], ay = p[2 * i + 1], dx = p[2 * i + 2] - ax, dy = p[2 * i + 3] - ay, L2 = dx * dx + dy * dy; if (L2 < 1e-6f) continue;
                    float k = Math.Max(0, Math.Min(1, ((e - ax) * dx + (n - ay) * dy) / L2)); float qx = ax + dx * k - e, qy = ay + dy * k - n;
                    if (qx * qx + qy * qy <= hw2) return true;
                }
            }
            return false;
        }
        static float Len(float[] p, int i) { float dx = p[2 * i + 2] - p[2 * i], dy = p[2 * i + 3] - p[2 * i + 1]; return (float)Math.Sqrt(dx * dx + dy * dy); }
        /// Trees keep clear of buildings: the trunk at least 1.5 m outside every footprint, and the whole canopy (about 3.6 m x scale)
        /// clear of any building tall enough to reach it, so no canopy pokes through a roof.
        public static bool TreeClear(BwTile t, float e, float n, float scale)
        {
            float crown = 3.6f * scale, canopyBottom = 3.2f * scale;
            foreach (var b in t.Buildings)
            {
                if (b.Rings.Count == 0) continue;
                float need = 1.5f + (b.Height + b.Base > canopyBottom ? crown : 0f);
                var r = b.Rings[0]; int c = r.Length / 2; if (c < 3) continue;
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                for (int i = 0; i < c; i++) { float px = r[2 * i], py = r[2 * i + 1]; if (px < x0) x0 = px; if (px > x1) x1 = px; if (py < y0) y0 = py; if (py > y1) y1 = py; }
                if (e < x0 - need || e > x1 + need || n < y0 - need || n > y1 + need) continue;
                bool inside = false; float best = float.MaxValue;
                for (int i = 0, j = c - 1; i < c; j = i++)
                {
                    float xi = r[2 * i], yi = r[2 * i + 1], xj = r[2 * j], yj = r[2 * j + 1];
                    if (((yi > n) != (yj > n)) && (e < (xj - xi) * (n - yi) / (yj - yi + 1e-9f) + xi)) inside = !inside;
                    float dx = xi - xj, dy = yi - yj, L2 = dx * dx + dy * dy; float k = L2 < 1e-6f ? 0 : Math.Max(0, Math.Min(1, ((e - xj) * dx + (n - yj) * dy) / L2));
                    float qx = xj + dx * k - e, qy = yj + dy * k - n; best = Math.Min(best, qx * qx + qy * qy);
                }
                if (inside || best < need * need) return false;
            }
            return true;
        }
        static bool UnderBuilding(BwTile t, float e, float n)
        {
            foreach (var b in t.Buildings)
            {
                var r = b.Rings[0]; int c = r.Length / 2; bool inside = false;
                for (int i = 0, j = c - 1; i < c; j = i++)
                {
                    float xi = r[2 * i], yi = r[2 * i + 1], xj = r[2 * j], yj = r[2 * j + 1];
                    if (((yi > n) != (yj > n)) && (e < (xj - xi) * (n - yi) / (yj - yi + 1e-9f) + xi)) inside = !inside;
                }
                if (inside) return true;
            }
            return false;
        }

        // Zebra bars across a crosswalk line: 0.5 m bars every 1 m, 2.8 m long, along the traffic direction.
        static void Zebra(BwTile t, BwMeshKit.Xf x, BwMeshData m, float[] p)
        {
            int n = p.Length / 2;
            for (int i = 0; i + 1 < n; i++)
            {
                float ax = p[2 * i], ay = p[2 * i + 1], dx = p[2 * i + 2] - ax, dy = p[2 * i + 3] - ay, L = (float)Math.Sqrt(dx * dx + dy * dy); if (L < 0.5f) continue;
                float ux = dx / L, uy = dy / L, vx = -uy, vy = ux;
                for (float s = 0.5f; s < L - 0.3f; s += 1.0f)
                {
                    float cx = ax + ux * s, cy = ay + uy * s;
                    if (!OnCarriageway(t, cx, cy)) continue;   // bars only on the asphalt, never on curbs, sidewalks or grass
                    QuadFlat(t, x, m, cx - ux * 0.25f - vx * 1.4f, cy - uy * 0.25f - vy * 1.4f, cx + ux * 0.25f - vx * 1.4f, cy + uy * 0.25f - vy * 1.4f,
                        cx + ux * 0.25f + vx * 1.4f, cy + uy * 0.25f + vy * 1.4f, cx - ux * 0.25f + vx * 1.4f, cy - uy * 0.25f + vy * 1.4f, 0.2f, Crosswalk);
                }
            }
        }
        static void Offset(BwTile t, BwMeshKit.Xf x, BwMeshData m, float[] p, float off, float w, C4 c, float lift)
        {
            int n = p.Length / 2; var q = new float[p.Length];
            for (int i = 0; i < n; i++)
            {
                int a = Math.Max(0, i - 1), b = Math.Min(n - 1, i + 1); float dx = p[2 * b] - p[2 * a], dy = p[2 * b + 1] - p[2 * a + 1], L = (float)Math.Sqrt(dx * dx + dy * dy) + 1e-6f;
                q[2 * i] = p[2 * i] - dy / L * off; q[2 * i + 1] = p[2 * i + 1] + dx / L * off;
            }
            BwMeshKit.RibbonPublic(t, x, m, q, w, lift, c, BwMeshData.Roads, false);
        }
        static void Dashed(BwTile t, BwMeshKit.Xf x, BwMeshData m, float[] p, float w, C4 c, float lift)
        {
            int n = p.Length / 2;
            for (int i = 0; i + 1 < n; i++)
            {
                float ax = p[2 * i], ay = p[2 * i + 1], dx = p[2 * i + 2] - ax, dy = p[2 * i + 3] - ay, L = (float)Math.Sqrt(dx * dx + dy * dy); if (L < 1f) continue;
                float ux = dx / L, uy = dy / L;
                for (float s = 1f; s < L - 3f; s += 9f)
                    BwMeshKit.RibbonPublic(t, x, m, new[] { ax + ux * s, ay + uy * s, ax + ux * (s + 3f), ay + uy * (s + 3f) }, w, lift, c, BwMeshData.Roads, false);
            }
        }
        static void QuadFlat(BwTile t, BwMeshKit.Xf x, BwMeshData m, float ax, float ay, float bx, float by, float cx, float cy, float dx, float dy, float lift, C4 c)
        {
            int i0 = m.Add(x.P(ax, ay, t.GroundAt(ax, ay) + lift), c), i1 = m.Add(x.P(bx, by, t.GroundAt(bx, by) + lift), c);
            int i2 = m.Add(x.P(cx, cy, t.GroundAt(cx, cy) + lift), c), i3 = m.Add(x.P(dx, dy, t.GroundAt(dx, dy) + lift), c);
            m.QuadToward(BwMeshData.Roads, i0, i1, i2, i3, 0, 1, 0);
        }
    }
}
