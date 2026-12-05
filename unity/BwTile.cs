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
        static double Lat(double yy, double n) { return Math.Atan(Math.Sinh(Math.PI * (1 - 2 * yy / n))) * 180 / Math.PI; }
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
