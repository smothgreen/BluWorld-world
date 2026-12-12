// Headless: memory of street tiles the way the streamer holds them, old path vs new path, plus a zero-normal check.
// Old: Vector3 pos + Vector3 normal + Color32 (28 B/vert) + 32-bit indices, CPU copy kept (x2), shell + all near + all far on GPU.
// New: BwGpuPack 20 B/vert, 16-bit indices when possible, GPU only (no CPU copy), shell + far on GPU, near packed in RAM and on
// the GPU only for chunks within detailRadius of the camera.
// mono PackStats.exe <originLon> <originLat> <camLon> <camLat> <detailRadius> <tile files...>
using System; using System.IO; using BluWorld.World;
class PackStats {
  static long OldBytes(BwMeshData m) { if (m == null) return 0; long v = m.V.Count, i = 0; foreach (var l in m.T) i += l.Count; return 2 * (v * 28 + i * 4); }
  static void Main(string[] a) {
    BwKit.Load(File.ReadAllBytes(Environment.GetEnvironmentVariable("BW_KIT")));
    var world = BwFrame.At(double.Parse(a[0]), double.Parse(a[1]), 0); double ce, cn; world.ToEN(double.Parse(a[2]), double.Parse(a[3]), out ce, out cn); float R = float.Parse(a[4]);
    long oldShell = 0, oldNear = 0, oldFar = 0, newShell = 0, newFar = 0, newNearRam = 0, newNearGpu = 0, zero = 0, verts = 0, nearChunks = 0, chunks = 0; double packMs = 0;
    for (int k = 5; k < a.Length; k++) {
      var t = BwTile.Decode(File.ReadAllBytes(a[k])); var m = BwMeshKit.Build(t, world);
      oldShell += OldBytes(m); oldNear += OldBytes(m.Near); oldFar += OldBytes(m.Far);
      var sw = System.Diagnostics.Stopwatch.StartNew();
      var sh = BwGpuPack.Pack(m, 0); newShell += sh.Bytes;
      foreach (var v in sh.V) { verts++; if (v.nx == 0 && v.ny == 0 && v.nz == 0) zero++; }
      float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
      foreach (var q in m.V) { minX = Math.Min(minX, q.x); maxX = Math.Max(maxX, q.x); minZ = Math.Min(minZ, q.z); maxZ = Math.Max(maxZ, q.z); }
      float cw = (maxX - minX) / 4, cd = (maxZ - minZ) / 4;
      var np = BwGpuPack.Split(m.Near, minX, minZ, cw, cd, 4); var fp = BwGpuPack.Split(m.Far, minX, minZ, cw, cd, 4);
      for (int i = 0; i < 16; i++) {
        var pn = BwGpuPack.Pack(np[i], 0); var pf = BwGpuPack.Pack(fp[i], 0);
        if (pn != null) { foreach (var v in pn.V) { verts++; if (v.nx == 0 && v.ny == 0 && v.nz == 0) zero++; } }
        if (pf != null) newFar += pf.Bytes; if (pn == null) continue; newNearRam += pn.Bytes; chunks++;
        float x = minX + cw * (i % 4 + 0.5f), z = minZ + cd * (i / 4 + 0.5f);
        if ((x - ce) * (x - ce) + (z - cn) * (z - cn) < (R + 60) * (R + 60)) { newNearGpu += pn.Bytes; nearChunks++; }
      }
      packMs += sw.Elapsed.TotalMilliseconds;
    }
    Func<long, string> MB = b => (b / 1048576.0).ToString("F1") + " MB";
    Console.WriteLine("tiles {0}", a.Length - 5);
    Console.WriteLine("OLD  shell {0} near {1} far {2} total {3}", MB(oldShell), MB(oldNear), MB(oldFar), MB(oldShell + oldNear + oldFar));
    Console.WriteLine("NEW  shell {0} far {1} near-on-GPU {2} ({3}/{4} chunks) near-packed-RAM {5} total {6}", MB(newShell), MB(newFar), MB(newNearGpu), nearChunks, chunks, MB(newNearRam), MB(newShell + newFar + newNearGpu + newNearRam));
    Console.WriteLine("zero normals {0} of {1} verts; pack time {2:F0} ms total", zero, verts, packMs);
  }
}
