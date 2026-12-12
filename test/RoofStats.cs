// Headless check: how many buildings get pitched roofs, and why the rest stay flat.
// mono RoofStats.exe <tile files...>
using System; using System.IO; using System.Collections.Generic; using BluWorld.World;
class RoofStats {
  static void Main(string[] a) {
    var why = new Dictionary<string, int>(); int total = 0;
    Action<string> add = k => { int v; why.TryGetValue(k, out v); why[k] = v + 1; };
    foreach (var p in a) {
      var t = BwTile.Decode(File.ReadAllBytes(p));
      foreach (var b in t.Buildings) {
        total++; if (b.Rings.Count == 0) { add("no ring"); continue; }
        float area = Math.Abs(BwMeshKit.Area(b.Rings[0])); bool hip;
        if (b.Rings.Count > 1) { add("courtyard"); continue; }
        if (!BwMeshKit.WantsPitch(b, area, out hip)) { add("flat by rule kind " + b.Kind); continue; }
        var r = BwMeshKit.RoofRects(b.Rings[0], area);
        if (r == null) add("pitched wanted, shape rejected (" + (b.Rings[0].Length / 2) + " pts)"); else add("pitched " + r.Count + " rect");
      }
    }
    Console.WriteLine("buildings " + total);
    var keys = new List<string>(why.Keys); keys.Sort((x, y) => why[y].CompareTo(why[x]));
    foreach (var k in keys) Console.WriteLine("{0,6}  {1}", why[k], k);
  }
}
