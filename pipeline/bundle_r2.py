"""Turn a state's tile pack into z12 bundles and upload them to Cloudflare R2 (or write them to a folder with --dry DIR).
python3 -I bundle_r2.py <tiles.sqlite or dir of *.sqlite.gz.part-*> <state> [--dry DIR] [--prefix us/v2]

Why bundles: one object per street tile would be ~90M uploads for the US (R2 bills writes per request). A bundle holds
all street tiles under one z12 overview tile (16x16, about 10 km) plus that overview tile: ~160k objects for the US.
Phones fetch a bundle (typically 50-400 KB) or, with an HTTP Range request, a single tile inside it.

Bundle layout (little endian): b'BWB1', u16 count, then count x (u8 kind, u8 dx, u8 dy, u32 offset, u32 length), then blobs.
kind: 1 = street tile .bwt (z16, x = 16*X + dx, y = 16*Y + dy), 2 = overview .bwo (z12 X, Y; dx = dy = 0).
Sidecars (.bwi, names and ids, only needed on tap) go in a parallel bundle with suffix .bwib, kind 3.
Env: R2_ENDPOINT, R2_ACCESS_KEY_ID, R2_SECRET_ACCESS_KEY, R2_BUCKET."""
import glob, gzip, hashlib, json, os, shutil, sqlite3, struct, sys, tempfile, time
from concurrent.futures import ThreadPoolExecutor
a = sys.argv[1:]; src, st = a[:2]
dry = a[a.index('--dry') + 1] if '--dry' in a else None
prefix = a[a.index('--prefix') + 1] if '--prefix' in a else 'us/v2'
MERGE = '--no-merge' not in a

def open_pack(src):
    if src.endswith('.sqlite'): return src, None
    parts = sorted(glob.glob(os.path.join(src, '*.sqlite.gz.part-*')))
    tmp = tempfile.mkdtemp(dir=os.environ.get('BW_TMP', '/home/user')); db = os.path.join(tmp, 'tiles.sqlite')
    import subprocess; subprocess.run(f"cat {' '.join(parts)} | gunzip > {db}", shell=True, check=True)
    return db, tmp

def unpack(b):
    n = struct.unpack('<H', b[4:6])[0]; out = []
    for i in range(n):
        k, dx, dy, o, l = struct.unpack('<BBBII', b[6 + 11 * i:17 + 11 * i]); out.append((k, dx, dy, b[o:o + l]))
    return out

def pack(entries):
    head = b'BWB1' + struct.pack('<H', len(entries)); off = 6 + 11 * len(entries); idx = b''; body = b''
    for kind, dx, dy, data in entries:
        idx += struct.pack('<BBBII', kind, dx, dy, off + len(body), len(data)); body += data
    return head + idx + body

def main():
    db, tmp = open_pack(src); c = sqlite3.connect(db)
    groups = {}
    for z, x, y, ext in c.execute('SELECT z, x, y, ext FROM t'):
        key = (x >> 4, y >> 4) if z == 16 else (x, y); groups.setdefault(key, []).append((z, x, y, ext))
    s3 = None
    if not dry:
        import boto3
        s3 = boto3.client('s3', endpoint_url=os.environ['R2_ENDPOINT'], aws_access_key_id=os.environ['R2_ACCESS_KEY_ID'],
                          aws_secret_access_key=os.environ['R2_SECRET_ACCESS_KEY'], region_name='auto')
    bucket = os.environ.get('R2_BUCKET', 'bluworld-tiles'); man = {}
    def get(key):
        if dry:
            p = os.path.join(dry, key); return open(p, 'rb').read() if os.path.exists(p) else None
        try: return s3.get_object(Bucket=bucket, Key=key)['Body'].read()
        except s3.exceptions.NoSuchKey: return None
    def merged(key, ents):
        # bundles on a state border hold tiles from both states: keep the neighbour's tiles, ours win where both exist
        old = get(key)
        if not old: return ents
        d = {(k, dx, dy): data for k, dx, dy, data in unpack(old)}
        for k, dx, dy, data in ents: d[(k, dx, dy)] = data
        return [(k, dx, dy, data) for (k, dx, dy), data in sorted(d.items())]
    def put(key, data):
        if dry:
            p = os.path.join(dry, key); os.makedirs(os.path.dirname(p), exist_ok=True); open(p, 'wb').write(data); return
        for attempt in range(5):
            try: s3.put_object(Bucket=bucket, Key=key, Body=data, ContentType='application/octet-stream'); return
            except Exception:
                if attempt == 4: raise
                time.sleep(2 ** attempt)
    def one(item):
        (X, Y), keys = item; main_, side = [], []
        cc = sqlite3.connect(db)
        for z, x, y, ext in sorted(keys):
            data = cc.execute('SELECT data FROM t WHERE z=? AND x=? AND y=? AND ext=?', (z, x, y, ext)).fetchone()[0]
            if ext == 'bwt': main_.append((1, x - 16 * X, y - 16 * Y, data))
            elif ext == 'bwo': main_.append((2, 0, 0, data))
            elif ext == 'bwi': side.append((3, x - 16 * X, y - 16 * Y, data))
        out = {}
        for suf, ents in (('bwb', main_), ('bwib', side)):
            if not ents: continue
            key = f'{prefix}/12/{X}/{Y}.{suf}'; b = pack(merged(key, ents) if MERGE else ents); put(key, b); out[suf] = [len(b), hashlib.sha256(b).hexdigest()[:16]]
        return f'{X}/{Y}', out
    t = time.time(); n = 0
    with ThreadPoolExecutor(16) as ex:
        for k, v in ex.map(one, groups.items()):
            man[k] = v; n += 1
            if n % 2000 == 0: print(st, n, '/', len(groups), round(time.time() - t), 's', flush=True)
    body = json.dumps(dict(state=st, format='BWB1', bundles=man), separators=(',', ':')).encode()
    put(f'{prefix}/manifests/{st}.json', body)
    print(json.dumps(dict(state=st, bundles=len(man), bytes=sum(v.get('bwb', [0])[0] + v.get('bwib', [0])[0] for v in man.values()), seconds=round(time.time() - t))))
    if tmp: shutil.rmtree(tmp)

main()
