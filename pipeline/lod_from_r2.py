"""Coarse levels for the always-present in-app fallback: z8 regional and z5 national overview tiles (same BWO1 layout as
z12, so BwMeshKit.BuildOverview renders them unchanged), built from the z12 overviews already in R2.
python3 -I lod_from_r2.py fetch <work>            # pull every z12 .bwo out of the R2 bundles (HTTP range reads) -> <work>/z12.sqlite
python3 -I lod_from_r2.py build <work> [procs]    # z12 -> z8 -> z5 into <work>/lod.sqlite (store.py layout: z, x, y, 'bwo')
Each parent: 129x129 heights (every f-th sample of the children's shared-edge mosaic), 128x128 land cover (mode of f x f),
building mass (max height, mean coverage), major roads only (z8: motorway..primary + rail, z5: motorway), big water."""
import hashlib, json, math, os, sqlite3, struct, sys, threading, time, zlib
from concurrent.futures import ThreadPoolExecutor
from multiprocessing import Pool
import numpy as np, shapely
from shapely.geometry import Polygon, LineString
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from bake import W, frame, tile_bounds, VERSION, polys_of, RAIL
from decode import decode
N = 128
LEVELS = [(12, 8, 16, lambda c: c <= 3 or c == RAIL, 0.0015, 2e5), (8, 5, 8, lambda c: c <= 1, 0.01, 5e6)]   # child z, parent z, factor, road filter, simplify deg, min water m2

def db(p):
    c = sqlite3.connect(p, timeout=600); c.execute('PRAGMA journal_mode=WAL')
    c.execute('CREATE TABLE IF NOT EXISTS t (z INTEGER, x INTEGER, y INTEGER, ext TEXT, data BLOB, PRIMARY KEY (z, x, y, ext)) WITHOUT ROWID'); return c

def fetch(work):
    import boto3
    s3 = boto3.client('s3', endpoint_url=os.environ['R2_ENDPOINT'], aws_access_key_id=os.environ['R2_ACCESS_KEY_ID'],
                      aws_secret_access_key=os.environ['R2_SECRET_ACCESS_KEY'], region_name='auto')
    B = os.environ.get('R2_BUCKET', 'bluworld-tiles'); keys = set()
    for o in s3.list_objects_v2(Bucket=B, Prefix='us/v2/manifests/')['Contents']:
        keys |= set(json.loads(s3.get_object(Bucket=B, Key=o['Key'])['Body'].read())['bundles'])
    os.makedirs(work, exist_ok=True); c = db(os.path.join(work, 'z12.sqlite'))
    have = {f'{x}/{y}' for x, y in c.execute('SELECT x, y FROM t')}; todo = sorted(keys - have)
    print('bundles', len(keys), 'todo', len(todo), flush=True); lk = threading.Lock(); n = [0]; t0 = time.time()
    def one(k):
        for attempt in range(5):
            try:
                key = f'us/v2/12/{k}.bwb'; h = s3.get_object(Bucket=B, Key=key, Range='bytes=0-4095')['Body'].read()
                cnt = struct.unpack('<H', h[4:6])[0]
                for i in range(cnt):
                    kind, dx, dy, o, l = struct.unpack('<BBBII', h[6 + 11 * i:17 + 11 * i])
                    if kind == 2: return k, s3.get_object(Bucket=B, Key=key, Range=f'bytes={o}-{o + l - 1}')['Body'].read()
                return k, None
            except Exception:
                time.sleep(2 ** attempt)
        raise IOError(k)
    with ThreadPoolExecutor(48) as ex:
        for k, b in ex.map(one, todo):
            x, y = map(int, k.split('/'))
            with lk:
                if b: c.execute('INSERT OR REPLACE INTO t VALUES (12,?,?,?,?)', (x, y, 'bwo', b))
                n[0] += 1
                if n[0] % 2000 == 0: c.commit(); print(n[0], '/', len(todo), round(time.time() - t0), 's', flush=True)
    c.commit(); print('z12 overviews', c.execute('SELECT count(*) FROM t').fetchone()[0])

_LAND = []
def LAND():
    if not _LAND:
        g = shapely.from_wkb(open(os.environ.get('BW_LAND', '/home/user/lod/land.wkb'), 'rb').read()); shapely.prepare(g); _LAND.append(g)
    return _LAND[0]

_SRC = {}
def get(src, z, x, y):
    if src not in _SRC: _SRC[src] = sqlite3.connect(src, timeout=600)
    r = _SRC[src].execute('SELECT data FROM t WHERE z=? AND x=? AND y=?', (z, x, y)).fetchone(); return r[0] if r else None

def build(args):
    src, cz, pz, x, y = args; lvl = next(L for L in LEVELS if L[0] == cz and L[1] == pz); f = lvl[2]
    tb = tile_bounds(x, y, pz); lon0, lat0 = (tb[0] + tb[2]) / 2, (tb[1] + tb[3]) / 2; EM, NM = frame(lat0)
    H = np.full((f * N + 1, f * N + 1), np.nan, np.float32); LC = np.zeros((f * N, f * N), np.uint8)
    MH = np.zeros((f * N, f * N), np.float32); MC = np.zeros((f * N, f * N), np.float32); roads = []; water = []; got = 0
    for i in range(f):
        for j in range(f):
            b = get(src, cz, x * f + i, y * f + j)
            if b is None: continue
            t = decode(b); got += 1; cEM, cNM = frame(t['lat0'])
            H[j * N:(j + 1) * N + 1, i * N:(i + 1) * N + 1] = t['height']; LC[j * N:(j + 1) * N, i * N:(i + 1) * N] = t['landcover']
            MH[j * N:(j + 1) * N, i * N:(i + 1) * N] = t['massH']; MC[j * N:(j + 1) * N, i * N:(i + 1) * N] = t['massCov']
            def ll(a): return np.stack([t['lon0'] + a[:, 0] / cEM, t['lat0'] + a[:, 1] / cNM], 1)
            for code, w, pts in t['roads']:
                if lvl[3](code): roads.append((code, w, ll(pts)))
            for ring in t['water']:
                if len(ring) >= 3:
                    try:
                        g = Polygon(ll(ring)).buffer(0)
                        if not g.is_empty: water.append(g)
                    except Exception: pass
    if got == 0: return None
    # cells with no US data (sea, Great Lakes, Canada, Mexico): land/water from country outlines, so coasts and borders read right
    have = np.zeros((f, f), bool)
    for i in range(f):
        for j in range(f): have[j, i] = not np.isnan(H[j * N + N // 2, i * N + N // 2])
    H = np.where(np.isnan(H), 0.0, H)
    hb = np.repeat(np.repeat(have, N // f, 0), N // f, 1)   # output pixels whose child exists
    if not hb.all():
        xs = tb[0] + (np.arange(N) + 0.5) / N * (tb[2] - tb[0]); ys = tb[3] - (np.arange(N) + 0.5) / N * (tb[3] - tb[1])
        gx, gy = np.meshgrid(xs, ys); land = shapely.contains_xy(LAND(), gx, gy)
    h = H[::f, ::f]; hmin = float(np.floor(h.min() * 10) / 10); hq = np.round((h - hmin) / 0.05).clip(0, 65535).astype('<u2')
    blk = LC.reshape(N, f, N, f).transpose(0, 2, 1, 3).reshape(N, N, f * f)
    lc = np.stack([(blk == k).sum(2) for k in range(16)], 2).argmax(2).astype(np.uint8)
    if not hb.all(): lc = np.where(hb, lc, np.where(land, 0, 1)).astype(np.uint8)
    mh = MH.reshape(N, f, N, f).max((1, 3)); mc = MC.reshape(N, f, N, f).mean((1, 3))
    mh[:] = 0; mc[:] = 0   # the mesh kit draws no mass boxes below z12; zeros compress to nothing (the z8 urban tint comes from land cover)
    w = W(); w.raw(b'BWO1'); w.p('HBxII', VERSION, pz, x, y); w.p('dd', lon0, lat0); w.p('ff', (tb[2] - tb[0]) * EM, (tb[3] - tb[1]) * NM)
    w.p('fHf', hmin, 129, 0.05); w.raw(hq.tobytes()); w.p('H', N); w.raw(lc.tobytes())
    w.raw(np.clip(np.round(mh * 2), 0, 255).astype(np.uint8).tobytes()); w.raw(np.clip(np.round(mc * 255), 0, 255).astype(np.uint8).tobytes())
    def m(a): return np.stack([np.round((a[:, 0] - lon0) * EM), np.round((a[:, 1] - lat0) * NM)], 1).clip(-32767, 32767).astype('<i2')
    rr = []
    if roads:   # merge each class into one simplified network so z8/z5 stay small
        for code in sorted({r[0] for r in roads}):
            ws = [r[1] for r in roads if r[0] == code]; g = shapely.line_merge(shapely.union_all([LineString(r[2]) for r in roads if r[0] == code and len(r[2]) >= 2])).simplify(lvl[4])
            for ln in (getattr(g, 'geoms', None) or [g]):
                if ln.geom_type != 'LineString' or ln.is_empty: continue
                q = m(np.asarray(ln.coords))
                if len(q) >= 2: rr.append((code, max(ws), q))
    w.p('I', len(rr))
    for code, wd, q in rr: w.p('BBH', code, int(round(wd * 10)), len(q)); w.raw(q.tobytes())
    wp = []
    if water:
        u = shapely.union_all(water).simplify(lvl[4] / 2)
        for p in polys_of(u):
            if p.area * EM * NM >= lvl[5] and len(p.exterior.coords) >= 4: wp.append(m(np.asarray(p.exterior.coords[:-1])))
    wp = wp[:65535]; w.p('H', len(wp))
    for q in wp: w.p('H', len(q)); w.raw(q.tobytes())
    return x, y, zlib.compress(bytes(w.b), 9)

if __name__ == '__main__':
    cmd, work = sys.argv[1:3]
    if cmd == 'fetch': fetch(work); sys.exit(0)
    procs = int(sys.argv[3]) if len(sys.argv) > 3 else 3
    out = os.path.join(work, 'lod.sqlite'); o = db(out); src = os.path.join(work, 'z12.sqlite')
    for cz, pz, f, *_ in LEVELS:
        s = sqlite3.connect(src if cz == 12 else out)
        parents = sorted({(x // f, y // f) for x, y in s.execute('SELECT x, y FROM t WHERE z=?', (cz,))})
        t0 = time.time(); tot = 0
        with Pool(procs) as p:
            for r in p.imap_unordered(build, [(src if cz == 12 else out, cz, pz, x, y) for x, y in parents], chunksize=2):
                if r: o.execute('INSERT OR REPLACE INTO t VALUES (?,?,?,?,?)', (pz, r[0], r[1], 'bwo', r[2])); tot += len(r[2])
        o.commit(); print(f'z{pz}', len(parents), 'tiles', round(tot / 1e6, 1), 'MB', round(time.time() - t0), 's', flush=True)
