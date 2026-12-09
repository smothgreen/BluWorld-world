// Cold start at named spots against a real tile host: time to coarse ground (pack), overview under you, and the settled
// street ring, with bytes fetched. Each spot gets an empty cache, like a fresh install.
// mono SpotTest.exe <baseUrl> <pack.bwp> <cacheRoot> name:lon:lat [...]
using System; using System.Diagnostics; using System.Reflection; using System.Threading;
using BluWorld.World; using UnityEngine;
class SpotTest {
  static MethodInfo upd = typeof(BwWorldStreamer).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance);
  static MethodInfo awk = typeof(BwWorldStreamer).GetMethod("Awake", BindingFlags.NonPublic | BindingFlags.Instance);
  static Stopwatch clock = Stopwatch.StartNew();
  static double Run(BwWorldStreamer s, Func<bool> done, double timeoutMs) {
    var sw = Stopwatch.StartNew();
    while (sw.Elapsed.TotalMilliseconds < timeoutMs) { Time.realtimeSinceStartup = (float)clock.Elapsed.TotalSeconds; upd.Invoke(s, null); if (done()) return sw.Elapsed.TotalMilliseconds; Thread.Sleep(4); }
    return -1;
  }
  static string Ms(double v) { return v < 0 ? "timeout" : v.ToString("F0") + " ms"; }
  static void Main(string[] a) {
    for (int i = 3; i < a.Length; i++) {
      var f = a[i].Split(':'); string name = f[0]; double lon = double.Parse(f[1]), lat = double.Parse(f[2]);
      Application.temporaryCachePath = a[2] + "/" + name;
      var t = new Transform();
      var s = new BwWorldStreamer { tileBaseUrl = a[0], fallbackPack = a[1], target = t, floatingOriginDistance = 2000, maxCommitsPerFrame = 4, maxWorkers = 6 };
      awk.Invoke(s, null); s.JumpTo(lon, lat); t.position = new Vector3(0, 2, 0);
      var total = Stopwatch.StartNew();
      double tGround = Run(s, () => s.LoadedRegional > 0, 5000);
      float gy; double tOv = Run(s, () => s.TryGroundY(lon, lat, out gy) && s.LoadedOverview > 0, 20000);
      Vector3 p; if (s.LonLatToWorld(lon, lat, 1.7f, out p)) t.position = p;
      double tStreet = Run(s, () => s.LoadedStreet > 0, 20000);
      double tSettled = Run(s, () => s.Pending == 0 && total.ElapsedMilliseconds > 500, 30000);
      var src = s.Source;
      Console.WriteLine("{0,-12} ground {1,8}  overview {2,8}  first street {3,8}  settled {4,8} (total {5} ms)  street {6,2} ov {7,2} coarse {8,2}  fetches {9,3} {10,6:F0} KB  404 {11,3} fail {12}",
        name, Ms(tGround), Ms(tOv), Ms(tStreet), Ms(tSettled), total.ElapsedMilliseconds, s.LoadedStreet, s.LoadedOverview, s.LoadedRegional, src.Fetches, src.FetchBytes / 1024.0, src.Misses, src.Failures);
    }
  }
}
