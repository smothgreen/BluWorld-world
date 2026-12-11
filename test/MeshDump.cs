// Headless test: decode BWT1/BWO1 tiles with the Unity reader, build meshes, dump one merged mesh for the offline renderer.
// BW_STYLES=styles/building-styles.json applies style rules (optional).
// mono MeshDump.exe <out.bin> <originLon> <originLat> <h0> <tile files...>
using System; using System.IO; using BluWorld.World;
class MeshDump {
  static void Main(string[] a) {
    var kp = Environment.GetEnvironmentVariable("BW_KIT"); if (!string.IsNullOrEmpty(kp)) BwKit.Load(File.ReadAllBytes(kp));
    var detail = Environment.GetEnvironmentVariable("BW_DETAIL") ?? "near";   // near | far | none: which detail mesh joins the shell
    var sp = Environment.GetEnvironmentVariable("BW_STYLES"); if (!string.IsNullOrEmpty(sp)) BwStyleSet.Current = BwStyleSet.Parse(File.ReadAllText(sp));
    var world = BwFrame.At(double.Parse(a[1]), double.Parse(a[2]), double.Parse(a[3]));
    using (var w = new BinaryWriter(File.Create(a[0]))) {
      long tv = 0, tt = 0, tb = 0, trees = 0; var sw = System.Diagnostics.Stopwatch.StartNew();
      for (int k = 4; k < a.Length; k++) {
        var t = BwTile.Decode(File.ReadAllBytes(a[k])); var m = BwMeshKit.Build(t, world);
        var d = detail == "near" ? m.Near : detail == "far" ? m.Far : null;
        if (d != null) { int b0 = m.V.Count; for (int i = 0; i < d.V.Count; i++) m.Add(d.V[i], d.C[i]); for (int s2 = 0; s2 < BwMeshData.SubCount; s2++) foreach (var i in d.T[s2]) m.T[s2].Add(b0 + i); }
        w.Write(m.V.Count); foreach (var v in m.V) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        foreach (var c in m.C) { w.Write(c.r); w.Write(c.g); w.Write(c.b); }
        int nt = 0; foreach (var l in m.T) nt += l.Count; w.Write(nt / 3);
        for (int s = 0; s < BwMeshData.SubCount; s++) foreach (var i in m.T[s]) w.Write(i);
        w.Write(m.TreePos.Count); for (int i = 0; i < m.TreePos.Count; i++) { w.Write(m.TreePos[i].x); w.Write(m.TreePos[i].y); w.Write(m.TreePos[i].z); w.Write(m.TreeScale[i] + (i < m.TreeKind.Count ? 10f * (1 + m.TreeKind[i]) : 0f)); }
        tv += m.V.Count; tt += nt / 3; tb += t.Buildings.Count; trees += m.TreePos.Count;
        if (a.Length < 12) Console.WriteLine("{0} z{1} {2},{3} buildings {4} roads {5} water {6}+{7} trees {8} -> verts {9} tris {10}", Path.GetFileName(a[k]), t.Z, t.X, t.Y, t.Buildings.Count, t.Roads.Count, t.Water.Count, t.WaterLines.Count, t.Trees.Length, m.V.Count, nt / 3);
      }
      Console.WriteLine("tiles {0} buildings {1} verts {2} tris {3} trees {4} in {5} ms", a.Length - 4, tb, tv, tt, trees, sw.ElapsedMilliseconds);
    }
  }
}
