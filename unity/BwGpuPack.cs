// GPU-ready packing of BwMeshData, done on the worker thread so the main thread only copies buffers.
// Pure C# (no UnityEngine). Memory per vertex: 20 bytes (position float3, normal snorm8x4, colour unorm8x4) instead of
// 28+ for Vector3/Vector3/Color32, 16-bit indices whenever a mesh has <= 65535 vertices, and normals computed here
// (area-weighted, same convention as Unity's RecalculateNormals: n = cross(b - a, c - a)) so no RecalculateNormals runs
// on the main thread. The streamer uploads these with MarkNoLongerReadable, so no CPU copy of a tile mesh stays resident.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace BluWorld.World
{
    [StructLayout(LayoutKind.Sequential)]
    public struct BwVtx { public float x, y, z; public sbyte nx, ny, nz, nw; public byte r, g, b, a; }

    public sealed class BwPacked
    {
        public BwVtx[] V; public int VCount;
        public ushort[] I16; public int[] I32; public int ICount;
        public int[] SubStart, SubCount, SubSlot;   // per used submesh: index range and material slot (BwMeshData.Ground..Water)
        public float MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
        public bool Wide { get { return I32 != null; } }
        public long Bytes { get { return (long)VCount * 20 + (long)ICount * (Wide ? 4 : 2); } }
    }

    public static class BwGpuPack
    {
        /// Largest channel allowed on wall and roof vertex colours. Golden-hour sun x near-white albedo clips to pure white in
        /// real Unity lighting (see the raw-untinted engine captures), so light paints are scaled down to this before upload.
        public static byte MaxWallChannel = 206;

        public static BwPacked Pack(BwMeshData m, float drop)
        {
            if (m == null || m.V.Count == 0) return null;
            int n = m.V.Count, used = 0, ni = 0;
            for (int s = 0; s < BwMeshData.SubCount; s++) if (m.T[s].Count > 0) { used++; ni += m.T[s].Count; }
            if (used == 0) return null;
            var nx = new float[n]; var ny = new float[n]; var nz = new float[n]; var clamp = new bool[n];
            for (int s = 0; s < BwMeshData.SubCount; s++)
            {
                var T = m.T[s]; bool cl = s == BwMeshData.Walls || s == BwMeshData.Roofs;
                for (int i = 0; i + 2 < T.Count; i += 3)
                {
                    int a = T[i], b = T[i + 1], c = T[i + 2]; var A = m.V[a]; var B = m.V[b]; var C = m.V[c];
                    float ux = B.x - A.x, uy = B.y - A.y, uz = B.z - A.z, vx = C.x - A.x, vy = C.y - A.y, vz = C.z - A.z;
                    float cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
                    nx[a] += cx; ny[a] += cy; nz[a] += cz; nx[b] += cx; ny[b] += cy; nz[b] += cz; nx[c] += cx; ny[c] += cy; nz[c] += cz;
                    if (cl) { clamp[a] = true; clamp[b] = true; clamp[c] = true; }
                }
            }
            var p = new BwPacked { V = new BwVtx[n], VCount = n, ICount = ni, SubStart = new int[used], SubCount = new int[used], SubSlot = new int[used] };
            float x0 = float.MaxValue, y0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue, z1 = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                var q = m.V[i]; float y = q.y + drop; var c = m.C[i];
                float l = (float)Math.Sqrt(nx[i] * nx[i] + ny[i] * ny[i] + nz[i] * nz[i]);
                float fx = 0, fy = 1, fz = 0; if (l > 1e-12f) { fx = nx[i] / l; fy = ny[i] / l; fz = nz[i] / l; }
                byte r = c.r, g = c.g, b = c.b;
                if (clamp[i]) { int mx = Math.Max(r, Math.Max(g, b)); if (mx > MaxWallChannel) { float k = MaxWallChannel / (float)mx; r = (byte)(r * k); g = (byte)(g * k); b = (byte)(b * k); } }
                p.V[i] = new BwVtx { x = q.x, y = y, z = q.z, nx = S8(fx), ny = S8(fy), nz = S8(fz), nw = 0, r = r, g = g, b = b, a = 255 };
                if (q.x < x0) x0 = q.x; if (q.x > x1) x1 = q.x; if (y < y0) y0 = y; if (y > y1) y1 = y; if (q.z < z0) z0 = q.z; if (q.z > z1) z1 = q.z;
            }
            p.MinX = x0; p.MinY = y0; p.MinZ = z0; p.MaxX = x1; p.MaxY = y1; p.MaxZ = z1;
            bool wide = n > 65535; if (wide) p.I32 = new int[ni]; else p.I16 = new ushort[ni];
            int o = 0, k2 = 0;
            for (int s = 0; s < BwMeshData.SubCount; s++)
            {
                var T = m.T[s]; if (T.Count == 0) continue;
                p.SubStart[k2] = o; p.SubCount[k2] = T.Count; p.SubSlot[k2] = s; k2++;
                if (wide) for (int i = 0; i < T.Count; i++) p.I32[o++] = T[i];
                else for (int i = 0; i < T.Count; i++) p.I16[o++] = (ushort)T[i];
            }
            return p;
        }
        static sbyte S8(float v) { int i = (int)Math.Round(v * 127f); return (sbyte)(i < -127 ? -127 : i > 127 ? 127 : i); }

        /// Split a detail mesh into G x G chunks over [minX, minX + G*cw] x [minZ, minZ + G*cd] (by first vertex of each triangle).
        public static BwMeshData[] Split(BwMeshData d, float minX, float minZ, float cw, float cd, int G)
        {
            var parts = new BwMeshData[G * G]; var maps = new Dictionary<int, int>[G * G]; if (d == null) return parts;
            for (int s = 0; s < BwMeshData.SubCount; s++)
            {
                var T = d.T[s];
                for (int i = 0; i + 2 < T.Count; i += 3)
                {
                    var a = d.V[T[i]]; int cx = Math.Max(0, Math.Min(G - 1, (int)((a.x - minX) / cw))), cz = Math.Max(0, Math.Min(G - 1, (int)((a.z - minZ) / cd))); int k = cz * G + cx;
                    if (parts[k] == null) { parts[k] = new BwMeshData(); maps[k] = new Dictionary<int, int>(); }
                    var p = parts[k]; var mp = maps[k];
                    for (int j = 0; j < 3; j++) { int vi = T[i + j], nv; if (!mp.TryGetValue(vi, out nv)) { nv = p.Add(d.V[vi], d.C[vi]); mp[vi] = nv; } p.T[s].Add(nv); }
                }
            }
            return parts;
        }
    }
}
