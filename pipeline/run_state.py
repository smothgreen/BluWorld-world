"""Bake a state county by county, resumable.
python3 -I run_state.py <state_dir with counties/index.json> <data_dir> <dem_dir> <out_dir> [--registry madison-registry.csv] [--only slug,slug]
Per county: fetch the five Overture layers for its bbox (+0.012 deg so border tiles are complete), then bake its z16 tiles,
skipping tiles another county already wrote. Logs to <out_dir>/run.log; a county is done when manifest-<slug>.json exists.
"""
import json, os, subprocess, sys, time, threading
from concurrent.futures import ThreadPoolExecutor
HERE = os.path.dirname(os.path.abspath(__file__))
a = sys.argv[1:]; sdir, data, dem, out = a[:4]
reg = a[a.index('--registry') + 1] if '--registry' in a else ''
only = a[a.index('--only') + 1].split(',') if '--only' in a else None
rebake = '--rebake' in a
jobs = int(a[a.index('--jobs') + 1]) if '--jobs' in a else 1   # counties baked at once   # re-run every county over existing tiles; unchanged tiles are left untouched
LAYERS = [('buildings', 'building', 'buildings', 'id,names,sources,height,num_floors,min_height,subtype,class,roof_shape,roof_height,is_underground,has_parts,geometry,bbox'),
          ('transportation', 'segment', 'segments', 'id,names,subtype,class,subclass,road_flags,width_rules,level_rules,geometry,bbox'),
          ('base', 'water', 'water', 'id,names,subtype,class,is_intermittent,geometry,bbox'),
          ('base', 'land_cover', 'landcover', 'id,subtype,geometry,bbox'),
          ('base', 'land_use', 'landuse', 'id,names,subtype,class,surface,geometry,bbox')]
os.makedirs(out, exist_ok=True); os.makedirs(data, exist_ok=True)
LK = threading.Lock()
BSEM = threading.Semaphore(int(os.environ.get('BW_FETCH_BUILDINGS', '2')))   # a buildings fetch peaks near 4 GB; at most two at once on a 15 GB box
def log(*m):
    s = time.strftime('%H:%M:%S ') + ' '.join(map(str, m))
    with LK: print(s, flush=True); open(os.path.join(out, 'run.log'), 'a').write(s + '\n')
idx = json.load(open(os.path.join(sdir, 'counties', 'index.json')))
idx.sort(key=lambda c: -c['area'] if False else c['slug'])
def one(c):
    slug = c['slug']
    if only and slug not in only: return
    if os.path.exists(os.path.join(out, f'manifest-{slug}.json')) and not rebake: return
    t = time.time(); x0, y0, x1, y1 = c['bbox']; p = 0.012; bb = f'{x0 - p},{y0 - p},{x1 + p},{y1 + p}'
    def fetch(L):
        th, ty, nm, cols = L; f = os.path.join(data, f'{slug}-{nm}.parquet')
        if os.path.exists(f): return None
        for attempt in range(4):
            if nm == 'buildings': BSEM.acquire()
            try: rr = subprocess.run([sys.executable, '-I', os.path.join(HERE, 'fetch_layer.py'), th, ty, bb, f + '.part', cols], capture_output=True, text=True)
            finally:
                if nm == 'buildings': BSEM.release()
            if rr.returncode == 0: os.replace(f + '.part', f); return None
            time.sleep(20 * (attempt + 1))
        return f'{nm}: {rr.stderr[-400:]}'
    with ThreadPoolExecutor(len(LAYERS)) as fx: errs = [e for e in fx.map(fetch, LAYERS) if e]   # five layers at once: each is mostly S3 latency
    if errs: log('FAIL fetch', slug, errs[0]); return
    tf = time.time() - t
    env = dict(os.environ, BW_DEM_DIR=dem, BW_PROCS=os.environ.get('BW_PROCS', str(max(1, (os.cpu_count() or 2) // jobs))))
    cmd = [sys.executable, '-I', os.path.join(HERE, 'bake.py'), slug, os.path.join(sdir, 'counties', f'{slug}.geojson'), data, out, '--no-overview'] + ([] if rebake else ['--skip-existing'])
    if reg: cmd += ['--madison-registry', reg]
    r = subprocess.run(cmd, env=env, capture_output=True, text=True)
    if r.returncode: log('FAIL', slug, r.stderr[-800:]); return
    tot = json.loads(r.stdout.strip().splitlines()[-1])['totals']
    if os.environ.get('BW_DROP_DATA') == '1':
        for _, _, nm, _ in LAYERS: os.remove(os.path.join(data, f'{slug}-{nm}.parquet'))
    log('done', slug, 'fetch', round(tf), 's bake', round(time.time() - t - tf), 's tiles bytes', tot['bytes'], 'buildings', tot['b'], 'changed', tot.get('changed', 0), 'unchanged', tot.get('unchanged', 0))
def safe(c):
    try: one(c)
    except Exception as e: log('FAIL', c['slug'], repr(e)[:400])
with ThreadPoolExecutor(jobs) as ex: list(ex.map(safe, sorted(idx, key=lambda c: -c['area'])))
# second chance, one at a time: big metro counties (Cook, Los Angeles) can run out of memory next to three other bakes
left = [c for c in idx if not os.path.exists(os.path.join(out, f"manifest-{c['slug']}.json")) and (not only or c['slug'] in only)]
if left and jobs > 1:
    log('retrying alone', len(left), [c['slug'] for c in left][:10]); jobs = 1
    for c in left: safe(c)
log('state pass finished')
