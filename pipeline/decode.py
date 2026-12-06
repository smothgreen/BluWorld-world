"""Reference decoder for BWT1 (z16) and BWO1 (overview) tiles. The Unity C# reader must match this byte for byte.
python3 -I decode.py <tile.bwt>   -> prints a summary
"""
import struct, sys, zlib
import numpy as np

class R:
    def __init__(s, b): s.b = b; s.o = 0
    def u(s, fmt):
        v = struct.unpack_from('<' + fmt, s.b, s.o); s.o += struct.calcsize('<' + fmt); return v if len(v) > 1 else v[0]
    def arr(s, dt, n):
        a = np.frombuffer(s.b, dtype=dt, count=n, offset=s.o); s.o += a.nbytes; return a
    def str(s):
        n = s.u('B'); t = s.b[s.o:s.o + n].decode('utf-8'); s.o += n; return t

# ---- BWT2 ----
def _uv(b, o):
    v = 0; s = 0
    while True:
        c = b[o]; o += 1; v |= (c & 0x7f) << s; s += 7
        if c < 0x80: return v, o
def _sv(b, o):
    v, o = _uv(b, o); return (v >> 1) ^ -(v & 1), o
def _pts(b, o, q=0.05):
    n, o = _uv(b, o); a = np.zeros((n, 2), np.float32); x = y = 0
    for i in range(n):
        dx, o = _sv(b, o); dy, o = _sv(b, o); x += dx; y += dy; a[i] = (x * q, y * q)
    return a, o
def _rings(b, o):
    n, o = _uv(b, o); rs = []
    for _ in range(n): a, o = _pts(b, o); rs.append(a)
    return rs, o

# Tree rule shared with BwMeshKit.ScatterTrees (C#): same densities and the same 32-bit hash, so previews match the phone.
TREE_DENS = {2: 0.9, 10: 0.35, 9: 0.3, 6: 0.2, 3: 0.3, 13: 0.15, 15: 0.2}
def h32(*k):
    h = 2166136261
    for v in k:
        h = ((h ^ (v & 0xffffffff)) * 16777619) & 0xffffffff
        h ^= h >> 15; h = (h * 2246822519) & 0xffffffff; h ^= h >> 13
    return h
def u01(*k): return h32(*k) / 4294967296.0
def _segd2(px, py, a, b):
    ax, ay = b[0] - a[0], b[1] - a[1]; L = ax * ax + ay * ay
    t = 0.0 if L < 1e-9 else max(0.0, min(1.0, ((px - a[0]) * ax + (py - a[1]) * ay) / L))
    dx, dy = a[0] + ax * t - px, a[1] + ay * t - py; return dx * dx + dy * dy
def _inside(px, py, r):
    c = False; n = len(r); j = n - 1
    for i in range(n):
        xi, yi = r[i]; xj, yj = r[j]
        if (yi > py) != (yj > py) and px < (xj - xi) * (py - yi) / (yj - yi) + xi: c = not c
        j = i
    return c
def scatter_trees(t):
    n = t['landcover'].shape[0]; W, H = t['widthM'], t['heightM']; out = []
    blds = [(bd['rings'][0], bd['rings'][0].min(0), bd['rings'][0].max(0)) for bd in t['buildings']]
    roads = [r['pts'] for r in t['roads'] if r['code'] < 10 or r['code'] == 20]
    waters = [w['rings'][0] for w in t['water'] if w['kind'] == 1]
    for j in range(n):
        for i in range(n):
            d = TREE_DENS.get(int(t['landcover'][j, i]), 0.0)
            if d <= 0: continue
            k = int(d) + (1 if u01(t['x'], t['y'], i, j, 0) < d - int(d) else 0)
            for m in range(k):
                e = ((i + u01(t['x'], t['y'], i, j, m + 1, 1)) / n - 0.5) * W; nn = (0.5 - (j + u01(t['x'], t['y'], i, j, m + 1, 2)) / n) * H
                if any(lo[0] <= e <= hi[0] and lo[1] <= nn <= hi[1] and _inside(e, nn, r) for r, lo, hi in blds): continue
                if any(_segd2(e, nn, p[q], p[q + 1]) < 20.25 for p in roads for q in range(len(p) - 1)): continue
                if any(_inside(e, nn, r) for r in waters): continue
                out.append((e, nn, int(u01(t['x'], t['y'], i, j, m + 1, 3) * 255)))
    return np.array(out, dtype=[('e', '<f4'), ('n', '<f4'), ('s', 'u1')])

def decode_v2(raw, trees=True):
    b = raw; t = dict(magic='BWT2')
    t['version'], t['z'], t['x'], t['y'], t['lon0'], t['lat0'], t['widthM'], t['heightM'] = struct.unpack_from('<HBxIIddff', b, 4); o = 4 + struct.calcsize('<HBxIIddff')
    n, q, q00 = struct.unpack_from('<Hfi', b, o); o += 10
    res = np.zeros(n * n, np.int64)
    for i in range(n * n): res[i], o = _sv(b, o)
    res = res.reshape(n, n); Qh = np.zeros_like(res); Qh[0, 0] = q00
    for c in range(1, n): Qh[0, c] = Qh[0, c - 1] + res[0, c]
    for r_ in range(1, n):
        Qh[r_, 0] = Qh[r_ - 1, 0] + res[r_, 0]
        for c in range(1, n): Qh[r_, c] = Qh[r_, c - 1] + Qh[r_ - 1, c] - Qh[r_ - 1, c - 1] + res[r_, c]
    t['height'] = (Qh * np.float64(q)).astype(np.float32); t['hmin'] = float(t['height'].min()); hq = np.float64(q)
    lcn, = struct.unpack_from('<H', b, o); o += 2; t['landcover'] = np.frombuffer(b, 'u1', lcn * lcn, o).reshape(lcn, lcn); o += lcn * lcn
    nb, o = _uv(b, o); bl = []
    for _ in range(nb):
        db, o = _sv(b, o); h, o = _uv(b, o); mh, o = _uv(b, o); kind, roof, hs, tier = b[o:o + 4]; o += 4
        rings, o = _rings(b, o)
        bl.append(dict(id=None, seed=0, base=(q00 + db) * q - t['hmin'], h=h / 10, minh=mh / 10, kind=kind, roof=roof, hsrc=hs, tier=tier, rings=rings, name=''))
    t['buildings'] = bl; nr, o = _uv(b, o); rd = []
    for _ in range(nr):
        code, w, br = b[o:o + 3]; o += 3; pts, o = _pts(b, o); rd.append(dict(code=code, w=w / 2, bridge=br, pts=pts, name=''))
    t['roads'] = rd; nw, o = _uv(b, o); wp = []
    for _ in range(nw):
        kind = b[o]; o += 1; rings, o = _rings(b, o); wp.append(dict(kind=kind, rings=rings))
    t['water'] = wp; nl, o = _uv(b, o); wl = []
    for _ in range(nl):
        w = b[o]; o += 1; pts, o = _pts(b, o); wl.append((w / 2, pts))
    t['waterLines'] = wl
    assert o == len(b), (o, len(b))
    t['trees'] = scatter_trees(t) if trees else np.zeros(0, dtype=[('e', '<f4'), ('n', '<f4'), ('s', 'u1')])
    return t

def decode_sidecar(path_or_bytes, t=None):
    b = zlib.decompress(path_or_bytes if isinstance(path_or_bytes, bytes) else open(path_or_bytes, 'rb').read()); assert b[:4] == b'BWI2'; o = 4
    n, o = _uv(b, o); ids = [b[o + 16 * i:o + 16 * i + 16].hex() for i in range(n)]; o += 16 * n; names = []
    for _ in range(n): L = b[o]; names.append(b[o + 1:o + 1 + L].decode('utf-8')); o += 1 + L
    nr, o = _uv(b, o); rn = []
    for _ in range(nr): L = b[o]; rn.append(b[o + 1:o + 1 + L].decode('utf-8')); o += 1 + L
    if t is not None:
        for bd, i, nm in zip(t['buildings'], ids, names): bd['id'] = i; bd['name'] = nm
        for r, nm in zip(t['roads'], rn): r['name'] = nm
    return ids, names, rn

def decode(path_or_bytes, trees=True):
    b = path_or_bytes if isinstance(path_or_bytes, bytes) else open(path_or_bytes, 'rb').read()
    raw = zlib.decompress(b)
    if raw[:4] == b'BWT2':
        t = decode_v2(raw, trees)
        if not isinstance(path_or_bytes, bytes) and str(path_or_bytes).endswith('.bwt'):
            sp = str(path_or_bytes)[:-4] + '.bwi'
            import os
            if os.path.exists(sp): decode_sidecar(sp, t)
        return t
    r = R(raw); magic = r.b[:4]; r.o = 4
    t = dict(magic=magic.decode())
    t['version'], t['z'], t['x'], t['y'] = r.u('HBxII'); t['lon0'], t['lat0'] = r.u('dd'); t['widthM'], t['heightM'] = r.u('ff')
    hmin, n, step = r.u('fHf'); t['hmin'] = hmin; t['height'] = hmin + r.arr('<u2', n * n).reshape(n, n).astype(np.float32) * step
    n = r.u('H'); t['landcover'] = r.arr('u1', n * n).reshape(n, n)
    if magic == b'BWO1':
        n = t['landcover'].shape[0]
        t['massH'] = r.arr('u1', n * n).reshape(n, n) / 2.0; t['massCov'] = r.arr('u1', n * n).reshape(n, n) / 255.0
        t['roads'] = []
        for _ in range(r.u('I')):
            code, w, k = r.u('BBH'); t['roads'].append((code, w / 10, r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32)))
        t['water'] = []
        for _ in range(r.u('H')):
            k = r.u('H'); t['water'].append(r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32))
        assert r.o == len(r.b), (r.o, len(r.b)); return t
    Q = 0.02; bl = []
    for _ in range(r.u('I')):
        gid = r.b[r.o:r.o + 16].hex(); r.o += 16
        seed, base, h, minh, roofh, kind, roof, hs, tier = r.u('IffffBBBB')
        rings = []
        for _ in range(r.u('B')):
            k = r.u('H'); rings.append(r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32) * Q)
        bl.append(dict(id=gid, seed=seed, base=base, h=h, minh=minh, kind=kind, roof=roof, hsrc=hs, tier=tier, rings=rings, name=r.str()))
    t['buildings'] = bl; rd = []
    for _ in range(r.u('I')):
        code, w, br, k = r.u('BBBH'); pts = r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32) * Q; rd.append(dict(code=code, w=w / 10, bridge=br, pts=pts, name=r.str()))
    t['roads'] = rd; wp = []
    for _ in range(r.u('H')):
        kind = r.u('B'); rings = []
        for _ in range(r.u('B')):
            k = r.u('H'); rings.append(r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32) * Q)
        wp.append(dict(kind=kind, rings=rings))
    t['water'] = wp; wl = []
    for _ in range(r.u('H')):
        w, k = r.u('BH'); wl.append((w / 2, r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32) * Q))
    t['waterLines'] = wl
    n = r.u('I'); tr = r.arr([('e', '<i2'), ('n', '<i2'), ('s', 'u1')], n); t['trees'] = tr
    assert r.o == len(r.b), (r.o, len(r.b))
    return t

if __name__ == '__main__':
    t = decode(sys.argv[1])
    print({k: (len(v) if isinstance(v, list) else v) for k, v in t.items() if k not in ('height', 'landcover', 'trees', 'massH', 'massCov')},
          'trees', len(t.get('trees', [])), 'h range', float(t['height'].min()), float(t['height'].max()))
