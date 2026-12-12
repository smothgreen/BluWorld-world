// Detailed houses for street tiles: bungalows, foursquares and duplexes fitted to the real footprint, with eaves and fascia,
// front doors, porches (deck, columns, rails, steps, roof), chimneys, dormers and inset trimmed windows.
// Geometry pieces come from the Blender kit (blender/house_kit.py -> house-kit.bwk). Pure C#, no UnityEngine.
//
// Output goes to three meshes so the streamer can swap detail by distance without popping roofs or silhouettes:
//   shell (BwMeshData passed in): walls, roofs, eaves, porch deck and roof, door paths. Always drawn.
//   near  (m.Near):  LOD0 kit windows/doors/columns/rails/chimneys with real depth. Drawn within the detail radius.
//   far   (m.Far):   LOD1 flat window and door quads (4 tris each). Drawn outside the detail radius.
// Rooflines, porches and chimney massing live in the shell, so zooming only changes window depth and trim.
using System;
using System.Collections.Generic;

namespace BluWorld.World
{
    public sealed class BwKitPiece { public string Name; public float[] P; public byte[] C; public byte[] S; public int[] T; }

    public static class BwKit
    {
        public static readonly string[] Slots = { "trim", "glass", "glass_hi", "door", "wall", "wall_dark", "roof", "brick", "porch_floor", "metal", "bark", "leaf_red", "leaf_gold", "leaf_green" };
        public const int Trim = 0, Glass = 1, GlassHi = 2, Door = 3, Wall = 4, WallDark = 5, Roof = 6, Brick = 7, PorchFloor = 8, Metal = 9, Bark = 10;
        static readonly int[][] Base = { new[] {242,238,228}, new[] {92,132,178}, new[] {178,208,236}, new[] {128,52,40}, new[] {214,200,170}, new[] {150,138,116},
            new[] {84,80,82}, new[] {150,74,56}, new[] {170,160,146}, new[] {60,62,66}, new[] {46,38,34}, new[] {200,66,42}, new[] {226,158,48}, new[] {96,136,64} };
        public static Dictionary<string, BwKitPiece> Pieces;   // set once by the host (Resources/house-kit.bwk) or tests (BW_KIT)
        public static bool Loaded { get { return Pieces != null; } }

        public static void Load(byte[] b)
        {
            if (b == null || b.Length < 6 || b[0] != 'B' || b[1] != 'W' || b[2] != 'K' || b[3] != '1') throw new FormatException("not a BWK1 kit");
            int o = 4; int n = BitConverter.ToUInt16(b, o); o += 2; var d = new Dictionary<string, BwKitPiece>();
            for (int i = 0; i < n; i++)
            {
                int L = b[o++]; var p = new BwKitPiece { Name = System.Text.Encoding.UTF8.GetString(b, o, L) }; o += L;
                int nv = (int)BitConverter.ToUInt32(b, o); o += 4; p.P = new float[nv * 3]; p.C = new byte[nv * 3]; p.S = new byte[nv];
                for (int v = 0; v < nv; v++)
                {
                    p.P[3 * v] = BitConverter.ToSingle(b, o); p.P[3 * v + 1] = BitConverter.ToSingle(b, o + 4); p.P[3 * v + 2] = BitConverter.ToSingle(b, o + 8);
                    p.C[3 * v] = b[o + 12]; p.C[3 * v + 1] = b[o + 13]; p.C[3 * v + 2] = b[o + 14]; p.S[v] = b[o + 15]; o += 16;
                }
                int nt = (int)BitConverter.ToUInt32(b, o); o += 4; p.T = new int[nt * 3];
                for (int t = 0; t < nt * 3; t++) { p.T[t] = (int)BitConverter.ToUInt32(b, o); o += 4; }
                d[p.Name] = p;
            }
            Pieces = d;
        }

        // Paint: per-slot colour overrides; the baked shading in the piece is kept as a ratio to the slot's base colour.
        public sealed class Paint { public C4?[] Slot = new C4?[Slots.Length]; }

        // Stamp a piece: origin (e, n, h) in tile metres, outward normal (nx, ny) on the ground plane, scale (sx along the wall,
        // sy outward, sz up). Along-wall axis u = (ny, -nx) keeps the piece's winding front-facing in Unity.
        public static void Stamp(BwMeshData m, BwMeshKit.Xf x, BwKitPiece p, float e, float n, float h, float nx, float ny, float sx, float sy, float sz, Paint paint, int sub)
        {
            if (p == null) return;
            float ux = ny, uy = -nx; int nv = p.S.Length; int start = m.V.Count;
            for (int v = 0; v < nv; v++)
            {
                float px = p.P[3 * v] * sx, py = p.P[3 * v + 1] * sy, pz = p.P[3 * v + 2] * sz;
                int s = p.S[v]; byte r = p.C[3 * v], g = p.C[3 * v + 1], bl = p.C[3 * v + 2];
                if (paint != null && paint.Slot[s].HasValue)
                {
                    var c = paint.Slot[s].Value; var bs = Base[s];
                    float k = (r + g + bl) / (float)Math.Max(1, bs[0] + bs[1] + bs[2]);
                    r = (byte)Math.Min(255, c.r * k); g = (byte)Math.Min(255, c.g * k); bl = (byte)Math.Min(255, c.b * k);
                }
                m.Add(x.P(e + ux * px + nx * py, n + uy * px + ny * py, h + pz), new C4(r, g, bl));
            }
            for (int t = 0; t < p.T.Length; t += 3) m.Tri(sub, start + p.T[t], start + p.T[t + 1], start + p.T[t + 2]);
        }
        public static BwKitPiece Get(string name) { BwKitPiece p; return Pieces != null && Pieces.TryGetValue(name, out p) ? p : null; }
    }

    public static class BwHouseKit
    {
        public enum Kind { Bungalow, Foursquare, Duplex }
        static readonly C4[] Siding = { new C4(236,226,200), new C4(174,190,160), new C4(150,170,196), new C4(226,206,150), new C4(244,240,230), new C4(196,176,150), new C4(128,150,170), new C4(210,196,176) };
        static readonly C4[] Roofs = { new C4(74,72,76), new C4(96,84,78), new C4(66,70,80), new C4(140,74,58), new C4(110,104,98), new C4(84,92,86) };
        static readonly C4[] Doors = { new C4(150,40,34), new C4(40,58,96), new C4(44,82,58), new C4(36,34,36), new C4(132,92,56), new C4(176,120,40) };
        static readonly C4 TrimWhite = new C4(244,240,230), PorchFloor = new C4(176,160,140), Fascia = new C4(240,236,226), PathCol = new C4(218,212,200);

        /// <summary>True when this building should be drawn as a kit house (house-like kind, house-sized, simple footprint).</summary>
        public static bool Applies(BwBuilding b, float area)
        {
            if (!BwKit.Loaded || b.Rings.Count != 1 || b.Tier >= 4) return false;
            if (!(b.Kind == 1 || b.Kind == 0 || b.Kind == 3)) return false;
            if (area < 45f || area > 320f || b.Height > 13f || b.Height < 3.5f) return false;
            return b.Roof <= 3;   // untagged/flat (1), gabled (2), hipped (3); special roofs keep the generic path
        }

        // ---- flat-roof blocks: apartments, shops, offices (the big plain boxes from above) ----
        static readonly C4[] BrickPal = { new C4(150,82,64), new C4(134,76,62), new C4(166,100,78), new C4(184,156,122), new C4(120,70,60) };
        static readonly C4[] StonePal = { new C4(196,180,150), new C4(170,166,156), new C4(184,170,146), new C4(142,148,156), new C4(160,132,108) };
        static readonly C4 RoofTar = new C4(112,112,116), Coping = new C4(214,208,196), Hvac = new C4(176,178,180);
        // flat window: light frame + glass that darkens downward (sky reflection on top), unit size 1 x 1, 4 tris
        static readonly BwKitPiece FlatWin = new BwKitPiece { Name = "blk_win", P = new float[] { -0.5f,0.03f,0, 0.5f,0.03f,0, 0.5f,0.03f,1, -0.5f,0.03f,1, -0.42f,0.05f,0.07f, 0.42f,0.05f,0.07f, 0.42f,0.05f,0.93f, -0.42f,0.05f,0.93f },
            C = new byte[] { 242,238,228, 242,238,228, 242,238,228, 242,238,228, 60,78,104, 60,78,104, 150,182,216, 150,182,216 },
            S = new byte[] { 0,0,0,0, 1,1,2,2 }, T = new[] { 0,1,2, 0,2,3, 4,5,6, 4,6,7 } };   // same winding as the exported kit pieces (cross(b-a, c-a) points into the wall in Blender axes)

        /// <summary>Flat-roof blocks the house kit doesn't cover: dressed with brick/stone, a parapet with coping, a darker base,
        /// storey window rows (modelled near, flat far) and rooftop units, instead of a plain cream box.</summary>
        public static bool BlockApplies(BwBuilding b, float area)
        {
            if (!BwKit.Loaded || b.Tier >= 4 || b.Rings.Count == 0) return false;
            if (b.Kind == 6 || b.Kind == 7 || b.Kind == 8 || b.Kind == 12) return false;   // garages, sheds, barns, churches keep their own look
            return area >= 60f && b.Height >= 4.5f;
        }

        public static void Block(BwTile t, BwMeshKit.Xf x, BwMeshData m, BwBuilding b, float area)
        {
            var ring = b.Rings[0]; int n = ring.Length / 2; uint sd = b.Seed;
            bool resi = b.Kind == 3 || b.Kind == 1;
            var wall = resi ? BrickPal[(sd >> 3) % (uint)BrickPal.Length] : StonePal[(sd >> 3) % (uint)StonePal.Length];
            if (resi && (sd & 3) == 0) wall = StonePal[(sd >> 6) % (uint)StonePal.Length];
            float g = t.HMin + b.Base, top = g + Math.Max(b.Height, 4.5f), par = top + 0.7f;
            float groundH = resi ? 3.4f : 4.2f; int upper = Math.Max(0, (int)((top - g - groundH - 0.6f) / 3.2f));
            var paint = new BwKit.Paint(); paint.Slot[BwKit.Trim] = Coping; paint.Slot[BwKit.Wall] = wall; paint.Slot[BwKit.WallDark] = Shade(wall, 0.62f);
            var paintDark = new BwKit.Paint(); paintDark.Slot[BwKit.Trim] = Shade(wall, 0.7f); paintDark.Slot[BwKit.Wall] = wall;
            bool ccw = Area(ring) > 0; int budget = 420;   // window cap per building (towers)
            for (int k = 0; k < b.Rings.Count; k++)
            {
                var r = b.Rings[k]; int c = r.Length / 2; bool rc = Area(r) > 0; bool outer = k == 0;
                for (int i = 0; i < c; i++)
                {
                    int j = (i + 1) % c; float ax = r[2 * i], ay = r[2 * i + 1], bx = r[2 * j], by = r[2 * j + 1];
                    float dx = bx - ax, dy = by - ay, len = (float)Math.Sqrt(dx * dx + dy * dy); if (len < 0.05f) continue;
                    bool o = outer ? rc : !rc;
                    float onx = o ? dy / len : -dy / len, ony = o ? -dx / len : dx / len;
                    float light = 0.84f + 0.16f * (-0.55f * onx - 0.6f * ony);
                    Wall(m, x, ax, ay, bx, by, g - 0.3f, g + groundH, Shade(wall, light * 0.86f), o);       // darker base storey
                    Wall(m, x, ax, ay, bx, by, g + groundH, par, Shade(wall, light), o);
                    Band(m, x, ax, ay, bx, by, onx, ony, g + groundH - 0.05f, g + groundH + 0.25f, Shade(Coping, light * 0.95f));   // sill course over the base
                    Band(m, x, ax, ay, bx, by, onx, ony, par - 0.32f, par, Shade(Coping, light));                                   // coping / cornice
                    // inner face of the parapet (own vertices, faces inward) so the roof edge reads from above
                    float ix = ax - onx * 0.25f, iy = ay - ony * 0.25f, jx = bx - onx * 0.25f, jy = by - ony * 0.25f;
                    int v0 = m.Add(x.P(ix, iy, top), Shade(wall, 0.8f)), v1 = m.Add(x.P(jx, jy, top), Shade(wall, 0.8f)), v2 = m.Add(x.P(jx, jy, par), Shade(wall, 0.8f)), v3 = m.Add(x.P(ix, iy, par), Shade(wall, 0.8f));
                    m.QuadToward(BwMeshData.Walls, v0, v1, v2, v3, -onx, 0, -ony);
                    int w0 = m.Add(x.P(ax, ay, par), Coping), w1 = m.Add(x.P(bx, by, par), Coping), w2 = m.Add(x.P(jx, jy, par), Coping), w3 = m.Add(x.P(ix, iy, par), Coping);
                    m.QuadToward(BwMeshData.Roofs, w0, w1, w2, w3, 0, 1, 0);
                    if (!outer || len < 2.6f) continue;
                    float ux = dx / len, uy = dy / len;
                    // ground floor: storefront glass on shops/offices, windows on apartments
                    float pitchG = resi ? 3.1f : 3.4f; int cg = Math.Max(1, (int)((len - 0.8f) / pitchG)); float stG = len / cg;
                    for (int q = 0; q < cg && budget > 0; q++, budget--)
                    {
                        float cc = stG * (q + 0.5f), e = ax + ux * cc, nn = ay + uy * cc;
                        if (resi) { BwKit.Stamp(m.Near, x, BwKit.Get("win"), e, nn, g + 0.9f, onx, ony, 1, 1, 1, paint, BwMeshData.Walls); BwKit.Stamp(m.Far, x, FlatWin, e, nn, g + 0.9f, onx, ony, 1.1f, 1, 1.5f, paint, BwMeshData.Walls); }
                        else { var sw = Math.Min(stG - 0.5f, 2.8f); BwKit.Stamp(m.Near, x, FlatWin, e, nn, g + 0.35f, onx, ony, sw, 1, 2.7f, paintDark, BwMeshData.Walls); BwKit.Stamp(m.Far, x, FlatWin, e, nn, g + 0.35f, onx, ony, sw, 1, 2.7f, paintDark, BwMeshData.Walls); }
                    }
                    // upper storeys: window rows, modelled for the lowest four near the camera, flat above and far
                    float pitch = resi ? 3.0f : 2.6f; int cu = Math.Max(1, (int)((len - 0.8f) / pitch)); float st = len / cu;
                    float ww = resi ? 1.15f : 1.6f, wh = resi ? 1.55f : 1.9f;
                    for (int f = 0; f < upper && budget > 0; f++)
                    {
                        float z0 = g + groundH + 0.85f + f * 3.2f;
                        for (int q = 0; q < cu && budget > 0; q++, budget--)
                        {
                            float cc = st * (q + 0.5f), e = ax + ux * cc, nn = ay + uy * cc;
                            if (resi && f < 4) BwKit.Stamp(m.Near, x, BwKit.Get("win"), e, nn, z0, onx, ony, 1, 1, 1, paint, BwMeshData.Walls);
                            else BwKit.Stamp(m.Near, x, FlatWin, e, nn, z0, onx, ony, ww, 1, wh, paint, BwMeshData.Walls);
                            BwKit.Stamp(m.Far, x, FlatWin, e, nn, z0, onx, ony, ww, 1, wh, paint, BwMeshData.Walls);
                        }
                    }
                }
            }
            BwMeshKit.FlatRings(m, x, b.Rings, top, RoofTar, BwMeshData.Roofs);
            // rooftop units on bigger roofs, inside the main rectangle
            if (area > 250f && b.Rings.Count == 1)
            {
                float cx, cy, ux2, uy2, hl, hs; MainBox(ring, out cx, out cy, out ux2, out uy2, out hl, out hs);
                int units = area > 900f ? 2 : 1;
                for (int u = 0; u < units; u++)
                {
                    float off = units == 1 ? 0 : (u == 0 ? -0.35f : 0.35f) * hl; if (hl < 3f || hs < 2f) break;
                    Box(m, x, cx + ux2 * off, cy + uy2 * off, -uy2, ux2, ux2, uy2, -1.3f, 1.3f, -0.9f, 0.9f, top, top + 1.3f, Hvac, BwMeshData.Roofs);
                }
            }
        }

        // ---- main entry ----
        public static void House(BwTile t, BwMeshKit.Xf x, BwMeshData m, BwBuilding b, float area)
        {
            var ring = b.Rings[0]; int n = ring.Length / 2;
            float g = t.HMin + b.Base, H = Math.Max(b.Height, 3.5f);
            // oriented box of the main mass and the front (the side facing the nearest street)
            float cx, cy, ux, uy, hl, hs; MainBox(ring, out cx, out cy, out ux, out uy, out hl, out hs);
            float fnx, fny, frontDist; Front(t, cx, cy, ux, uy, out fnx, out fny, out frontDist);
            float wF = Math.Abs(fny * ux - fnx * uy) > 0.7f ? hl * 2 : hs * 2;   // width along the front
            float dF = Math.Abs(fny * ux - fnx * uy) > 0.7f ? hs * 2 : hl * 2;   // depth back from the street
            var kind = Classify(b, H, wF, dF);
            uint sd = b.Seed;
            var wall = b.Kind == 3 && (sd & 7) == 0 ? new C4(150, 80, 62) : Siding[(sd >> 3) % (uint)Siding.Length];
            var roof = Roofs[(sd >> 7) % (uint)Roofs.Length]; var door = Doors[(sd >> 11) % (uint)Doors.Length];
            var paint = new BwKit.Paint(); paint.Slot[BwKit.Trim] = TrimWhite; paint.Slot[BwKit.Door] = door; paint.Slot[BwKit.Wall] = wall;
            paint.Slot[BwKit.WallDark] = Shade(wall, 0.62f);

            int storeys = kind == Kind.Bungalow ? 1 : 2;
            float eaveH = kind == Kind.Bungalow ? Math.Min(Math.Max(3.0f, H * 0.5f), 3.6f) : Math.Min(Math.Max(5.6f, H * 0.62f), 6.4f);
            float floorZ = g + 0.55f;              // raised first floor (houses sit on foundations)
            float eave = floorZ + eaveH - 0.55f;
            // roof: bungalow side-gable (ridge parallel to the street), foursquare hipped, duplex front-gable
            bool ridgeAlongFront = kind == Kind.Bungalow;
            bool hipped = kind == Kind.Foursquare || (kind == Kind.Bungalow && (sd >> 15) % 4 == 0);
            float rx = ridgeAlongFront ? -fny : fnx, ry = ridgeAlongFront ? fnx : fny;   // ridge axis
            float halfAlong = ridgeAlongFront ? wF / 2 : dF / 2, halfAcross = ridgeAlongFront ? dF / 2 : wF / 2;
            float pitch = kind == Kind.Bungalow ? 0.62f : kind == Kind.Foursquare ? 0.58f : 0.9f;
            float roofH = Math.Max(1.6f, Math.Min(halfAcross * pitch, Math.Max(H - (eave - g), 1.6f) + 1.2f));

            // walls of the real footprint up to the eave, foundation band below the floor
            var fnd = new C4(150, 146, 140);
            bool ccw = Area(ring) > 0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n; float ax = ring[2 * i], ay = ring[2 * i + 1], bx = ring[2 * j], by = ring[2 * j + 1];
                float dx = bx - ax, dy = by - ay, len = (float)Math.Sqrt(dx * dx + dy * dy); if (len < 0.05f) continue;
                float onx = ccw ? dy / len : -dy / len, ony = ccw ? -dx / len : dx / len;   // outward normal
                float light = 0.84f + 0.16f * (-0.55f * onx - 0.6f * ony);
                Wall(m, x, ax, ay, bx, by, g - 0.3f, floorZ, Shade(fnd, light), ccw);
                Wall(m, x, ax, ay, bx, by, floorZ, eave, Shade(wall, light), ccw);
                // corner boards and a belt under the eave read as trim from the street
                Band(m, x, ax, ay, bx, by, onx, ony, eave - 0.22f, eave, TrimWhite);
                if (storeys == 2) Band(m, x, ax, ay, bx, by, onx, ony, floorZ + 2.75f, floorZ + 2.88f, Shade(TrimWhite, 0.96f));
                Windows(m, x, b, ax, ay, dx / len, dy / len, len, onx, ony, floorZ, storeys, kind, fnx * onx + fny * ony > 0.8f, paint);
            }
            // roof over the oriented main box, with overhang and fascia
            BwMeshKit.HouseRoof(m, x, cx, cy, rx, ry, halfAlong, halfAcross, eave, roofH, roof, wall, hipped, true);
            // wings outside the main box get their own lower roofs (cross gables)
            var rects = BwMeshKit.RoofRects(ring, area);
            if (rects != null)
                foreach (var q in rects)
                {
                    if (Math.Abs(q[0] - cx) < 0.6f && Math.Abs(q[1] - cy) < 0.6f) continue;
                    float rh = Math.Min(roofH * 0.8f, q[5] * pitch); if (rh < 0.6f) continue;
                    BwMeshKit.HouseRoof(m, x, q[0], q[1], q[2], q[3], q[4], q[5], eave, rh, roof, wall, q[4] < q[5] * 1.2f, true);
                }
            // flat cap at the eave closes any gap between roof rectangles
            BwMeshKit.FlatRing(m, x, ring, eave - 0.02f, Shade(roof, 0.6f), BwMeshData.Roofs);

            // front porch, door(s), steps, path to the sidewalk
            float fx = cx + fnx * (dF / 2), fy = cy + fny * (dF / 2);                      // middle of the front wall (main box)
            float ax2 = -fny, ay2 = fnx;                                                       // along the front, to the right facing the house? (left of the outward normal)
            if (kind == Kind.Duplex)
            {
                Porch(m, x, fx, fy, fnx, fny, ax2, ay2, wF * 0.9f, 2.2f, floorZ, floorZ + 2.7f, paint, roof, sd, 2);
                Door(m, x, fx + ax2 * (wF * 0.22f), fy + ay2 * (wF * 0.22f), fnx, fny, floorZ, paint);
                Door(m, x, fx - ax2 * (wF * 0.22f), fy - ay2 * (wF * 0.22f), fnx, fny, floorZ, paint);
                Path(t, m, x, fx, fy, fnx, fny, 2.2f, frontDist);
            }
            else
            {
                float pw = kind == Kind.Foursquare ? wF * 0.96f : wF * (0.55f + 0.4f * ((sd >> 19) % 3) / 2f);
                float off = kind == Kind.Foursquare ? 0 : (wF - pw) / 2 * (((sd >> 21) & 1) == 0 ? 1 : -1);
                float pcx = fx + ax2 * off, pcy = fy + ay2 * off;
                Porch(m, x, pcx, pcy, fnx, fny, ax2, ay2, pw, kind == Kind.Foursquare ? 2.6f : 2.3f, floorZ, Math.Min(eave, floorZ + 2.8f), paint, roof, sd, 1);
                float dOff = kind == Kind.Foursquare ? -wF * 0.18f : off * 0.5f;
                Door(m, x, fx + ax2 * dOff, fy + ay2 * dOff, fnx, fny, floorZ, paint);
                Path(t, m, x, pcx, pcy, fnx, fny, kind == Kind.Foursquare ? 2.6f : 2.3f, frontDist);
            }
            // foundation shrubs: low rounded bushes either side of the front, just off the wall (instanced, light mesh)
            {
                int ns = 2 + (int)((sd >> 25) % 3);
                for (int k = 0; k < ns; k++)
                {
                    float side = (k & 1) == 0 ? 1 : -1, along = side * (wF * 0.5f - 0.7f - (k >> 1) * 1.3f); float out1 = 0.9f;
                    float se = fx + ax2 * along + fnx * out1, sn = fy + ay2 * along + fny * out1;
                    if (Math.Abs(along) < 1.6f) continue;   // keep the porch steps clear
                    m.TreePos.Add(x.P(se, sn, t.GroundAt(se, sn))); m.TreeScale.Add(0.26f + ((sd >> (k * 3)) & 7) * 0.012f); m.TreeKind.Add(4);
                }
            }
            // dormer on the front roof slope
            if (kind != Kind.Duplex && wF > 7.5f)
                Dormer(m, x, cx, cy, fnx, fny, ax2, ay2, kind == Kind.Bungalow ? dF / 2 : dF / 2, eave, roofH, roof, wall, paint, kind == Kind.Foursquare);
            // chimney on a side, through the roof
            if ((sd >> 23) % 3 != 0)
            {
                float side = ((sd >> 25) & 1) == 0 ? 1 : -1;
                float chx = cx + ax2 * side * (wF / 2 - 0.6f) - fnx * dF * 0.1f, chy = cy + ay2 * side * (wF / 2 - 0.6f) - fny * dF * 0.1f;
                BwKit.Stamp(m.Near, x, BwKit.Get("chimney"), chx, chy, eave - 0.5f, fnx, fny, 1, 1, roofH + 1.4f, paint, BwMeshData.Walls);
                BwKit.Stamp(m, x, ChimneyFar(), chx, chy, eave - 0.5f, fnx, fny, 1, 1, roofH + 1.4f, paint, BwMeshData.Walls);
            }
        }

        static BwKitPiece chimFar;
        static BwKitPiece ChimneyFar()
        {   // the chimney mass stays in the shell (silhouette); the kit's cap and pot are near-only detail
            if (chimFar != null) return chimFar;
            var p = new BwKitPiece { Name = "chimney_shell" }; var P = new List<float>(); var C = new List<byte>(); var S = new List<byte>(); var T = new List<int>();
            float[,] q = { { -0.33f, -0.33f }, { 0.33f, -0.33f }, { 0.33f, 0.33f }, { -0.33f, 0.33f } };
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4; int s0 = P.Count / 3;
                foreach (var z in new[] { 0f, 1.08f }) { P.Add(q[i, 0]); P.Add(q[i, 1]); P.Add(z); P.Add(q[j, 0]); P.Add(q[j, 1]); P.Add(z); }
                for (int k = 0; k < 4; k++) { C.Add(150); C.Add(74); C.Add(56); S.Add((byte)BwKit.Brick); }
                T.Add(s0); T.Add(s0 + 1); T.Add(s0 + 3); T.Add(s0); T.Add(s0 + 3); T.Add(s0 + 2);
            }
            p.P = P.ToArray(); p.C = C.ToArray(); p.S = S.ToArray(); p.T = T.ToArray(); return chimFar = p;
        }

        static Kind Classify(BwBuilding b, float H, float wF, float dF)
        {
            if (H < 6.8f) return Kind.Bungalow;
            if (b.Kind == 3 || dF > wF * 1.45f) return Kind.Duplex;
            if (Math.Max(wF, dF) / Math.Max(1f, Math.Min(wF, dF)) < 1.4f) return Kind.Foursquare;
            return (b.Seed >> 5) % 3 == 0 ? Kind.Duplex : Kind.Foursquare;
        }

        // ---- windows: LOD0 kit pieces into Near, flat quads into Far ----
        static void Windows(BwMeshData m, BwMeshKit.Xf x, BwBuilding b, float ax, float ay, float ux, float uy, float len, float onx, float ony, float floorZ, int storeys, Kind kind, bool front, BwKit.Paint paint)
        {
            if (len < 2.2f) return;
            for (int f = 0; f < storeys; f++)
            {
                float z0 = floorZ + 0.85f + f * 2.85f;
                bool wide = front && f == 0 && kind == Kind.Bungalow && len > 7f;
                float pitch = wide ? 3.4f : 2.6f; int count = Math.Max(1, (int)((len - 1.0f) / pitch)); float step = len / count;
                for (int i = 0; i < count; i++)
                {
                    float c = step * (i + 0.5f);
                    if (front && f == 0 && count > 1 && i == count / 2 && kind != Kind.Duplex) continue;   // leave room for the door
                    float e = ax + ux * c, nn = ay + uy * c;
                    string nm = wide && i != count / 2 ? "win_wide" : (f == 1 && kind == Kind.Bungalow ? "win_small" : "win");
                    BwKit.Stamp(m.Near, x, BwKit.Get(nm), e, nn, z0, onx, ony, 1, 1, 1, paint, BwMeshData.Walls);
                    BwKit.Stamp(m.Far, x, BwKit.Get(nm + "_far"), e, nn, z0, onx, ony, 1, 1, 1, paint, BwMeshData.Walls);
                }
            }
        }

        static void Door(BwMeshData m, BwMeshKit.Xf x, float e, float n, float nx, float ny, float floorZ, BwKit.Paint paint)
        {
            BwKit.Stamp(m.Near, x, BwKit.Get("door"), e, n, floorZ, nx, ny, 1, 1, 1, paint, BwMeshData.Walls);
            // far: door slab and casing as two quads
            var far = new BwKitPiece { Name = "door_far", P = new float[] { -0.6f,0.02f,0, 0.6f,0.02f,0, 0.6f,0.02f,2.3f, -0.6f,0.02f,2.3f, -0.47f,0.03f,0, 0.47f,0.03f,0, 0.47f,0.03f,2.1f, -0.47f,0.03f,2.1f },
                C = new byte[] { 242,238,228, 242,238,228, 242,238,228, 242,238,228, 128,52,40, 128,52,40, 128,52,40, 128,52,40 },
                S = new byte[] { 0,0,0,0, 3,3,3,3 }, T = new[] { 0,1,2, 0,2,3, 4,5,6, 4,6,7 } };
            BwKit.Stamp(m.Far, x, far, e, n, floorZ, nx, ny, 1, 1, 1, paint, BwMeshData.Walls);
        }

        // Porch: raised deck, steps, columns and rails (near: kit pieces; shell: deck, roof, posts as simple boxes for far views).
        static void Porch(BwMeshData m, BwMeshKit.Xf x, float e, float n, float nx, float ny, float ax, float ay, float width, float depth, float floorZ, float roofZ, BwKit.Paint paint, C4 roof, uint sd, int levels)
        {
            float hw = width / 2;
            // deck
            Box(m, x, e, n, nx, ny, ax, ay, -hw, hw, 0, depth, floorZ - 0.55f, floorZ - 0.02f, PorchFloor, BwMeshData.Walls);
            // steps down to the ground in the middle of the porch front
            for (int k = 0; k < 3; k++) Box(m, x, e, n, nx, ny, ax, ay, -0.8f, 0.8f, depth + k * 0.32f, depth + (k + 1) * 0.32f, floorZ - 0.55f, floorZ - 0.18f - k * 0.18f, Shade(PorchFloor, 0.95f - k * 0.04f), BwMeshData.Walls);
            // columns: kit piece near, plain post in the shell for distance
            int cols = width > 6f ? 4 : 3; float colH = roofZ - floorZ;
            for (int i = 0; i < cols; i++)
            {
                float s = -hw + 0.25f + (width - 0.5f) * i / (cols - 1);
                float pe = e + ax * s + nx * (depth - 0.25f), pn = n + ay * s + ny * (depth - 0.25f);
                BwKit.Stamp(m.Near, x, BwKit.Get("column"), pe, pn, floorZ, nx, ny, 1, 1, colH, paint, BwMeshData.Walls);
                Box(m.Far, x, pe, pn, nx, ny, ax, ay, -0.1f, 0.1f, -0.1f, 0.1f, floorZ, roofZ, TrimWhite, BwMeshData.Walls);
                // rails between columns, leaving the step opening
                if (i < cols - 1)
                {
                    float s2 = -hw + 0.25f + (width - 0.5f) * (i + 1) / (cols - 1); float mid = (s + s2) / 2;
                    if (Math.Abs(mid) < 0.9f) continue;
                    float re = e + ax * mid + nx * (depth - 0.25f), rn = n + ay * mid + ny * (depth - 0.25f);
                    BwKit.Stamp(m.Near, x, BwKit.Get("rail"), re, rn, floorZ, nx, ny, Math.Max(0.4f, s2 - s - 0.3f), 1, 1, paint, BwMeshData.Walls);
                }
            }
            // porch roof: hipped shed from the wall out past the columns, with fascia
            float z0 = roofZ, z1 = roofZ + 0.9f, o = 0.35f;
            var r = roof;
            Quad(m, x, P(e, n, nx, ny, ax, ay, -hw - o, depth + o), z0, P(e, n, nx, ny, ax, ay, hw + o, depth + o), z0, P(e, n, nx, ny, ax, ay, hw - 0.4f, 0), z1, P(e, n, nx, ny, ax, ay, -hw + 0.4f, 0), z1, Shade(r, 1.05f));
            Quad(m, x, P(e, n, nx, ny, ax, ay, hw + o, depth + o), z0, P(e, n, nx, ny, ax, ay, hw + o, 0), z0 + 0.25f, P(e, n, nx, ny, ax, ay, hw - 0.4f, 0), z1, P(e, n, nx, ny, ax, ay, hw - 0.4f, 0), z1, Shade(r, 0.92f));
            Quad(m, x, P(e, n, nx, ny, ax, ay, -hw - o, 0), z0 + 0.25f, P(e, n, nx, ny, ax, ay, -hw - o, depth + o), z0, P(e, n, nx, ny, ax, ay, -hw + 0.4f, 0), z1, P(e, n, nx, ny, ax, ay, -hw + 0.4f, 0), z1, Shade(r, 0.92f));
            // fascia board around the porch roof edge and a soffit underneath
            Box(m, x, e, n, nx, ny, ax, ay, -hw - o, hw + o, depth + o - 0.04f, depth + o, z0 - 0.22f, z0, TrimWhite, BwMeshData.Walls);
            Quad(m, x, P(e, n, nx, ny, ax, ay, -hw - o, 0), z0 - 0.2f, P(e, n, nx, ny, ax, ay, hw + o, 0), z0 - 0.2f, P(e, n, nx, ny, ax, ay, hw + o, depth + o), z0 - 0.2f, P(e, n, nx, ny, ax, ay, -hw - o, depth + o), z0 - 0.2f, Shade(TrimWhite, 0.8f));
            if (levels == 2)
            {   // upper deck with its own rail for the duplex
                float uz = floorZ + 2.85f;
                for (int side = -1; side <= 1; side += 2)
                {
                    float re = e + ax * (side * hw / 2) + nx * (depth - 0.25f), rn = n + ay * (side * hw / 2) + ny * (depth - 0.25f);
                    BwKit.Stamp(m.Near, x, BwKit.Get("rail"), re, rn, uz, nx, ny, hw - 0.3f, 1, 1, paint, BwMeshData.Walls);
                }
            }
        }

        static void Dormer(BwMeshData m, BwMeshKit.Xf x, float cx, float cy, float nx, float ny, float ax, float ay, float halfDepth, float eave, float roofH, C4 roof, C4 wall, BwKit.Paint paint, bool hip)
        {
            // sits on the front slope, its face set back 35% of the way to the ridge
            float back = halfDepth * 0.35f, w = 1.9f, hh = 1.35f;
            float fe = cx + nx * (halfDepth - back), fn = cy + ny * (halfDepth - back);
            float zb = eave + roofH * (back / halfDepth) - 0.1f;
            Box(m, x, fe, fn, nx, ny, ax, ay, -w / 2, w / 2, -halfDepth * 0.45f, 0, zb, zb + hh, wall, BwMeshData.Walls);
            BwMeshKit.HouseRoof(m, x, fe - nx * halfDepth * 0.2f, fn - ny * halfDepth * 0.2f, nx, ny, halfDepth * 0.28f, w / 2 + 0.1f, zb + hh, 0.7f, roof, wall, hip, false);
            BwKit.Stamp(m.Near, x, BwKit.Get("win_small"), fe, fn, zb + 0.3f, nx, ny, 1.2f, 1, 1, paint, BwMeshData.Walls);
            BwKit.Stamp(m.Far, x, BwKit.Get("win_small_far"), fe, fn, zb + 0.3f, nx, ny, 1.2f, 1, 1, paint, BwMeshData.Walls);
        }

        // Path from the porch steps straight toward the street, stopping at the sidewalk line (or 1.5 m short of the curb).
        static void Path(BwTile t, BwMeshData m, BwMeshKit.Xf x, float e, float n, float nx, float ny, float depth, float frontDist)
        {
            float start = depth + 0.96f, end = Math.Min(frontDist - 4.2f, 22f); if (end - start < 0.8f) return;
            float ax = -ny, ay = nx, hw = 0.6f; float lift = 0.07f;
            var a = new[] { e + nx * start + ax * hw, n + ny * start + ay * hw, e + nx * start - ax * hw, n + ny * start - ay * hw };
            var b = new[] { e + nx * end + ax * hw, n + ny * end + ay * hw, e + nx * end - ax * hw, n + ny * end - ay * hw };
            int i0 = m.Add(x.P(a[0], a[1], t.GroundAt(a[0], a[1]) + lift), PathCol), i1 = m.Add(x.P(a[2], a[3], t.GroundAt(a[2], a[3]) + lift), PathCol);
            int i2 = m.Add(x.P(b[2], b[3], t.GroundAt(b[2], b[3]) + lift), PathCol), i3 = m.Add(x.P(b[0], b[1], t.GroundAt(b[0], b[1]) + lift), PathCol);
            m.QuadToward(BwMeshData.Roads, i0, i1, i2, i3, 0, 1, 0);
        }

        // ---- geometry helpers ----
        static float[] P(float e, float n, float nx, float ny, float ax, float ay, float along, float outv) { return new[] { e + ax * along + nx * outv, n + ay * along + ny * outv }; }
        static void Quad(BwMeshData m, BwMeshKit.Xf x, float[] a, float za, float[] b, float zb, float[] c, float zc, float[] d, float zd, C4 col)
        {
            int i0 = m.Add(x.P(a[0], a[1], za), col), i1 = m.Add(x.P(b[0], b[1], zb), col), i2 = m.Add(x.P(c[0], c[1], zc), col), i3 = m.Add(x.P(d[0], d[1], zd), col);
            m.Tri(BwMeshData.Roofs, i0, i1, i2); m.Tri(BwMeshData.Roofs, i0, i2, i3);
            int j0 = m.Add(x.P(a[0], a[1], za), col), j1 = m.Add(x.P(b[0], b[1], zb), col), j2 = m.Add(x.P(c[0], c[1], zc), col), j3 = m.Add(x.P(d[0], d[1], zd), col);
            m.Tri(BwMeshData.Roofs, j0, j2, j1); m.Tri(BwMeshData.Roofs, j0, j3, j2);
        }
        // Axis box in the (along, out) frame of a wall: along a0..a1, out o0..o1, height z0..z1. Five faces (no bottom).
        static void Box(BwMeshData m, BwMeshKit.Xf x, float e, float n, float nx, float ny, float ax, float ay, float a0, float a1, float o0, float o1, float z0, float z1, C4 col, int sub)
        {
            var c = new[] { P(e, n, nx, ny, ax, ay, a0, o0), P(e, n, nx, ny, ax, ay, a1, o0), P(e, n, nx, ny, ax, ay, a1, o1), P(e, n, nx, ny, ax, ay, a0, o1) };
            float ccx = (c[0][0] + c[2][0]) / 2, ccy = (c[0][1] + c[2][1]) / 2;
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4; float dx = c[j][0] - c[i][0], dy = c[j][1] - c[i][1]; float l = (float)Math.Sqrt(dx * dx + dy * dy) + 1e-6f;
                float k = 0.84f + 0.16f * (-0.55f * (dy / l) - 0.6f * (-dx / l)); var cc = Shade(col, k);
                int v0 = m.Add(x.P(c[i][0], c[i][1], z0), cc), v1 = m.Add(x.P(c[j][0], c[j][1], z0), cc), v2 = m.Add(x.P(c[j][0], c[j][1], z1), cc), v3 = m.Add(x.P(c[i][0], c[i][1], z1), cc);
                float mx = (c[i][0] + c[j][0]) / 2 - ccx, my = (c[i][1] + c[j][1]) / 2 - ccy;   // outward = from the box centre to this side
                m.QuadToward(sub, v0, v1, v2, v3, mx, 0, my);
            }
            var top = Shade(col, 1.05f);
            int t0 = m.Add(x.P(c[0][0], c[0][1], z1), top), t1 = m.Add(x.P(c[1][0], c[1][1], z1), top), t2 = m.Add(x.P(c[2][0], c[2][1], z1), top), t3 = m.Add(x.P(c[3][0], c[3][1], z1), top);
            m.QuadToward(sub, t0, t1, t2, t3, 0, 1, 0);
        }
        static void Wall(BwMeshData m, BwMeshKit.Xf x, float ax, float ay, float bx, float by, float z0, float z1, C4 c, bool ccw)
        {
            int v0 = m.Add(x.P(ax, ay, z0), c), v1 = m.Add(x.P(bx, by, z0), c), v2 = m.Add(x.P(bx, by, z1), c), v3 = m.Add(x.P(ax, ay, z1), c);
            if (ccw) { m.Tri(BwMeshData.Walls, v0, v2, v1); m.Tri(BwMeshData.Walls, v0, v3, v2); }
            else { m.Tri(BwMeshData.Walls, v0, v1, v2); m.Tri(BwMeshData.Walls, v0, v2, v3); }
        }
        static void Band(BwMeshData m, BwMeshKit.Xf x, float ax, float ay, float bx, float by, float nx, float ny, float z0, float z1, C4 c)
        {
            const float o = 0.03f; ax += nx * o; ay += ny * o; bx += nx * o; by += ny * o;
            int v0 = m.Add(x.P(ax, ay, z0), c), v1 = m.Add(x.P(bx, by, z0), c), v2 = m.Add(x.P(bx, by, z1), c), v3 = m.Add(x.P(ax, ay, z1), c);
            m.QuadToward(BwMeshData.Walls, v0, v1, v2, v3, nx, 0, ny);
        }
        static C4 Shade(C4 c, float k) { return new C4((byte)Math.Min(255, c.r * k), (byte)Math.Min(255, c.g * k), (byte)Math.Min(255, c.b * k)); }
        static float Area(float[] r) { return BwMeshKit.Area(r); }

        // Oriented box of the footprint's largest roof rectangle (or the whole footprint's long-edge frame).
        static void MainBox(float[] r, out float cx, out float cy, out float ux, out float uy, out float hl, out float hs)
        {
            var rects = BwMeshKit.RoofRects(r, Math.Abs(Area(r)));
            if (rects != null)
            {
                float[] best = null; foreach (var q in rects) if (best == null || q[4] * q[5] > best[4] * best[5]) best = q;
                cx = best[0]; cy = best[1]; ux = best[2]; uy = best[3]; hl = best[4]; hs = best[5]; return;
            }
            int n = r.Length / 2; int bi = 0; float bl = 0;
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; float dx = r[2 * j] - r[2 * i], dy = r[2 * j + 1] - r[2 * i + 1]; float l = dx * dx + dy * dy; if (l > bl) { bl = l; bi = i; } }
            int bj = (bi + 1) % n; ux = r[2 * bj] - r[2 * bi]; uy = r[2 * bj + 1] - r[2 * bi + 1]; float L = (float)Math.Sqrt(ux * ux + uy * uy); ux /= L; uy /= L;
            float mu0 = float.MaxValue, mu1 = float.MinValue, mv0 = float.MaxValue, mv1 = float.MinValue;
            for (int i = 0; i < n; i++) { float u = r[2 * i] * ux + r[2 * i + 1] * uy, v = -r[2 * i] * uy + r[2 * i + 1] * ux; mu0 = Math.Min(mu0, u); mu1 = Math.Max(mu1, u); mv0 = Math.Min(mv0, v); mv1 = Math.Max(mv1, v); }
            float cu = (mu0 + mu1) / 2, cv = (mv0 + mv1) / 2; cx = cu * ux - cv * uy; cy = cu * uy + cv * ux; hl = (mu1 - mu0) / 2; hs = (mv1 - mv0) / 2;
        }

        // Front = the box side whose outward normal points at the nearest street (codes 1-8). frontDist = distance to its centreline.
        static void Front(BwTile t, float cx, float cy, float ux, float uy, out float nx, out float ny, out float dist)
        {
            float best = float.MaxValue, px = 0, py = 0;
            foreach (var r in t.Roads)
            {
                if (r.Code < 1 || r.Code > 8) continue; var p = r.Pts; int n = p.Length / 2;
                for (int i = 0; i + 1 < n; i++)
                {
                    float ax = p[2 * i], ay = p[2 * i + 1], bx = p[2 * i + 2], by = p[2 * i + 3]; float dx = bx - ax, dy = by - ay; float L2 = dx * dx + dy * dy; if (L2 < 1e-6f) continue;
                    float k = Math.Max(0, Math.Min(1, ((cx - ax) * dx + (cy - ay) * dy) / L2)); float qx = ax + dx * k, qy = ay + dy * k;
                    float d2 = (qx - cx) * (qx - cx) + (qy - cy) * (qy - cy); if (d2 < best) { best = d2; px = qx; py = qy; }
                }
            }
            dist = best < float.MaxValue ? (float)Math.Sqrt(best) : 30f;
            float tx = px - cx, ty = py - cy; if (best == float.MaxValue) { tx = 0; ty = -1; }
            // snap to the nearest of the four box normals
            float[] cands = { ux, uy, -ux, -uy, -uy, ux, uy, -ux }; float bd = -2; nx = 0; ny = -1;
            for (int i = 0; i < 4; i++) { float d = cands[2 * i] * tx + cands[2 * i + 1] * ty; if (d > bd) { bd = d; nx = cands[2 * i]; ny = cands[2 * i + 1]; } }
        }
    }
}
