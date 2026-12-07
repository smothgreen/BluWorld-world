"""Bake the US state by state, resumable, with a small local disk footprint.
python3 -I run_us.py <us_root from q_us_counties.py> <work_dir> <dem_dir> <publish_dir> [--states ia,il,...] [--jobs 3]
Per state: split very large counties into <=1 deg pieces, download the 1/3 arc-second DEM cells it needs, fetch + bake every
county into one SQLite pack (store.py), build the z12 overview, copy the pack to <publish_dir>/<st>/ in 450 MB gzip parts,
write DONE.json there, then delete the local pack, data and unneeded DEM. A state with DONE.json is skipped on rerun."""
import gzip, json, math, os, shutil, subprocess, sys, threading, time, urllib.request, urllib.error
from concurrent.futures import ThreadPoolExecutor
import shapely
from shapely.geometry import shape, box, mapping
HERE = os.path.dirname(os.path.abspath(__file__))
a = sys.argv[1:]; root, work, dem, pub = a[:4]
also = a[a.index('--also-done') + 1].split(',') if '--also-done' in a else []   # other publish dirs whose DONE.json counts
jobs = a[a.index('--jobs') + 1] if '--jobs' in a else '3'
ORDER = ('ia il mi nd sd ne mo in oh ky ks ok ar tn ms al la tx nm co wy mt id wa or ca nv ut az '
         'ga fl sc nc va wv md de dc pa nj ny ct ri ma vt nh me').split()
states = a[a.index('--states') + 1].split(',') if '--states' in a else ORDER
DEM_URL = 'https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/13/TIFF/current/{n}/USGS_13_{n}.tif'
os.makedirs(work, exist_ok=True); os.makedirs(dem, exist_ok=True)
def log(*m):
    s = time.strftime('%Y-%m-%d %H:%M:%S ') + ' '.join(map(str, m)); print(s, flush=True); open(os.path.join(work, 'us.log'), 'a').write(s + '\n')

def units(st):
    """Counties, with any county over ~1 square degree cut into 1-degree pieces so one bake never holds a huge area."""
    sdir = os.path.join(root, st); out = os.path.join(work, st, 'units'); idxp = os.path.join(out, 'counties', 'index.json')
    if os.path.exists(idxp): return os.path.join(work, st, 'units'), json.load(open(idxp))
    os.makedirs(os.path.join(out, 'counties'), exist_ok=True); res = []
    for c in json.load(open(os.path.join(sdir, 'counties', 'index.json'))):
        g = shape(json.load(open(os.path.join(sdir, 'counties', c['slug'] + '.geojson')))['geometry'])
        x0, y0, x1, y1 = g.bounds; parts = [(c['slug'], g)]
        if (x1 - x0) * (y1 - y0) > 1.2:
            parts = []
            for i in range(math.floor(x0), math.ceil(x1)):
                for j in range(math.floor(y0), math.ceil(y1)):
                    p = g.intersection(box(i, j, i + 1, j + 1))
                    if not p.is_empty and p.area > 1e-7: parts.append((f"{c['slug']}-{abs(i)}-{j}", p))
        for slug, p in parts:
            json.dump({"type": "Feature", "properties": {"name": c['name']}, "geometry": mapping(p)}, open(os.path.join(out, 'counties', slug + '.geojson'), 'w'))
            res.append(dict(slug=slug, name=c['name'], bbox=list(p.bounds), area=p.area))
    json.dump(res, open(idxp, 'w')); return out, res

def cells(us):
    s = set()
    for u in us:
        x0, y0, x1, y1 = u['bbox']; x0 -= 0.02; y0 -= 0.02; x1 += 0.02; y1 += 0.02
        for lat in range(math.floor(y0) + 1, math.floor(y1) + 2):
            for lon in range(math.ceil(-x1), math.ceil(-x0) + 1): s.add(f'n{lat:02d}w{lon:03d}')
    return s

def _dem_one(n):
    f = os.path.join(dem, f'USGS_13_{n}.tif')
    if os.path.exists(f) or os.path.exists(f + '.missing'): return 0
    tmp = f'{f}.{threading.get_ident()}.part'
    for attempt in range(4):
        try:
            with urllib.request.urlopen(DEM_URL.format(n=n), timeout=120) as r, open(tmp, 'wb') as w:
                want = int(r.headers.get('Content-Length') or 0); shutil.copyfileobj(r, w, 1 << 22)
            if want and os.path.getsize(tmp) != want: raise IOError(f'truncated {n}: {os.path.getsize(tmp)} of {want}')   # a cut stream once left a 365 KB tile
            os.replace(tmp, f); return 1
        except urllib.error.HTTPError as e:
            if e.code == 404: open(f + '.missing', 'w').close(); return 0
            time.sleep(15 * (attempt + 1))
        except Exception: time.sleep(15 * (attempt + 1))
    return 0

def fetch_dem(need):
    t = time.time()
    with ThreadPoolExecutor(6) as ex: got = sum(ex.map(_dem_one, sorted(need)))   # USGS serves ~10 MB/s per stream
    return got, round(time.time() - t)

def split_units(st, udir, slugs, step=0.25):
    idxp = os.path.join(udir, 'counties', 'index.json'); idx = json.load(open(idxp)); keep = []
    for u in idx:
        if u['slug'] not in slugs: keep.append(u); continue
        g = shape(json.load(open(os.path.join(udir, 'counties', u['slug'] + '.geojson')))['geometry']); x0, y0, x1, y1 = g.bounds; i = 0
        for a in range(math.ceil((x1 - x0) / step)):
            for b in range(math.ceil((y1 - y0) / step)):
                p = g.intersection(box(x0 + a * step, y0 + b * step, x0 + (a + 1) * step, y0 + (b + 1) * step))
                if p.is_empty or p.area < 1e-7: continue
                sl = f"{u['slug']}-p{i}"; i += 1
                json.dump({"type": "Feature", "properties": {"name": u['name']}, "geometry": mapping(p)}, open(os.path.join(udir, 'counties', sl + '.geojson'), 'w'))
                keep.append(dict(slug=sl, name=u['name'], bbox=list(p.bounds), area=p.area))
    json.dump(keep, open(idxp, 'w')); return keep

MAXCELLS = 30   # ~9 GB of DEM at a time; local disk also holds unsynced output
def make_batches(us):
    us = sorted(us, key=lambda u: (u['bbox'][0] + u['bbox'][2]) / 2); out = [[]]; cur = set()
    for u in us:
        c = cells([u])
        if out[-1] and len(cur | c) > MAXCELLS: out.append([]); cur = set()
        out[-1].append(u); cur |= c
    return out

def is_done(st): return any(os.path.exists(os.path.join(d, st, 'DONE.json')) for d in [pub] + also)

def evict(keep):
    for f in os.listdir(dem):
        if (f.endswith('.tif') and f[8:-4] not in keep) or f.endswith('.part'): os.remove(os.path.join(dem, f))

def finish(st, out, us, need, t0, done, env):
    """Overview, publish, clean up. Runs in a thread so the next state can fetch and bake meanwhile."""
    tb = time.time()
    subprocess.run([sys.executable, '-I', os.path.join(HERE, 'overview_from_tiles.py'), out, '2'], env=env, check=True, capture_output=True)
    tov = round(time.time() - tb)
    import sqlite3
    c = sqlite3.connect(os.path.join(out, 'tiles.sqlite')); c.execute('PRAGMA wal_checkpoint(TRUNCATE)')
    cnt = dict(c.execute('SELECT ext, COUNT(*) FROM t GROUP BY ext').fetchall()); byt = dict(c.execute('SELECT ext, SUM(LENGTH(data)) FROM t GROUP BY ext').fetchall()); c.close()
    blds = sum(json.load(open(os.path.join(out, f"manifest-{u['slug']}.json")))['totals']['b'] for u in us)
    pd = os.path.join(pub, st); os.makedirs(pd, exist_ok=True)
    for f in os.listdir(pd):
        if f.startswith(f'{st}-v2-tiles.sqlite.gz.part-'): os.remove(os.path.join(pd, f))
    subprocess.run(f"gzip -1 -c {out}/tiles.sqlite | split -d -a 2 -b 450m - {pd}/{st}-v2-tiles.sqlite.gz.part-", shell=True, check=True)
    subprocess.run(f"cd {out} && tar czf {pd}/{st}-v2-manifests.tar.gz manifest-*.json run.log", shell=True, check=True)
    info = dict(state=st, units=len(us), buildings=blds, tiles=cnt, bytes=byt, demCells=len(need), overviewSeconds=tov,
                totalSeconds=round(time.time() - t0), finished=time.strftime('%Y-%m-%dT%H:%M:%SZ', time.gmtime()))
    json.dump(info, open(done, 'w'), indent=1)
    log(st, 'DONE', json.dumps(info))
    shutil.rmtree(os.path.join(work, st))

def finish_safe(*a):
    try: finish(*a)
    except Exception as e: log(a[0], 'FINISH FAILED', repr(e)[:300])

fin = None
for k, st in [(k, st) for _ in range(2) for k, st in enumerate(states)]:   # second pass picks up incomplete states
    done = os.path.join(pub, st, 'DONE.json')
    if fin and fin.st == st: fin.join()
    if is_done(st): continue
    if not os.path.exists(os.path.join(root, st, 'counties', 'index.json')): log('skip', st, 'no counties'); continue
    t0 = time.time(); udir, us = units(st); need = cells(us)
    nxt = next((s for s in states[k + 1:] if not is_done(s)), None)
    out = os.path.join(work, st, 'out'); data = os.path.join(work, st, 'data'); os.makedirs(out, exist_ok=True)
    env = dict(os.environ, BW_PACK='1', BW_DROP_DATA='1')
    batches = make_batches(us)   # big states (Texas needs ~150 DEM cells, ~45 GB) go in longitude bands of <= MAXCELLS cells
    for bi, batch in enumerate(batches):
        todo = [u for u in batch if not os.path.exists(os.path.join(out, f"manifest-{u['slug']}.json"))]
        if not todo: continue
        bneed = cells(batch); last = bi == len(batches) - 1
        nfirst = cells(make_batches(units(nxt)[1])[0]) if (nxt and last) else (cells(batches[bi + 1]) if not last else set())
        evict(bneed | nfirst)
        got, dt = fetch_dem(bneed); log(st, 'batch', bi + 1, 'of', len(batches), 'units', len(batch), 'dem cells', len(bneed), 'downloaded', got, 'in', dt, 's')
        pre = None
        if len(bneed | nfirst) <= MAXCELLS * 1.6:   # prefetch the next batch/state only when both fit on disk together
            pre = threading.Thread(target=fetch_dem, args=(nfirst - bneed,), daemon=True); pre.start()
        subprocess.run([sys.executable, '-I', os.path.join(HERE, 'run_state.py'), udir, data, dem, out, '--jobs', jobs, '--only', ','.join(u['slug'] for u in todo)], env=env)
        if pre: pre.join()
    missing = [u['slug'] for u in us if not os.path.exists(os.path.join(out, f"manifest-{u['slug']}.json"))]
    if missing:   # still failing alone (Cook, Harris: millions of buildings): cut into 0.25-degree pieces and bake those
        us = split_units(st, udir, missing)
        todo = [u for u in us if not os.path.exists(os.path.join(out, f"manifest-{u['slug']}.json"))]
        bneed = cells(todo); evict(bneed); fetch_dem(bneed); log(st, 'split', missing, 'into', len(todo), 'pieces')
        subprocess.run([sys.executable, '-I', os.path.join(HERE, 'run_state.py'), udir, data, dem, out, '--jobs', '2', '--only', ','.join(u['slug'] for u in todo)], env=env)
        missing = [u['slug'] for u in us if not os.path.exists(os.path.join(out, f"manifest-{u['slug']}.json"))]
    if missing: log(st, 'INCOMPLETE', len(missing), 'units missing, e.g.', missing[:5]); continue
    if fin: fin.join()
    fin = threading.Thread(target=finish_safe, args=(st, out, us, need, t0, done, env)); fin.st = st; fin.start()
if fin: fin.join()
log('pass finished')
