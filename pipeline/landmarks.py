"""Landmark records and corrections: the notes system for the map.

registry/landmarks/<slug>.json   one hand-edited record per landmark (keyed by Overture GERS id, which survives releases)
registry/corrections.json         fixes applied on every bake (by GERS id or osm:<id>)

python3 -I pipeline/landmarks.py validate                     check every record and correction
python3 -I pipeline/landmarks.py status [out.md]              landmark table by tier and checklist progress
python3 -I pipeline/landmarks.py new <slug> <gers-or-osm> <name> [region]   start a record from the template
python3 -I pipeline/landmarks.py log <slug> "<what changed>" [by]           append a dated log line
"""
import json, os, sys, time, glob
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..')
LDIR = os.path.join(ROOT, 'registry', 'landmarks'); CORR = os.path.join(ROOT, 'registry', 'corrections.json')
TIERS = {0: 'not built', 1: 'generic massing', 2: 'data-accurate massing', 3: 'kit-dressed by rules', 4: 'hand-tuned', 5: 'hand-crafted hero model'}
STATUS = ('todo', 'in-progress', 'needs-review', 'verified', 'perfect')
CHECK = ('footprint', 'height', 'roof', 'facade', 'entrances', 'surroundings', 'colliders', 'lods', 'phone')
CHECK_HELP = {'footprint': 'matches survey/OSM outline and aerial', 'height': 'LiDAR or documented height, roof parts included',
              'roof': 'form and parts match overhead photos', 'facade': 'materials, window rhythm, trim from photos (original art, no logos)',
              'entrances': 'real doors and paths only', 'surroundings': 'terrain grade, paths, trees, water edge',
              'colliders': 'walls, steps, furniture; held decks stay held', 'lods': 'silhouette survives far LOD and overview, no pop',
              'phone': 'walk + zoom on iPhone: p95 <= 17 ms, no swaps or shimmer'}
CHECK_STATES = ('todo', 'in-progress', 'done', 'n/a')
CORR_FIELDS = {'height': float, 'minHeight': float, 'roof': str, 'kind': str, 'name': str, 'hide': bool, 'tier': int}

def today(): return time.strftime('%Y-%m-%d')
def template(slug, ident, name, region='dane'):
    gid, osm = (None, ident[4:]) if ident.startswith('osm:') else (ident, None)
    return dict(slug=slug, name=name, id=gid, osm=osm, region=region, tier=1, status='todo',
                asset=dict(kind='none', path=None, notes=''),
                checklist={k: dict(state='todo', note='', date=None) for k in CHECK},
                references=[], issues=[], log=[dict(date=today(), by='claude', what='record created')])

def load_all():
    recs = []
    for f in sorted(glob.glob(os.path.join(LDIR, '*.json'))):
        r = json.load(open(f)); r['_file'] = f; recs.append(r)
    return recs
def load_corrections(): return json.load(open(CORR)) if os.path.exists(CORR) else []

def validate():
    errs = []; ids = {}
    for r in load_all():
        f = os.path.basename(r['_file'])
        if r.get('slug') + '.json' != f: errs.append(f'{f}: slug does not match file name')
        if not (r.get('id') or r.get('osm')): errs.append(f'{f}: needs id (GERS) or osm')
        if r.get('tier') not in TIERS: errs.append(f'{f}: tier must be 0-5')
        if r.get('status') not in STATUS: errs.append(f'{f}: status must be one of {STATUS}')
        for k in CHECK:
            if r.get('checklist', {}).get(k, {}).get('state') not in CHECK_STATES: errs.append(f'{f}: checklist.{k}.state invalid')
        if r.get('status') == 'perfect' and any(r['checklist'][k]['state'] not in ('done', 'n/a') for k in CHECK): errs.append(f'{f}: perfect needs every checklist item done')
        key = r.get('id') or 'osm:' + r.get('osm', '')
        if key in ids: errs.append(f'{f}: same building as {ids[key]}')
        ids[key] = f
    for i, c in enumerate(load_corrections()):
        if not c.get('id'): errs.append(f'correction {i}: needs id')
        for k, v in c.get('set', {}).items():
            if k not in CORR_FIELDS: errs.append(f'correction {i}: unknown field {k}')
        if not c.get('reason'): errs.append(f'correction {i}: needs a reason')
    return errs

def status_md():
    recs = load_all(); L = [f'# Landmark status ({today()})', '', f'{len(recs)} landmark records. Tier: ' + ', '.join(f'{k} {v}' for k, v in TIERS.items()) + '.', '']
    L += ['| Landmark | Tier | Status | Checklist done | Open issues | Last change |', '| --- | --- | --- | --- | --- | --- |']
    for r in sorted(recs, key=lambda r: (-r['tier'], r['name'])):
        done = sum(1 for k in CHECK if r['checklist'][k]['state'] in ('done', 'n/a'))
        last = r['log'][-1] if r['log'] else {'date': '', 'what': ''}
        L.append(f"| {r['name']} | {r['tier']} | {r['status']} | {done}/{len(CHECK)} | {len([i for i in r['issues'] if not i.get('closed')])} | {last['date']} {last['what'][:60]} |")
    L += ['', f'{len(load_corrections())} corrections in registry/corrections.json.']
    return '\n'.join(L) + '\n'

if __name__ == '__main__':
    cmd = sys.argv[1] if len(sys.argv) > 1 else 'status'
    if cmd == 'validate':
        e = validate(); print('\n'.join(e) or 'ok'); sys.exit(1 if e else 0)
    if cmd == 'status':
        s = status_md()
        if len(sys.argv) > 2: open(sys.argv[2], 'w').write(s)
        print(s)
    if cmd == 'new':
        slug, ident, name = sys.argv[2:5]; reg = sys.argv[5] if len(sys.argv) > 5 else 'dane'
        p = os.path.join(LDIR, slug + '.json'); assert not os.path.exists(p), 'exists'
        json.dump(template(slug, ident, name, reg), open(p, 'w'), indent=2); print(p)
    if cmd == 'log':
        slug, what = sys.argv[2:4]; by = sys.argv[4] if len(sys.argv) > 4 else 'claude'
        p = os.path.join(LDIR, slug + '.json'); r = json.load(open(p)); r['log'].append(dict(date=today(), by=by, what=what))
        json.dump(r, open(p, 'w'), indent=2); print('logged')
