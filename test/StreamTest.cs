// Headless streaming test: runs the real BwWorldStreamer (against test/UnityStub.cs) on a tile host, measuring time to ground,
// bytes fetched, cache reuse on relaunch, offline behaviour, a cross-country jump and the altitude levels.
// mono StreamTest.exe <baseUrl> <pack.bwp> <cacheDir>
using System; using System.Diagnostics; using System.IO; using System.Reflection; using System.Threading;
using BluWorld.World; using UnityEngine;
class StreamTest {
  static MethodInfo upd = typeof(BwWorldStreamer).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance);
  static MethodInfo awk = typeof(BwWorldStreamer).GetMethod("Awake", BindingFlags.NonPublic | BindingFlags.Instance);
  static Stopwatch clock = Stopwatch.StartNew();
  static BwWorldStreamer Make(string url, string pack, string cache, Transform t) {
    Application.temporaryCachePath = cache;
    var s = new BwWorldStreamer { tileBaseUrl = url, fallbackPack = pack, target = t, floatingOriginDistance = 2000, maxCommitsPerFrame = 4 };
    awk.Invoke(s, null); return s;
  }
  // run frames until `done` holds or timeout; returns ms
  static double Run(BwWorldStreamer s, Func<bool> done, double timeoutMs = 20000) {
    var sw = Stopwatch.StartNew();
    while (sw.Elapsed.TotalMilliseconds < timeoutMs) {
      Time.realtimeSinceStartup = (float)clock.Elapsed.TotalSeconds; upd.Invoke(s, null);
      if (done()) return sw.Elapsed.TotalMilliseconds; Thread.Sleep(4);
    }
    return -1;
  }
  static void Report(string tag, BwWorldStreamer s, double ms) {
    var src = s.Source;
    Console.WriteLine("{0,-38} {1,8} ms  street {2,2} overview {3,2} regional/national {4,2}  fetches {5,3} ({6,7:F0} KB) cache hits {7,3} pack {8,3} 404 {9,3} fail {10,2}  hag {11,7:F0} m",
      tag, ms < 0 ? "TIMEOUT" : ms.ToString("F0"), s.LoadedStreet, s.LoadedOverview, s.LoadedRegional, src.Fetches, src.FetchBytes / 1024.0, src.CacheHits, src.PackHits, src.Misses, src.Failures, s.HeightAboveGround);
  }
  static void Main(string[] a) {
    string url = a[0], pack = a[1], cacheRoot = a[2], hostRoot = a.Length > 3 ? a[3] : null;
    double capLon = -89.3841, capLat = 43.0747;   // Wisconsin State Capitol (the streamer's frame origin is the Terrace)
    var t = new Transform();
    // 1. cold start at the Capitol, standing height
    var s = Make(url, pack, cacheRoot + "/a", t); s.JumpTo(capLon, capLat); t.position = new Vector3(0, 2, 0);
    Report("cold: coarse ground under you", s, Run(s, () => s.LoadedRegional > 0));
    Report("cold: overview under you", s, Run(s, () => s.LoadedOverview > 0));
    Vector3 g0; if (s.LonLatToWorld(capLon, capLat, 1.7f, out g0)) t.position = g0;   // stand on the ground once it is known
    Report("cold: street ring (20 of 25 on this host)", s, Run(s, () => s.LoadedStreet >= 20));
    Report("cold: settled", s, Run(s, () => false, 2500));
    float gy; bool gok = s.TryGroundY(capLon, capLat, out gy); Console.WriteLine("ground under Capitol: {0} y={1:F1} (abs {2:F1} m)", gok, gy, gy + 261.526);
    // 2. relaunch with the same cache: no network for what was seen
    var s2 = Make(url, pack, cacheRoot + "/a", t); s2.JumpTo(capLon, capLat); t.position = g0;
    Report("relaunch (warm cache): street ring", s2, Run(s2, () => s2.LoadedStreet >= 20));
    // 3. offline, fresh install: pack keeps the ground, tiles retry
    if (hostRoot != null) File.WriteAllText(Path.Combine(hostRoot, ".offline"), "");
    var s3 = Make(url, pack, cacheRoot + "/b", t); s3.JumpTo(capLon, capLat); t.position = new Vector3(0, 2, 0);
    Report("offline, empty cache: coarse ground", s3, Run(s3, () => s3.LoadedRegional > 0));
    Report("offline, empty cache: after 2 s", s3, Run(s3, () => false, 2000));
    var s4 = Make(url, pack, cacheRoot + "/a", t); s4.JumpTo(capLon, capLat); t.position = g0;
    Report("offline, warm cache: street ring", s4, Run(s4, () => s4.LoadedStreet >= 20));
    if (hostRoot != null) File.Delete(Path.Combine(hostRoot, ".offline"));
    // 4. jump 190 km to Green Bay (overview-only on this test host): z12 by range reads, z16 404s
    s.JumpTo(-88.0198, 44.5192); t.position = new Vector3(0, 2, 0);
    Report("jump to Green Bay: overview under you", s, Run(s, () => s.LoadedOverview >= 9));
    Report("jump to Green Bay: settled", s, Run(s, () => false, 2500));
    // 5. fly up to 250 km: street and overview unload, national shows
    t.position = new Vector3(0, 250000, 0);
    Report("altitude 250 km", s, Run(s, () => false, 1500));
    // 6. floating origin: walk 2.5 km east, the frame re-anchors under you
    t.position = new Vector3(0, 2, 0); Run(s, () => false, 300); double lon0 = s.OriginLon;
    t.position = new Vector3(2500, 2, 0); Run(s, () => false, 300);
    double lon, lat; s.WorldToLonLat(t.position, out lon, out lat);
    Console.WriteLine("floating origin: origin lon {0:F5} -> {1:F5}, target now ({2:F1}, {3:F1}) at {4:F5},{5:F5}", lon0, s.OriginLon, t.position.x, t.position.z, lon, lat);
  }
}
