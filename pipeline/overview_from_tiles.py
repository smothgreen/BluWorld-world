"""Build z12 overview tiles (BWO1) from finished z16 street tiles, so state bakes done county by county get seamless overviews.
python3 -I overview_from_tiles.py <out_dir> [procs]
Heightmap: the children's 65x65 grids share edges, so a 16x16 mosaic is 1025x1025 and every 8th sample gives the 129x129 grid exactly.
Land cover: 512x512 mosaic of the children's 32x32 grids, 4x4 mode -> 128x128. Mass: max height and footprint coverage per cell.
"""
import hashlib, math, os, sys, json, zlib
from multiprocessing import Pool
import numpy as np, shapely
from shapely.geometry import Polygon, LineString, box
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from bake import W, frame, tile_bounds, VERSION, Z, ZO, polys_of, lines_of, RAIL
from decode import decode
S = 2 ** (Z - ZO)

def to65(h):
    """BWT2 tiles carry 49x49 heights; resample to the 65x65 lattice (edges stay exact, so neighbours still meet)."""
    n = h.shape[0]
    if n == 65: return h
    xi = np.linspace(0, n - 1, 65); r0 = np.floor(xi).astype(int).clip(0, n - 2); f = (xi - r0).astype(np.float32)
    a = h[r0][:, r0] * (1 - f)[None, :] + h[r0][:, r0 + 1] * f[None, :]; b = h[r0 + 1][:, r0] * (1 - f)[None, :] + h[r0 + 1][:, r0 + 1] * f[None, :]
    return a * (1 - f)[:, None] + b * f[:, None]

def build(args):
    out, x, y = args
    tb = tile_bounds(x, y, ZO); lon0, lat0 = (tb[0] + tb[2]) / 2, (tb[1] + tb[3]) / 2; EM, NM = frame(lat0)
    H = np.full((S * 64 + 1, S * 64 + 1), np.nan, np.float32); LCm = np.zeros((S * 32, S * 32), np.uint8)
    n = 128; hmax = np.zeros((n, n), np.float32); cov = np.zeros((n, n), np.float32)
    cw = (tb[2] - tb[0]) / n; ch = (tb[3] - tb[1]) / n; roads = []; water = []; got = 0
    for i in range(S):
        for j in range(S):
            cx, cy = x * S + i, y * S + j; p = os.path.join(out, str(Z), str(cx), f'{cy}.bwt')
            if not os.path.exists(p): continue
            t = decode(p, trees=False); got += 1; cEM, cNM = frame(t['lat0'])
            H[j * 64:(j + 1) * 64 + 1, i * 64:(i + 1) * 64 + 1] = to65(t['height']); LCm[j * 32:(j + 1) * 32, i * 32:(i + 1) * 32] = t['landcover']
            def ll(a): return np.stack([t['lon0'] + a[:, 0] / cEM, t['lat0'] + a[:, 1] / cNM], 1)
            for b in t['buildings']:
                r = b['rings'][0].astype(np.float64); area = abs(np.dot(r[:, 0], np.roll(r[:, 1], 1)) - np.dot(r[:, 1], np.roll(r[:, 0], 1))) / 2
                c = ll(r.mean(0, keepdims=True))[0]; ci = int((c[0] - tb[0]) / cw); cj = int((tb[3] - c[1]) / ch)
                if 0 <= ci < n and 0 <= cj < n: hmax[cj, ci] = max(hmax[cj, ci], b['h']); cov[cj, ci] += area
            for rd in t['roads']:
                if rd['code'] <= 5 or rd['code'] == RAIL: roads.append((rd['code'], rd['w'], ll(rd['pts'])))
            for w in t['water']:
                if w['kind'] != 1 or len(w['rings'][0]) < 3: continue
                try:
                    g = Polygon(ll(w['rings'][0]), [ll(h) for h in w['rings'][1:] if len(h) >= 3]).buffer(0)
                    if not g.is_empty: water.append(g)
                except Exception: pass
    if got == 0: return None
    # fill gaps (children outside the region) with the mean so the mesh stays closed
    if np.isnan(H).any(): H = np.where(np.isnan(H), np.nanmean(H), H)
    h = H[::8, ::8]; hmin = float(np.floor(h.min() * 10) / 10); hq = np.round((h - hmin) / 0.05).clip(0, 65535).astype('<u2')
    blk = LCm.reshape(n, 4, n, 4).transpose(0, 2, 1, 3).reshape(n, n, 16)
    counts = np.stack([(blk == k).sum(2) for k in range(16)], 2); lc = counts.argmax(2).astype(np.uint8)
    cov = np.clip(cov / (cw * EM * ch * NM) * 255, 0, 255)
    w = W(); w.raw(b'BWO1'); w.p('HBxII', VERSION, ZO, x, y); w.p('dd', lon0, lat0); w.p('ff', (tb[2] - tb[0]) * EM, (tb[3] - tb[1]) * NM)
    w.p('fHf', hmin, 129, 0.05); w.raw(hq.tobytes()); w.p('H', n); w.raw(lc.tobytes())
    w.raw(np.clip(np.round(hmax * 2), 0, 255).astype(np.uint8).tobytes()); w.raw(cov.astype(np.uint8).tobytes())
    def m(a): return np.stack([np.round((a[:, 0] - lon0) * EM), np.round((a[:, 1] - lat0) * NM)], 1).clip(-32767, 32767).astype('<i2')
    rr = []
    for code, wd, pts in roads:
        ln = LineString(pts).simplify(0.0001)
        q = m(np.asarray(ln.coords))
        if len(q) >= 2: rr.append((code, wd, q))
    w.p('I', len(rr))
    for code, wd, q in rr: w.p('BBH', code, int(round(wd * 10)), len(q)); w.raw(q.tobytes())
    wp = []
    if water:
        u = shapely.union_all(water).simplify(0.00008)
        for p in polys_of(u):
            if p.area * EM * NM >= 2000 and len(p.exterior.coords) >= 4: wp.append(m(np.asarray(p.exterior.coords[:-1])))
    w.p('H', len(wp))
    for q in wp: w.p('H', len(q)); w.raw(q.tobytes())
    comp = zlib.compress(bytes(w.b), 9); d = os.path.join(out, str(ZO), str(x)); os.makedirs(d, exist_ok=True)
    fp = os.path.join(d, f'{y}.bwo'); open(fp + '.tmp', 'wb').write(comp); os.replace(fp + '.tmp', fp)
    return [x, y, len(comp), hashlib.sha256(comp).hexdigest()[:16]]

if __name__ == '__main__':
    out = sys.argv[1]; procs = int(sys.argv[2]) if len(sys.argv) > 2 else os.cpu_count()
    parents = set()
    for xs in os.listdir(os.path.join(out, str(Z))):
        for f in os.listdir(os.path.join(out, str(Z), xs)):
            if f.endswith('.bwt'): parents.add((int(xs) // S, int(f[:-4]) // S))
    res = []
    with Pool(procs) as p:
        for r in p.imap_unordered(build, [(out, x, y) for x, y in sorted(parents)]):
            if r: res.append(r)
    res.sort(); json.dump(res, open(os.path.join(out, 'manifest-overview.json'), 'w'))
    print('overview tiles', len(res), 'bytes', sum(r[2] for r in res))
