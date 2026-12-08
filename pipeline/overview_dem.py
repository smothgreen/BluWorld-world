"""Terrain-only z12 overview tiles (BWO1) straight from the DEM and Overture land cover / water, for land with no street
tiles (Alaska wilderness: David chose street detail near towns, overview terrain elsewhere).
python3 -I overview_dem.py <land.geojson> <out_dir> [--skip skip.json] [--procs 3] [--dem DIR]
skip.json: ["X/Y", ...] z12 tiles that already get overviews from street tiles. Output: <out_dir>/tiles.sqlite (store.py pack).
DEM: USGS 3DEP 1 arc-second cells, downloaded per 1-degree column and deleted after, so disk stays small.
Same BWO1 layout as overview_from_tiles.py; building mass and roads are empty, so only terrain, land cover and water draw."""
import json, math, os, shutil, sys, threading, time, urllib.request, zlib, hashlib
from multiprocessing import Pool
import numpy as np, shapely, rasterio
from shapely.geometry import shape, box
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from bake import W, frame, tile_bounds, VERSION, ZO, polys_of, LCC, LANDCOVER
import ov
a = sys.argv[1:]; landf, out = a[:2]
def opt(k, d): return a[a.index(k) + 1] if k in a else d
skip = set(json.load(open(opt('--skip', '')))) if '--skip' in a else set()
procs = int(opt('--procs', '3')); dem = opt('--dem', os.path.join(out, 'dem1'))
URL = 'https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/1/TIFF/current/{n}/USGS_1_{n}.tif'
N = 128

def cellname(lon, lat): return f'n{lat + 1:02d}w{-lon:03d}'   # 1-degree cell whose SW corner is (lon, lat)

def fetch(n):
    f = os.path.join(dem, f'USGS_1_{n}.tif')
    if os.path.exists(f) or os.path.exists(f + '.missing'): return
    tmp = f + '.part'
    for attempt in range(4):
        try:
            with urllib.request.urlopen(URL.format(n=n), timeout=120) as r, open(tmp, 'wb') as w:
                want = int(r.headers.get('Content-Length') or 0); shutil.copyfileobj(r, w, 1 << 22)
            if want and os.path.getsize(tmp) != want: raise IOError('truncated')
            os.replace(tmp, f); return
        except urllib.error.HTTPError as e:
            if e.code == 404: open(f + '.missing', 'w').close(); return
        except Exception: time.sleep(5)
    raise IOError(f'DEM {n} failed')

def tiles_of(land):
    x0, y0, x1, y1 = land.bounds; n = 2 ** ZO
    def ty(lat): return int((1 - math.asinh(math.tan(math.radians(lat))) / math.pi) / 2 * n)
    from shapely.prepared import prep; pl = prep(land); res = []
    for X in range(int((x0 + 180) / 360 * n), int((x1 + 180) / 360 * n) + 1):
        for Y in range(ty(y1), ty(y0) + 1):
            if f'{X}/{Y}' in skip: continue
            if pl.intersects(box(*tile_bounds(X, Y, ZO))): res.append((X, Y))
    return res

def build_column(args):
    """All tiles whose centre lies in one 1-degree cell: DEM mosaic for the column, then each tile."""
    lon, tiles, land_wkb = args
    land = shapely.from_wkb(land_wkb); shapely.prepare(land)
    tbs = [tile_bounds(X, Y, ZO) for X, Y in tiles]
    bx0 = min(t[0] for t in tbs) - 0.01; bx1 = max(t[2] for t in tbs) + 0.01; by0 = min(t[1] for t in tbs) - 0.01; by1 = max(t[3] for t in tbs) + 0.01
    res = 1 / 3600; Wd = int(round((bx1 - bx0) / res)) + 1; Hd = int(round((by1 - by0) / res)) + 1
    D = np.full((Hd, Wd), np.nan, np.float32)
    for i in range(math.floor(bx0), math.ceil(bx1)):
        for j in range(math.floor(by0), math.ceil(by1)):
            f = os.path.join(dem, f'USGS_1_{cellname(i, j)}.tif')
            if not os.path.exists(f): continue
            with rasterio.open(f) as d:
                win = rasterio.windows.from_bounds(bx0, by0, bx1, by1, transform=d.transform).round_offsets().round_lengths()
                v = d.read(1, window=win, boundless=True, fill_value=d.nodata).astype(np.float32); v[v <= -1e5] = np.nan
                wt = d.window_transform(win); c0 = int(round((wt.c - bx0) / res)); r0 = int(round((by1 - wt.f) / res))
                rs, cs = max(r0, 0), max(c0, 0); re, ce = min(r0 + v.shape[0], Hd), min(c0 + v.shape[1], Wd)
                sub = v[rs - r0:re - r0, cs - c0:ce - c0]; tg = D[rs:re, cs:ce]; m = np.isnan(tg); tg[m] = sub[m]
    BB = (bx0, by0, bx1, by1)
    lc_t = ov.read('base', 'land_cover', BB, ['subtype', 'geometry']).to_pylist()
    wt_t = ov.read('base', 'water', BB, ['subtype', 'class', 'geometry']).to_pylist()
    lcs = [(shapely.from_wkb(r['geometry']), LCC.get(LANDCOVER.get(r['subtype']) or 'unknown', 0)) for r in lc_t]
    wps = [g for g in (shapely.from_wkb(r['geometry']) for r in wt_t) if g.geom_type in ('Polygon', 'MultiPolygon')]
    lct = shapely.STRtree([g for g, _ in lcs]) if lcs else None; wtt = shapely.STRtree(wps) if wps else None
    from PIL import Image, ImageDraw
    outl = []
    for (X, Y), tb in zip(tiles, tbs):
        lon0, lat0 = (tb[0] + tb[2]) / 2, (tb[1] + tb[3]) / 2; EM, NM = frame(lat0)
        xs = np.linspace(tb[0], tb[2], 129); ys = np.linspace(tb[3], tb[1], 129)
        c = (xs - bx0) / res; r = (by1 - ys) / res
        c0 = np.clip(np.floor(c).astype(int), 0, Wd - 2); r0 = np.clip(np.floor(r).astype(int), 0, Hd - 2); fc = c - c0; fr = r - r0
        h = (D[r0][:, c0] * (1 - fc) * (1 - fr)[:, None] + D[r0][:, c0 + 1] * fc * (1 - fr)[:, None]
             + D[r0 + 1][:, c0] * (1 - fc) * fr[:, None] + D[r0 + 1][:, c0 + 1] * fc * fr[:, None])
        h = np.where(np.isnan(h), 0.0, h)   # sea and DEM gaps sit at sea level
        tbox = box(*tb); img = Image.new('L', (N, N), LCC['water']); d = ImageDraw.Draw(img)
        sx = N / (tb[2] - tb[0]); sy = N / (tb[3] - tb[1])
        def px(cs): return [((x - tb[0]) * sx, (tb[3] - y) * sy) for x, y in cs]
        def draw(g, val):
            for p in polys_of(shapely.clip_by_rect(g, *tb)):
                if len(p.exterior.coords) >= 3: d.polygon(px(p.exterior.coords), fill=val)
        draw(land, LCC['unknown'])
        if lct is not None:
            for k in sorted(lct.query(tbox), key=lambda k: -lcs[k][0].area): draw(lcs[k][0], lcs[k][1])
        water = []
        if wtt is not None:
            for k in wtt.query(tbox):
                g = shapely.clip_by_rect(wps[k], *tb)
                if not g.is_empty: draw(g, LCC['water']); water.append(g)
        lc = np.asarray(img, np.uint8)
        if not land.intersects(tbox): continue
        hmin = float(np.floor(h.min() * 10) / 10); hq = np.round((h - hmin) / 0.05).clip(0, 65535).astype('<u2')
        w = W(); w.raw(b'BWO1'); w.p('HBxII', VERSION, ZO, X, Y); w.p('dd', lon0, lat0); w.p('ff', (tb[2] - tb[0]) * EM, (tb[3] - tb[1]) * NM)
        w.p('fHf', hmin, 129, 0.05); w.raw(hq.tobytes()); w.p('H', N); w.raw(lc.tobytes())
        w.raw(bytes(N * N)); w.raw(bytes(N * N)); w.p('I', 0)
        def m(q): return np.stack([np.round((q[:, 0] - lon0) * EM), np.round((q[:, 1] - lat0) * NM)], 1).clip(-32767, 32767).astype('<i2')
        wp = []
        if water:
            u = shapely.union_all(water).simplify(0.00008)
            for p in polys_of(u):
                if p.area * EM * NM >= 2000 and len(p.exterior.coords) >= 4: wp.append(m(np.asarray(p.exterior.coords[:-1])))
        w.p('H', len(wp))
        for q in wp: w.p('H', len(q)); w.raw(q.tobytes())
        outl.append((X, Y, zlib.compress(bytes(w.b), 9)))
    return lon, outl

if __name__ == '__main__':
    os.makedirs(dem, exist_ok=True)
    j = json.load(open(landf)); land = shape(j['geometry'] if 'geometry' in j else j['features'][0]['geometry'])
    from store import Store
    st = Store(out); st.pack = True
    tiles = tiles_of(land); cols = {}
    for X, Y in tiles:
        tb = tile_bounds(X, Y, ZO); cols.setdefault((math.floor((tb[0] + tb[2]) / 2), math.floor((tb[1] + tb[3]) / 2)), []).append((X, Y))
    done_f = os.path.join(out, 'columns-done.json'); done = set(map(tuple, json.load(open(done_f)))) if os.path.exists(done_f) else set()
    todo = [c for c in sorted(cols) if c not in done]
    print('tiles', len(tiles), 'columns', len(cols), 'todo', len(todo), flush=True)
    lw = shapely.to_wkb(land)
    def need(c):
        return {cellname(i, jj) for i in (c[0] - 1, c[0], c[0] + 1) for jj in (c[1] - 1, c[1], c[1] + 1)}
    t0 = time.time(); n = 0
    with Pool(procs) as pool:
        # three columns at a time: fetch their DEM (and the next columns'), build, then drop cells nobody upcoming needs
        for k in range(0, len(todo), procs):
            grp = todo[k:k + procs]; want = set().union(*(need(c) for c in grp))
            ts = [threading.Thread(target=fetch, args=(c,)) for c in sorted(want)]
            for t in ts: t.start()
            for t in ts: t.join()
            for lon, outl in pool.imap_unordered(build_column, [(c, cols[c], lw) for c in grp]):
                for X, Y, b in outl: st.put(ZO, X, Y, 'bwo', b); n += 1
                st.commit(); done.add(lon); json.dump(sorted(done), open(done_f, 'w'))
                print('cell', lon, 'tiles', len(outl), 'total', n, round(time.time() - t0), 's', flush=True)
            keep = set().union(*(need(c) for c in todo[k + procs:k + 3 * procs])) if k + procs < len(todo) else set()
            for f in os.listdir(dem):
                nm = f.replace('USGS_1_', '').replace('.tif', '')
                if f.endswith('.tif') and nm not in keep: os.remove(os.path.join(dem, f))
    print('overview tiles', n)
