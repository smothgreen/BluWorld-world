// BWB1 bundles (one per z12 tile on the tile host) and BWP1 packs (the in-app regional/national fallback levels).
// Pure C# (no UnityEngine) so it runs on worker threads and in headless tests.
//
// BWB1, little endian (pipeline/bundle_r2.py): b'BWB1', u16 count, count x (u8 kind, u8 dx, u8 dy, u32 offset, u32 length), blobs.
//   kind 1 = street tile .bwt (z16 x = 16*X + dx, y = 16*Y + dy), 2 = overview .bwo (z12 X, Y), 3 = sidecar .bwi (in .bwib bundles).
// BWP1, little endian (pipeline/lod_pack.py): b'BWP1', u32 count, count x (u8 z, u8 pad, u16 pad, u32 x, u32 y, u32 offset, u32 length), blobs.
using System;
using System.Collections.Generic;
using System.IO;

namespace BluWorld.World
{
    public sealed class BwBundle
    {
        public const byte Street = 1, Overview = 2, Sidecar = 3;
        public struct Entry { public byte Kind, Dx, Dy; public int Offset, Length; }

        public readonly byte[] Data;
        public readonly Entry[] Entries;

        BwBundle(byte[] data, Entry[] entries) { Data = data; Entries = entries; }

        /// Bytes needed to read the index of a bundle whose first 6 bytes are `head` (for HTTP range reads). -1 if not a bundle.
        public static int IndexBytes(byte[] head)
        {
            if (head == null || head.Length < 6 || head[0] != 'B' || head[1] != 'W' || head[2] != 'B' || head[3] != '1') return -1;
            return 6 + 11 * BitConverter.ToUInt16(head, 4);
        }

        /// Parse just the index (all a range reader needs). `head` must hold at least IndexBytes(head) bytes.
        public static Entry[] ParseIndex(byte[] head)
        {
            int need = IndexBytes(head);
            if (need < 0) throw new InvalidDataException("not a BWB1 bundle");
            if (head.Length < need) throw new InvalidDataException("bundle index truncated");
            int n = BitConverter.ToUInt16(head, 4); var e = new Entry[n];
            for (int i = 0; i < n; i++)
            {
                int o = 6 + 11 * i;
                e[i] = new Entry { Kind = head[o], Dx = head[o + 1], Dy = head[o + 2], Offset = (int)BitConverter.ToUInt32(head, o + 3), Length = (int)BitConverter.ToUInt32(head, o + 7) };
            }
            return e;
        }

        public static BwBundle Parse(byte[] data)
        {
            var e = ParseIndex(data);
            foreach (var x in e) if (x.Offset < 0 || x.Length < 0 || (long)x.Offset + x.Length > data.Length) throw new InvalidDataException("bundle entry out of range");
            return new BwBundle(data, e);
        }

        public bool TryFind(byte kind, int dx, int dy, out Entry entry)
        {
            foreach (var x in Entries) if (x.Kind == kind && x.Dx == dx && x.Dy == dy) { entry = x; return true; }
            entry = default(Entry); return false;
        }

        /// Blob of one entry, or null when the bundle has none (no buildings/roads there: ocean, empty land).
        public byte[] Get(byte kind, int dx, int dy)
        {
            Entry x; if (!TryFind(kind, dx, dy, out x)) return null;
            var b = new byte[x.Length]; Buffer.BlockCopy(Data, x.Offset, b, 0, x.Length); return b;
        }
        public byte[] StreetTile(int x16, int y16) { return Get(Street, x16 & 15, y16 & 15); }
        public byte[] OverviewTile() { return Get(Overview, 0, 0); }
    }

    /// Read-only random access to a BWP1 pack file. The index stays in memory; blobs are read on demand (thread safe).
    public sealed class BwPack : IDisposable
    {
        readonly FileStream fs;
        readonly Dictionary<long, long> index = new Dictionary<long, long>();   // key -> (offset << 24 | length)
        readonly object gate = new object();
        public int Count { get { return index.Count; } }
        public readonly HashSet<int> Levels = new HashSet<int>();

        static long Key(int z, int x, int y) { return ((long)z << 56) | ((long)x << 28) | (long)y; }

        public BwPack(string path)
        {
            fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var head = new byte[8]; ReadExact(0, head);
            if (head[0] != 'B' || head[1] != 'W' || head[2] != 'P' || head[3] != '1') throw new InvalidDataException("not a BWP1 pack");
            int n = (int)BitConverter.ToUInt32(head, 4);
            var idx = new byte[20 * n]; ReadExact(8, idx);
            for (int i = 0; i < n; i++)
            {
                int o = 20 * i; int z = idx[o]; int x = (int)BitConverter.ToUInt32(idx, o + 4), y = (int)BitConverter.ToUInt32(idx, o + 8);
                long off = BitConverter.ToUInt32(idx, o + 12), len = BitConverter.ToUInt32(idx, o + 16);
                if (len >= 1 << 24 || off + len > fs.Length) throw new InvalidDataException("pack entry out of range");
                index[Key(z, x, y)] = (off << 24) | len; Levels.Add(z);
            }
        }

        public bool Has(int z, int x, int y) { return index.ContainsKey(Key(z, x, y)); }

        public byte[] Get(int z, int x, int y)
        {
            long v; if (!index.TryGetValue(Key(z, x, y), out v)) return null;
            var b = new byte[(int)(v & 0xffffff)]; ReadExact(v >> 24, b); return b;
        }

        void ReadExact(long off, byte[] b)
        {
            lock (gate)
            {
                fs.Position = off; int got = 0;
                while (got < b.Length) { int r = fs.Read(b, got, b.Length - got); if (r <= 0) throw new EndOfStreamException("pack truncated"); got += r; }
            }
        }

        public void Dispose() { fs.Dispose(); }
    }
}
