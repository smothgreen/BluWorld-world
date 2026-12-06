"""Bake a state county by county, resumable.
python3 -I run_state.py <state_dir with counties/index.json> <data_dir> <dem_dir> <out_dir> [--registry madison-registry.csv] [--only slug,slug]
Per county: fetch the five Overture layers for its bbox (+0.012 deg so border tiles are complete), then bake its z16 tiles,
skipping tiles another county already wrote. Logs to <out_dir>/run.log; a county is done when manifest-<slug>.json exists.
"""
import json, os, subprocess, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
a = sys.argv[1:]; sdir, data, dem, out = a[:4]
reg = a[a.index('--registry') + 1] if '--registry' in a else ''
only = a[a.index('--only') + 1].split(',') if '--only' in a else None
rebake = '--rebake' in a   # re-run every county over existing tiles; unchanged tiles are left untouched
LAYERS = [('buildings', 'building', 'buildings', 'id,names,sources,height,num_floors,min_height,subtype,class,roof_shape,roof_height,is_underground,has_parts,geometry,bbox'),
          ('transportation', 'segment', 'segments', 'id,names,subtype,class,subclass,road_flags,width_rules,level_rules,geometry,bbox'),
          ('base', 'water', 'water', 'id,names,subtype,class,is_intermittent,geometry,bbox'),
          ('base', 'land_cover', 'landcover', 'id,subtype,geometry,bbox'),
          ('base', 'land_use', 'landuse', 'id,names,subtype,class,surface,geometry,bbox')]
os.makedirs(out, exist_ok=True); os.makedirs(data, exist_ok=True)
def log(*m):
    s = time.strftime('%H:%M:%S ') + ' '.join(map(str, m)); print(s, flush=True); open(os.path.join(out, 'run.log'), 'a').write(s + '\n')
idx = json.load(open(os.path.join(sdir, 'counties', 'index.json')))
idx.sort(key=lambda c: -c['area'] if False else c['slug'])
for c in idx:
    slug = c['slug']
    if only and slug not in only: continue
    if os.path.exists(os.path.join(out, f'manifest-{slug}.json')) and not rebake: continue
    t = time.time(); x0, y0, x1, y1 = c['bbox']; p = 0.012; bb = f'{x0 - p},{y0 - p},{x1 + p},{y1 + p}'
    for th, ty, nm, cols in LAYERS:
        f = os.path.join(data, f'{slug}-{nm}.parquet')
        if not os.path.exists(f):
            subprocess.run([sys.executable, '-I', os.path.join(HERE, 'fetch_layer.py'), th, ty, bb, f + '.part', cols], check=True, capture_output=True)
            os.replace(f + '.part', f)
    tf = time.time() - t
    env = dict(os.environ, BW_DEM_DIR=dem)
    cmd = [sys.executable, '-I', os.path.join(HERE, 'bake.py'), slug, os.path.join(sdir, 'counties', f'{slug}.geojson'), data, out, '--no-overview'] + ([] if rebake else ['--skip-existing'])
    if reg: cmd += ['--madison-registry', reg]
    r = subprocess.run(cmd, env=env, capture_output=True, text=True)
    if r.returncode: log('FAIL', slug, r.stderr[-800:]); continue
    tot = json.loads(r.stdout.strip().splitlines()[-1])['totals']
    log('done', slug, 'fetch', round(tf), 's bake', round(time.time() - t - tf), 's tiles bytes', tot['bytes'], 'buildings', tot['b'], 'changed', tot.get('changed', 0), 'unchanged', tot.get('unchanged', 0))
log('state pass finished')
