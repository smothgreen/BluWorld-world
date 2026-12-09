"""Turn the z8/z5 fallback levels into one BWP1 pack the app ships in StreamingAssets (read by unity/BwBundle.cs BwPack).
python3 -I lod_pack.py <lod.sqlite | lod.sqlite.gz | https://.../us/v2/lod/us-lod.sqlite.gz> <out.bwp> [--west-limit -130]

--west-limit LON drops z8 tiles entirely west of LON (e.g. -130 leaves Alaska's z8 out of the app, ~15 MB; the streamer then
fetches those from the tile host). z5 is always kept whole, so the national view is never blank.

BWP1, little endian: b'BWP1', u32 count, count x (u8 z, u8 0, u16 0, u32 x, u32 y, u32 offset, u32 length), blobs (sorted by z, x, y)."""
import gzip, os, shutil, sqlite3, struct, sys, tempfile, urllib.request

def tile_west_lon(x, z): return x / 2 ** z * 360 - 180
def tile_east_lon(x, z): return (x + 1) / 2 ** z * 360 - 180

def open_db(src):
    tmp = None
    if src.startswith('http'):
        tmp = tempfile.mkdtemp(); gz = os.path.join(tmp, 'lod.sqlite.gz')
        with urllib.request.urlopen(urllib.request.Request(src, headers={'User-Agent': 'bluworld-pipeline/1'})) as r, open(gz, 'wb') as f: shutil.copyfileobj(r, f)
        src = gz
    if src.endswith('.gz'):
        tmp = tmp or tempfile.mkdtemp(); db = os.path.join(tmp, 'lod.sqlite')
        with gzip.open(src) as g, open(db, 'wb') as f: shutil.copyfileobj(g, f)
        src = db
    return sqlite3.connect(src), tmp

def main():
    a = sys.argv[1:]; src, out = a[0], a[1]
    west = float(a[a.index('--west-limit') + 1]) if '--west-limit' in a else None
    c, tmp = open_db(src)
    rows = []
    for z, x, y, data in c.execute("SELECT z, x, y, data FROM t WHERE z < 12 ORDER BY z, x, y"):
        if west is not None and z >= 8 and tile_east_lon(x, z) < west: continue
        rows.append((z, x, y, bytes(data)))
    head = 8 + 20 * len(rows); off = head; idx = bytearray()
    for z, x, y, d in rows:
        idx += struct.pack('<BBHIIII', z, 0, 0, x, y, off, len(d)); off += len(d)
    with open(out + '.tmp', 'wb') as f:
        f.write(b'BWP1' + struct.pack('<I', len(rows))); f.write(idx)
        for r in rows: f.write(r[3])
    os.replace(out + '.tmp', out)
    by = {}
    for z, x, y, d in rows: n, b = by.get(z, (0, 0)); by[z] = (n + 1, b + len(d))
    print(out, os.path.getsize(out), 'bytes;', {z: dict(tiles=n, bytes=b) for z, (n, b) in sorted(by.items())})
    if tmp: shutil.rmtree(tmp, ignore_errors=True)

if __name__ == '__main__': main()
