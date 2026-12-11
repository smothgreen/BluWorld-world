// Where tiles come from on the phone: the in-app fallback pack (z8 regional, z5 national), an on-disk cache, and the public
// read-only tile host (Cloudflare R2). Pure C# (no UnityEngine) so it runs on worker threads and in headless tests.
//
// Host layout (pipeline/bundle_r2.py, lod_upload.py), relative to baseUrl (e.g. https://pub-xxxx.r2.dev/us/v2):
//   12/X/Y.bwb      BWB1 bundle: every z16 street tile under z12 tile X,Y plus the z12 overview (50-400 KB)
//   8/x/y.bwo, 5/x/y.bwo   regional / national levels (also in the app pack, so normally never fetched)
// Street tiles: fetch the whole bundle once, then serve its 256 tiles from it.
// Overview-only rings (far away): two HTTP range reads (index, then the overview blob), so the far ring costs ~10-40 KB a tile.
// A missing object (404) means "nothing baked here" (ocean, outside the US) and is remembered for the session.
// Network failures are not remembered: the caller gets Result.Retry and asks again later; cached data keeps working offline.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace BluWorld.World
{
    public interface IBwFetcher
    {
        /// GET url (optionally bytes [from, to] inclusive). Returns the body, or null on 404. Throws on network/server errors.
        Task<byte[]> Get(string url, long from, long to, CancellationToken ct);
    }

    public sealed class BwHttpFetcher : IBwFetcher
    {
        static readonly HttpClient Http = Make();
        static HttpClient Make()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("BluWorldMap/1");
            return h;
        }
        public async Task<byte[]> Get(string url, long from, long to, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (from >= 0) req.Headers.Range = new RangeHeaderValue(from, to);
                using (var res = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false))
                {
                    if (res.StatusCode == HttpStatusCode.NotFound) return null;
                    if (from >= 0 && res.StatusCode == HttpStatusCode.OK)
                    {   // server ignored the range: slice it ourselves
                        var all = await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (from >= all.Length) return new byte[0];
                        int n = (int)Math.Min(to, all.Length - 1) - (int)from + 1; var b = new byte[n]; Buffer.BlockCopy(all, (int)from, b, 0, n); return b;
                    }
                    if (!res.IsSuccessStatusCode) throw new IOException("HTTP " + (int)res.StatusCode + " for " + url);
                    return await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
            }
        }
    }

    /// Byte-capped LRU cache of immutable objects on disk (one file per key). Thread safe.
    public sealed class BwDiskCache
    {
        readonly string root; public readonly long CapBytes;
        readonly object gate = new object();
        readonly Dictionary<string, LinkedListNode<Item>> map = new Dictionary<string, LinkedListNode<Item>>();
        readonly LinkedList<Item> lru = new LinkedList<Item>();   // first = most recent
        long bytes;
        class Item { public string Key; public long Size; }
        public long Bytes { get { lock (gate) return bytes; } }
        public int Count { get { lock (gate) return map.Count; } }

        public BwDiskCache(string root, long capBytes)
        {
            this.root = root; CapBytes = capBytes; Directory.CreateDirectory(root);
            var files = new List<FileInfo>(new DirectoryInfo(root).GetFiles("*", SearchOption.TopDirectoryOnly));
            files.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            foreach (var f in files)
            {
                if (f.Name.EndsWith(".tmp")) { TryDelete(f.FullName); continue; }
                var it = new Item { Key = f.Name, Size = f.Length }; map[f.Name] = lru.AddLast(it); bytes += f.Length;
            }
            Trim();
        }

        static string Safe(string key) { return key.Replace('/', '_'); }

        public byte[] Get(string key)
        {
            string k = Safe(key); string p = Path.Combine(root, k);
            lock (gate)
            {
                LinkedListNode<Item> node; if (!map.TryGetValue(k, out node)) return null;
                lru.Remove(node); lru.AddFirst(node);
            }
            try { var b = File.ReadAllBytes(p); try { File.SetLastWriteTimeUtc(p, DateTime.UtcNow); } catch { } return b; }
            catch (IOException) { Forget(k); return null; }
        }

        public void Put(string key, byte[] data)
        {
            string k = Safe(key); string p = Path.Combine(root, k), tmp = p + "." + Thread.CurrentThread.ManagedThreadId + ".tmp";
            try { File.WriteAllBytes(tmp, data); if (File.Exists(p)) File.Delete(p); File.Move(tmp, p); }
            catch (IOException) { TryDelete(tmp); return; }   // disk full or a racing writer: the cache is best effort
            lock (gate)
            {
                LinkedListNode<Item> old; if (map.TryGetValue(k, out old)) { bytes -= old.Value.Size; lru.Remove(old); }
                var it = new Item { Key = k, Size = data.Length }; map[k] = lru.AddFirst(it); bytes += data.Length;
            }
            Trim();
        }

        void Forget(string k) { lock (gate) { LinkedListNode<Item> n; if (map.TryGetValue(k, out n)) { bytes -= n.Value.Size; lru.Remove(n); map.Remove(k); } } }

        void Trim()
        {
            var evict = new List<string>();
            lock (gate)
                while (bytes > CapBytes && lru.Last != null)
                {
                    var it = lru.Last.Value; lru.RemoveLast(); map.Remove(it.Key); bytes -= it.Size; evict.Add(it.Key);
                }
            foreach (var k in evict) TryDelete(Path.Combine(root, k));
        }

        static void TryDelete(string p) { try { File.Delete(p); } catch { } }
    }

    public sealed class BwTileSource
    {
        public enum Status { Ok, Empty, Retry }
        public struct Result { public Status Status; public byte[] Data; public string Error; }

        /// Base URL of the tile set on the host, no trailing slash. Null/empty = offline (pack + cache + localRoot only).
        public readonly string BaseUrl;
        /// Optional folder of loose tiles (16/x/y.bwt, 12/x/y.bwo): the old StreamingAssets layout, for editor tests.
        public readonly string LocalRoot;
        readonly BwPack pack;
        readonly BwDiskCache cache;
        readonly IBwFetcher fetcher;
        readonly object gate = new object();
        readonly Dictionary<string, Task<byte[]>> inflight = new Dictionary<string, Task<byte[]>>();
        readonly HashSet<string> missing = new HashSet<string>();
        readonly LinkedList<KeyValuePair<string, BwBundle>> recent = new LinkedList<KeyValuePair<string, BwBundle>>();
        const int RecentBundles = 6;

        // counters for the HUD / proof logs
        public int Fetches, FetchBytes, CacheHits, PackHits, Misses, Failures;

        public BwTileSource(string baseUrl, BwPack pack, BwDiskCache cache, IBwFetcher fetcher = null, string localRoot = null)
        {
            BaseUrl = string.IsNullOrEmpty(baseUrl) ? null : baseUrl.TrimEnd('/');
            this.pack = pack; this.cache = cache; this.fetcher = fetcher ?? new BwHttpFetcher(); LocalRoot = localRoot;
        }

        public bool HasPackLevel(int z) { return pack != null && pack.Levels.Contains(z); }

        public async Task<Result> GetTile(int z, int x, int y, CancellationToken ct)
        {
            try
            {
                if (LocalRoot != null)
                {
                    string p = Path.Combine(LocalRoot, z.ToString(), x.ToString(), y + (z == 16 ? ".bwt" : ".bwo"));
                    if (File.Exists(p)) return Ok(File.ReadAllBytes(p));
                }
                if (z < 12)
                {
                    if (pack != null) { var b = pack.Get(z, x, y); if (b != null) { Interlocked.Increment(ref PackHits); return Ok(b); } }
                    // not in the pack (a partial pack, e.g. Alaska z8 left out): ask the host; a 404 is remembered for the session
                    var d = await Object(z + "/" + x + "/" + y + ".bwo", -1, -1, ct).ConfigureAwait(false);
                    return d == null ? Empty() : Ok(d);
                }
                if (z == 12)
                {
                    var bun = Recent(x + "/" + y);
                    if (bun != null) return OkOrEmpty(bun.OverviewTile());
                    string okey = "12/" + x + "/" + y + ".bwo";
                    var c = cache != null ? cache.Get(okey) : null;
                    if (c != null) { Interlocked.Increment(ref CacheHits); return Ok(c); }
                    var whole = cache != null ? cache.Get("12/" + x + "/" + y + ".bwb") : null;
                    if (whole != null) { Interlocked.Increment(ref CacheHits); var wb = Remember(x + "/" + y, BwBundle.Parse(whole)); return OkOrEmpty(wb.OverviewTile()); }
                    var ov = await OverviewByRange(x, y, ct).ConfigureAwait(false);
                    if (ov == null) return Empty();
                    if (cache != null) cache.Put(okey, ov);
                    return Ok(ov);
                }
                if (z == 16)
                {
                    var b = await Bundle(x >> 4, y >> 4, ct).ConfigureAwait(false);
                    return b == null ? Empty() : OkOrEmpty(b.StreetTile(x, y));
                }
                return Empty();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Interlocked.Increment(ref Failures); return new Result { Status = Status.Retry, Error = ex.Message }; }
        }

        /// The name/id sidecar for a street tile (tap -> GERS id). Same caching rules; null when none.
        public async Task<byte[]> GetSidecar(int x16, int y16, CancellationToken ct)
        {
            int X = x16 >> 4, Y = y16 >> 4; string key = "12/" + X + "/" + Y + ".bwib";
            var data = cache != null ? cache.Get(key) : null;
            if (data == null) { data = await Object(key, -1, -1, ct).ConfigureAwait(false); if (data != null && cache != null) cache.Put(key, data); }
            return data == null ? null : BwBundle.Parse(data).Get(BwBundle.Sidecar, x16 & 15, y16 & 15);
        }

        async Task<BwBundle> Bundle(int X, int Y, CancellationToken ct)
        {
            string id = X + "/" + Y; var r = Recent(id); if (r != null) return r;
            string key = "12/" + id + ".bwb";
            var data = cache != null ? cache.Get(key) : null;
            if (data != null) Interlocked.Increment(ref CacheHits);
            else
            {
                data = await Object(key, -1, -1, ct).ConfigureAwait(false);
                if (data == null) return null;
                if (cache != null) cache.Put(key, data);
            }
            return Remember(id, BwBundle.Parse(data));
        }

        async Task<byte[]> OverviewByRange(int X, int Y, CancellationToken ct)
        {
            string key = "12/" + X + "/" + Y + ".bwb";
            var head = await Object(key, 0, 4095, ct).ConfigureAwait(false);   // 4 KB holds the index of bundles up to 371 entries
            if (head == null) return null;
            int need = BwBundle.IndexBytes(head);
            if (need < 0) throw new InvalidDataException("not a bundle: " + key);
            if (need > head.Length) head = await Object(key, 0, need - 1, ct).ConfigureAwait(false);
            foreach (var e in BwBundle.ParseIndex(head))
                if (e.Kind == BwBundle.Overview)
                {
                    var b = await Object(key, e.Offset, e.Offset + e.Length - 1, ct).ConfigureAwait(false);
                    if (b == null || b.Length != e.Length) throw new IOException("short overview read: " + key);
                    return b;
                }
            return null;
        }

        /// One network object, deduplicated across concurrent callers; 404s remembered for the session.
        Task<byte[]> Object(string key, long from, long to, CancellationToken ct)
        {
            if (BaseUrl == null) return Task.FromResult<byte[]>(null);
            string id = from >= 0 ? key + "#" + from + "-" + to : key;
            lock (gate)
            {
                if (missing.Contains(key)) return Task.FromResult<byte[]>(null);
                Task<byte[]> t; if (inflight.TryGetValue(id, out t)) return t;
                t = FetchOne(key, id, from, to, ct); inflight[id] = t; return t;
            }
        }

        async Task<byte[]> FetchOne(string key, string id, long from, long to, CancellationToken ct)
        {
            try
            {
                Interlocked.Increment(ref Fetches);
                var b = await fetcher.Get(BaseUrl + "/" + key, from, to, ct).ConfigureAwait(false);
                if (b == null) { lock (gate) missing.Add(key); Interlocked.Increment(ref Misses); }
                else Interlocked.Add(ref FetchBytes, b.Length);
                return b;
            }
            finally { lock (gate) inflight.Remove(id); }
        }

        BwBundle Recent(string id)
        {
            lock (gate)
                for (var n = recent.First; n != null; n = n.Next)
                    if (n.Value.Key == id) { recent.Remove(n); recent.AddFirst(n); return n.Value.Value; }
            return null;
        }
        BwBundle Remember(string id, BwBundle b)
        {
            lock (gate) { recent.AddFirst(new KeyValuePair<string, BwBundle>(id, b)); while (recent.Count > RecentBundles) recent.RemoveLast(); }
            return b;
        }

        static Result Ok(byte[] b) { return new Result { Status = Status.Ok, Data = b }; }
        static Result Empty() { return new Result { Status = Status.Empty }; }
        static Result OkOrEmpty(byte[] b) { return b == null ? Empty() : Ok(b); }
    }
}
