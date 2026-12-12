// BluWorld national tiles: BWT1 (z16 street tiles) and BWO1 (z12 overview) decoder.
// Pure C# (no UnityEngine), safe to call from a worker thread. Must match Pipeline/world/decode.py byte for byte.
// Format spec: TILE-FORMAT-BWT1.md
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace BluWorld.World
{
    public sealed class BwBuilding
    {
        public Guid Id; public uint Seed; public float Base, Height, MinHeight, RoofHeight;
        public byte Kind, Roof, HeightSource, Tier; public string Name;
        public List<float[]> Rings = new List<float[]>();   // each ring: x0,y0,x1,y1,... metres E,N from tile centre; ring 0 = outer
    }
    public sealed class BwRoad { public byte Code; public float Width; public bool Bridge; public float[] Pts; public string Name; }
    public sealed class BwWater { public byte Kind; public List<float[]> Rings = new List<float[]>(); }
    public sealed class BwWaterLine { public float Width; public float[] Pts; }
    public struct BwTree { public float E, N; public byte Size; }

    public sealed class BwTile
    {
        public string Magic; public int Version, Z, X, Y; public double Lon0, Lat0; public float WidthM, HeightM;
        public float HMin; public int HmN; public float[] Height;      // HmN*HmN, row 0 = north edge, col 0 = west edge, absolute metres
        public int LcN; public byte[] LandCover;                      // LcN*LcN, row 0 = north
        public List<BwBuilding> Buildings = new List<BwBuilding>();
        public List<BwRoad> Roads = new List<BwRoad>();
        public List<BwWater> Water = new List<BwWater>();
        public List<BwWaterLine> WaterLines = new List<BwWaterLine>();
        public BwTree[] Trees = new BwTree[0];
        // overview only
        public float[] MassHeight; public float[] MassCover;

        const float Q = 0.02f;

        public static BwTile Decode(byte[] compressed)
        {
            byte[] raw = Inflate(compressed);
            var r = new BinaryReader(new MemoryStream(raw));
            var t = new BwTile();
            t.Magic = Encoding.ASCII.GetString(r.ReadBytes(4));
            if (t.Magic == "BWT2") return DecodeV2(raw, t);
            if (t.Magic != "BWT1" && t.Magic != "BWO1") throw new InvalidDataException("not a BluWorld tile: " + t.Magic);
            t.Version = r.ReadUInt16(); t.Z = r.ReadByte(); r.ReadByte(); t.X = (int)r.ReadUInt32(); t.Y = (int)r.ReadUInt32();
            t.Lon0 = r.ReadDouble(); t.Lat0 = r.ReadDouble(); t.WidthM = r.ReadSingle(); t.HeightM = r.ReadSingle();
            t.HMin = r.ReadSingle(); t.HmN = r.ReadUInt16(); float step = r.ReadSingle();
            t.Height = new float[t.HmN * t.HmN];
            for (int i = 0; i < t.Height.Length; i++) t.Height[i] = t.HMin + r.ReadUInt16() * step;
            t.LcN = r.ReadUInt16(); t.LandCover = r.ReadBytes(t.LcN * t.LcN);
            if (t.Magic == "BWO1")
            {
                int n = t.LcN * t.LcN; t.MassHeight = new float[n]; t.MassCover = new float[n];
                for (int i = 0; i < n; i++) t.MassHeight[i] = r.ReadByte() * 0.5f;
                for (int i = 0; i < n; i++) t.MassCover[i] = r.ReadByte() / 255f;
                uint nr = r.ReadUInt32();
                for (uint i = 0; i < nr; i++)
                {
                    var rd = new BwRoad { Code = r.ReadByte(), Width = r.ReadByte() / 10f, Name = "" };
                    rd.Pts = ReadPts(r, r.ReadUInt16(), 1f); t.Roads.Add(rd);
                }
                int nw = r.ReadUInt16();
                for (int i = 0; i < nw; i++) { var w = new BwWater { Kind = 1 }; w.Rings.Add(ReadPts(r, r.ReadUInt16(), 1f)); t.Water.Add(w); }
                return t;
            }
            uint nb = r.ReadUInt32();
            for (uint i = 0; i < nb; i++)
            {
                var b = new BwBuilding();
                b.Id = new Guid(SwapGuid(r.ReadBytes(16)));
                b.Seed = r.ReadUInt32(); b.Base = r.ReadSingle(); b.Height = r.ReadSingle(); b.MinHeight = r.ReadSingle(); b.RoofHeight = r.ReadSingle();
                b.Kind = r.ReadByte(); b.Roof = r.ReadByte(); b.HeightSource = r.ReadByte(); b.Tier = r.ReadByte();
                int rings = r.ReadByte();
                for (int k = 0; k < rings; k++) b.Rings.Add(ReadPts(r, r.ReadUInt16(), Q));
                b.Name = ReadStr(r); t.Buildings.Add(b);
            }
            uint nroads = r.ReadUInt32();
            for (uint i = 0; i < nroads; i++)
            {
                var rd = new BwRoad { Code = r.ReadByte(), Width = r.ReadByte() / 10f, Bridge = r.ReadByte() != 0 };
                rd.Pts = ReadPts(r, r.ReadUInt16(), Q); rd.Name = ReadStr(r); t.Roads.Add(rd);
            }
            int nwp = r.ReadUInt16();
            for (int i = 0; i < nwp; i++)
            {
                var w = new BwWater { Kind = r.ReadByte() }; int rings = r.ReadByte();
                for (int k = 0; k < rings; k++) w.Rings.Add(ReadPts(r, r.ReadUInt16(), Q));
                t.Water.Add(w);
            }
            int nwl = r.ReadUInt16();
            for (int i = 0; i < nwl; i++) { var wl = new BwWaterLine { Width = r.ReadByte() / 2f }; wl.Pts = ReadPts(r, r.ReadUInt16(), Q); t.WaterLines.Add(wl); }
            uint nt = r.ReadUInt32(); t.Trees = new BwTree[nt];
            for (uint i = 0; i < nt; i++) t.Trees[i] = new BwTree { E = r.ReadInt16() * Q, N = r.ReadInt16() * Q, Size = r.ReadByte() };
            if (r.BaseStream.Position != raw.Length) throw new InvalidDataException("trailing bytes in tile");
            return t;
        }

        // ---- BWT2: varints, deltas, terrain by planar prediction, no trees (ScatterTrees makes them), ids/names in .bwi ----
        static ulong UV(byte[] b, ref int o) { ulong v = 0; int s = 0; while (true) { byte c = b[o++]; v |= (ulong)(c & 0x7f) << s; s += 7; if (c < 0x80) return v; } }
        static long SV(byte[] b, ref int o) { ulong v = UV(b, ref o); return (long)(v >> 1) ^ -(long)(v & 1); }
        static float[] Pts2(byte[] b, ref int o)
        {
            int n = (int)UV(b, ref o); var p = new float[n * 2]; long x = 0, y = 0;
            for (int i = 0; i < n; i++) { x += SV(b, ref o); y += SV(b, ref o); p[2 * i] = x * 0.05f; p[2 * i + 1] = y * 0.05f; }
            return p;
        }
        static BwTile DecodeV2(byte[] b, BwTile t)
        {
            int o = 4;
            t.Version = BitConverter.ToUInt16(b, o); t.Z = b[o + 2]; t.X = (int)BitConverter.ToUInt32(b, o + 4); t.Y = (int)BitConverter.ToUInt32(b, o + 8);
            t.Lon0 = BitConverter.ToDouble(b, o + 12); t.Lat0 = BitConverter.ToDouble(b, o + 20); t.WidthM = BitConverter.ToSingle(b, o + 28); t.HeightM = BitConverter.ToSingle(b, o + 32); o += 36;
            int n = BitConverter.ToUInt16(b, o); float q = BitConverter.ToSingle(b, o + 2); int q00 = BitConverter.ToInt32(b, o + 6); o += 10;
            var Qh = new long[n * n];
            for (int i = 0; i < n * n; i++) Qh[i] = SV(b, ref o);
            Qh[0] = q00;
            for (int c = 1; c < n; c++) Qh[c] += Qh[c - 1];
            for (int r = 1; r < n; r++)
            {
                Qh[r * n] += Qh[(r - 1) * n];
                for (int c = 1; c < n; c++) Qh[r * n + c] += Qh[r * n + c - 1] + Qh[(r - 1) * n + c] - Qh[(r - 1) * n + c - 1];
            }
            t.HmN = n; t.Height = new float[n * n]; float mn = float.MaxValue;
            for (int i = 0; i < n * n; i++) { t.Height[i] = (float)(Qh[i] * (double)q); if (t.Height[i] < mn) mn = t.Height[i]; }
            t.HMin = mn;
            t.LcN = BitConverter.ToUInt16(b, o); o += 2; t.LandCover = new byte[t.LcN * t.LcN]; Buffer.BlockCopy(b, o, t.LandCover, 0, t.LandCover.Length); o += t.LandCover.Length;
            int nb = (int)UV(b, ref o);
            for (int i = 0; i < nb; i++)
            {
                var bd = new BwBuilding();
                long db = SV(b, ref o); bd.Height = UV(b, ref o) / 10f; bd.MinHeight = UV(b, ref o) / 10f;
                bd.Base = (float)((q00 + db) * (double)q) - t.HMin;
                bd.Kind = b[o]; bd.Roof = b[o + 1]; bd.HeightSource = b[o + 2]; bd.Tier = b[o + 3]; o += 4;
                int rings = (int)UV(b, ref o); for (int k = 0; k < rings; k++) bd.Rings.Add(Pts2(b, ref o));
                bd.Seed = (uint)(t.X * 73856093) ^ (uint)(t.Y * 19349663) ^ (uint)(i * 83492791); bd.Name = ""; t.Buildings.Add(bd);
            }
            int nr = (int)UV(b, ref o);
            for (int i = 0; i < nr; i++) { var rd = new BwRoad { Code = b[o], Width = b[o + 1] / 2f, Bridge = b[o + 2] != 0, Name = "" }; o += 3; rd.Pts = Pts2(b, ref o); t.Roads.Add(rd); }
            int nw = (int)UV(b, ref o);
            for (int i = 0; i < nw; i++) { var w = new BwWater { Kind = b[o++] }; int rings = (int)UV(b, ref o); for (int k = 0; k < rings; k++) w.Rings.Add(Pts2(b, ref o)); t.Water.Add(w); }
            int nl = (int)UV(b, ref o);
            for (int i = 0; i < nl; i++) { var wl = new BwWaterLine { Width = b[o++] / 2f }; wl.Pts = Pts2(b, ref o); t.WaterLines.Add(wl); }
            if (o != b.Length) throw new InvalidDataException("trailing bytes in BWT2 tile");
            t.Trees = BwTrees.Scatter(t);
            return t;
        }

        // Sidecar (.bwi): building GERS ids + names and road names; load only when something is tapped or labelled.
        public void ApplySidecar(byte[] compressed)
        {
            byte[] b = Inflate(compressed); if (Encoding.ASCII.GetString(b, 0, 4) != "BWI2") throw new InvalidDataException("not a BWI2 sidecar");
            int o = 4; int n = (int)UV(b, ref o);
            for (int i = 0; i < n && i < Buildings.Count; i++) { var g = new byte[16]; Buffer.BlockCopy(b, o + 16 * i, g, 0, 16); Buildings[i].Id = new Guid(SwapGuid(g)); }
            o += 16 * n;
            for (int i = 0; i < n; i++) { int L = b[o++]; if (i < Buildings.Count) Buildings[i].Name = Encoding.UTF8.GetString(b, o, L); o += L; }
            int nr = (int)UV(b, ref o);
            for (int i = 0; i < nr; i++) { int L = b[o++]; if (i < Roads.Count) Roads[i].Name = Encoding.UTF8.GetString(b, o, L); o += L; }
        }

        // Ground height at tile-local E,N (metres from centre), bilinear.
        public float GroundAt(float e, float n)
        {
            float u = (e / WidthM + 0.5f) * (HmN - 1), v = (0.5f - n / HeightM) * (HmN - 1);
            if (u < 0) u = 0; if (v < 0) v = 0; if (u > HmN - 1.001f) u = HmN - 1.001f; if (v > HmN - 1.001f) v = HmN - 1.001f;
            int c = (int)u, rr = (int)v; float fu = u - c, fv = v - rr;
            float a = Height[rr * HmN + c], b = Height[rr * HmN + c + 1], d = Height[(rr + 1) * HmN + c], f = Height[(rr + 1) * HmN + c + 1];
            return (a * (1 - fu) + b * fu) * (1 - fv) + (d * (1 - fu) + f * fu) * fv;
        }

        public byte LandCoverAt(float e, float n)
        {
            int c = (int)((e / WidthM + 0.5f) * LcN), rr = (int)((0.5f - n / HeightM) * LcN);
            c = Math.Max(0, Math.Min(LcN - 1, c)); rr = Math.Max(0, Math.Min(LcN - 1, rr));
            return LandCover[rr * LcN + c];
        }

        static float[] ReadPts(BinaryReader r, int n, float scale)
        {
            var p = new float[n * 2];
            for (int i = 0; i < n * 2; i++) p[i] = r.ReadInt16() * scale;
            return p;
        }
        static string ReadStr(BinaryReader r) { int n = r.ReadByte(); return n == 0 ? "" : Encoding.UTF8.GetString(r.ReadBytes(n)); }
        // The bake writes RFC 4122 byte order; System.Guid(byte[]) expects the first three fields little-endian.
        static byte[] SwapGuid(byte[] b)
        {
            var o = (byte[])b.Clone();
            Array.Reverse(o, 0, 4); Array.Reverse(o, 4, 2); Array.Reverse(o, 6, 2); return o;
        }
        static byte[] Inflate(byte[] z)
        {
            // zlib: 2-byte header, deflate stream, 4-byte adler32. DeflateStream wants the raw stream.
            using (var ms = new MemoryStream(z, 2, z.Length - 6))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            using (var o = new MemoryStream()) { ds.CopyTo(o); return o.ToArray(); }
        }

        // ---- XYZ tile maths (Web Mercator) ----
        public static void LonLatToTile(double lon, double lat, int z, out double x, out double y)
        {
            double n = Math.Pow(2, z); x = (lon + 180) / 360 * n;
            double phi = lat * Math.PI / 180; y = (1 - Math.Log(Math.Tan(phi) + 1 / Math.Cos(phi)) / Math.PI) / 2 * n;
        }
        public static void TileCenter(int x, int y, int z, out double lon, out double lat)
        {
            double n = Math.Pow(2, z);
            double lon0 = x / n * 360 - 180, lon1 = (x + 1) / n * 360 - 180;
            double lat0 = Lat(y + 1, n), lat1 = Lat(y, n);
            lon = (lon0 + lon1) / 2; lat = (lat0 + lat1) / 2;
        }
        public static void TileBounds(int x, int y, int z, out double lonW, out double latS, out double lonE, out double latN)
        {
            double n = Math.Pow(2, z); lonW = x / n * 360 - 180; lonE = (x + 1) / n * 360 - 180; latS = Lat(y + 1, n); latN = Lat(y, n);
        }
        static double Lat(double yy, double n) { return Math.Atan(Math.Sinh(Math.PI * (1 - 2 * yy / n))) * 180 / Math.PI; }
    }

    // Deterministic tree placement shared with pipeline/decode.py scatter_trees: same densities and 32-bit hash.
    public static class BwTrees
    {
        static readonly float[] Dens = Build();
        static float[] Build() { var d = new float[256]; d[2] = 0.9f; d[10] = 0.35f; d[9] = 0.3f; d[6] = 0.2f; d[3] = 0.3f; d[13] = 0.15f; d[15] = 0.2f; return d; }
        public static uint H32(params long[] k)
        {
            uint h = 2166136261;
            foreach (var v in k) { h = (h ^ (uint)(v & 0xffffffff)) * 16777619; h ^= h >> 15; h *= 2246822519; h ^= h >> 13; }
            return h;
        }
        static double U(params long[] k) { return H32(k) / 4294967296.0; }
        static bool Inside(float px, float py, float[] r)
        {
            bool c = false; int n = r.Length / 2;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float xi = r[2 * i], yi = r[2 * i + 1], xj = r[2 * j], yj = r[2 * j + 1];
                if ((yi > py) != (yj > py) && px < (xj - xi) * (py - yi) / (yj - yi) + xi) c = !c;
            }
            return c;
        }
        static float SegD2(float px, float py, float ax, float ay, float bx, float by)
        {
            float dx = bx - ax, dy = by - ay, L = dx * dx + dy * dy; float t = L < 1e-9f ? 0 : Math.Max(0, Math.Min(1, ((px - ax) * dx + (py - ay) * dy) / L));
            float ex = ax + dx * t - px, ey = ay + dy * t - py; return ex * ex + ey * ey;
        }
        public static BwTree[] Scatter(BwTile t)
        {
            var list = new List<BwTree>(); int n = t.LcN; float W = t.WidthM, H = t.HeightM;
            var bb = new List<float[]>(); foreach (var b in t.Buildings) { var r = b.Rings[0]; float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue; for (int i = 0; i < r.Length; i += 2) { x0 = Math.Min(x0, r[i]); x1 = Math.Max(x1, r[i]); y0 = Math.Min(y0, r[i + 1]); y1 = Math.Max(y1, r[i + 1]); } bb.Add(new[] { x0, y0, x1, y1 }); }
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    float d = Dens[t.LandCover[j * n + i]]; if (d <= 0) continue;
                    int k = (int)d + (U(t.X, t.Y, i, j, 0) < d - (int)d ? 1 : 0);
                    for (int m = 0; m < k; m++)
                    {
                        float e = (float)(((i + U(t.X, t.Y, i, j, m + 1, 1)) / n - 0.5) * W), nn = (float)((0.5 - (j + U(t.X, t.Y, i, j, m + 1, 2)) / n) * H);
                        bool bad = false;
                        for (int q = 0; q < t.Buildings.Count && !bad; q++) { var a = bb[q]; if (e >= a[0] && e <= a[2] && nn >= a[1] && nn <= a[3] && Inside(e, nn, t.Buildings[q].Rings[0])) bad = true; }
                        foreach (var r in t.Roads) { if (bad) break; if (r.Code >= 10 && r.Code != 20) continue; var p = r.Pts; for (int s = 0; s + 3 < p.Length; s += 2) if (SegD2(e, nn, p[s], p[s + 1], p[s + 2], p[s + 3]) < 20.25f) { bad = true; break; } }
                        foreach (var w in t.Water) { if (bad) break; if (w.Kind == 1 && Inside(e, nn, w.Rings[0])) bad = true; }
                        if (!bad) list.Add(new BwTree { E = e, N = nn, Size = (byte)(U(t.X, t.Y, i, j, m + 1, 3) * 255) });
                    }
                }
            return list.ToArray();
        }
    }

    // Local tangent frame identical to the Madison pipeline (madison_tile.py / citywide.py): E = dLon * EM, N = dLat * NM at the origin latitude.
    public struct BwFrame
    {
        public double Lon0, Lat0, H0, EM, NM;
        public static BwFrame At(double lon0, double lat0, double h0)
        {
            const double a = 6378137.0, f = 1 / 298.257223563; double e2 = f * (2 - f);
            double phi = lat0 * Math.PI / 180, D = 1 - e2 * Math.Sin(phi) * Math.Sin(phi);
            return new BwFrame { Lon0 = lon0, Lat0 = lat0, H0 = h0, EM = Math.PI / 180 * a * Math.Cos(phi) / Math.Sqrt(D), NM = Math.PI / 180 * a * (1 - e2) / Math.Pow(D, 1.5) };
        }
        public void ToEN(double lon, double lat, out double e, out double n) { e = (lon - Lon0) * EM; n = (lat - Lat0) * NM; }
        public void ToLonLat(double e, double n, out double lon, out double lat) { lon = Lon0 + e / EM; lat = Lat0 + n / NM; }
    }
}
