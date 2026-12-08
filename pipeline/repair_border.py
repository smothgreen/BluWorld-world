"""Rebake one state's street tiles inside given z12 bundles and upload them merged into R2 (border repair).
python3 -I repair_border.py <state> <keys.json with ["X/Y", ...]> [--us /home/user/bwdata/us] [--work /home/user/bwwork/repair] [--jobs 1]

Why: before bundle_r2.py merged with existing objects, a state uploaded later replaced the shared z12 bundles on its border,
dropping the earlier state's tiles there. For states whose packs were already freed, this rebakes just those bundles:
units = (z12 boxes grouped per 1-degree cell) intersected with the state outline, baked by run_state.py with their own DEM
folder (so run_us.py's DEM eviction cannot pull files away), then bundle_r2.py --keys --no-manifest merges them back.
Resumable: run_state skips finished units; a done marker <work>/<st>/UPLOADED stops a second upload.
"""
import json, math, os, shutil, subprocess, sys, threading, time, urllib.request
from shapely.geometry import shape, box, mapping
from shapely.ops import unary_union
HERE = os.path.dirname(os.path.abspath(__file__))
a = sys.argv[1:]; st, keysf = a[:2]
def opt(k, d): return a[a.index(k) + 1] if k in a else d
us = opt('--us', '/home/user/bwdata/us'); work = os.path.join(opt('--work', '/home/user/bwwork/repair'), st); jobs = opt('--jobs', '1')
dem = os.path.join(work, 'dem'); udir = os.path.join(work, 'units'); out = os.path.join(work, 'out'); data = os.path.join(work, 'data')
DEM_URL = 'https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/13/TIFF/current/{n}/USGS_13_{n}.tif'

def z12box(X, Y):
    n = 2 ** 12; lon0 = X / n * 360 - 180; lon1 = (X + 1) / n * 360 - 180
    lat = lambda y: math.degrees(math.atan(math.sinh(math.pi * (1 - 2 * y / n))))
    return box(lon0, lat(Y + 1), lon1, lat(Y))

def units():
    idxp = os.path.join(udir, 'counties', 'index.json')
    if os.path.exists(idxp): return json.load(open(idxp))
    os.makedirs(os.path.join(udir, 'counties'), exist_ok=True)
    j = json.load(open(os.path.join(us, st, 'state.geojson'))); g = shape(j['geometry'] if 'geometry' in j else j['features'][0]['geometry'])
    groups = {}
    for k in json.load(open(keysf)):
        X, Y = map(int, k.split('/')); b = z12box(X, Y); c = b.centroid
        groups.setdefault((math.floor(c.x), math.floor(c.y)), []).append(b)
    res = []
    for (i, j), bs in sorted(groups.items()):
        p = unary_union(bs).intersection(g)
        if p.is_empty or p.area < 1e-8: continue
        slug = f'border-{abs(i)}-{j}'
        json.dump({"type": "Feature", "properties": {"name": slug}, "geometry": mapping(p)}, open(os.path.join(udir, 'counties', slug + '.geojson'), 'w'))
        res.append(dict(slug=slug, name=slug, bbox=list(p.bounds), area=p.area))
    json.dump(res, open(idxp, 'w')); return res

def cells(us_):
    s = set()
    for u in us_:
        x0, y0, x1, y1 = u['bbox']; x0 -= 0.02; y0 -= 0.02; x1 += 0.02; y1 += 0.02
        for lat in range(math.floor(y0) + 1, math.floor(y1) + 2):
            for lon in range(math.ceil(-x1), math.ceil(-x0) + 1): s.add(f'n{lat:02d}w{lon:03d}')
    return s

def dem_one(n):
    f = os.path.join(dem, f'USGS_13_{n}.tif')
    if os.path.exists(f) or os.path.exists(f + '.missing'): return
    shared = os.path.join('/home/user/bwdata/dem', os.path.basename(f))
    if os.path.exists(shared):   # hard link: costs no disk, and run_us.py evicting its copy leaves ours
        try: os.link(shared, f); return
        except OSError: pass
    while shutil.disk_usage(dem).free < 12e9: time.sleep(60)   # leave room for the main run
    tmp = f + '.part'
    for attempt in range(4):
        try:
            with urllib.request.urlopen(DEM_URL.format(n=n), timeout=120) as r, open(tmp, 'wb') as w:
                want = int(r.headers.get('Content-Length') or 0); shutil.copyfileobj(r, w, 1 << 22)
            if want and os.path.getsize(tmp) != want: raise IOError('truncated')
            os.replace(tmp, f); return
        except urllib.error.HTTPError as e:
            if e.code == 404: open(f + '.missing', 'w').close(); return
        except Exception: pass
    raise IOError(f'DEM {n} failed')

if __name__ == '__main__':
    if os.path.exists(os.path.join(work, 'UPLOADED')): print(st, 'already uploaded'); sys.exit(0)
    us_ = units(); os.makedirs(dem, exist_ok=True); need = sorted(cells(us_))
    print(st, 'units', len(us_), 'dem cells', len(need), flush=True)
    ts = [threading.Thread(target=dem_one, args=(n,)) for n in need]
    for i in range(0, len(ts), 6):
        for t in ts[i:i + 6]: t.start()
        for t in ts[i:i + 6]: t.join()
    env = dict(os.environ, BW_PACK='1', BW_DROP_DATA='1')
    for attempt in range(2):
        subprocess.run([sys.executable, '-I', os.path.join(HERE, 'run_state.py'), udir, data, dem, out, '--jobs', jobs], env=env)
    missing = [u['slug'] for u in us_ if not os.path.exists(os.path.join(out, f"manifest-{u['slug']}.json"))]
    if missing: print(st, 'MISSING', missing); sys.exit(1)
    r = subprocess.run([sys.executable, '-I', os.path.join(HERE, 'bundle_r2.py'), os.path.join(out, 'tiles.sqlite'), st, '--keys', keysf, '--no-manifest'])
    if r.returncode: sys.exit(r.returncode)
    open(os.path.join(work, 'UPLOADED'), 'w').write('ok'); shutil.rmtree(dem, ignore_errors=True); shutil.rmtree(data, ignore_errors=True)
    print(st, 'repaired')
