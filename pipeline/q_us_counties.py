"""python3 -I q_us_counties.py <out_root>  -> <out_root>/<st>/counties/*.geojson + index.json, <out_root>/<st>/state.geojson
One pass over Overture divisions for every US county (and county-equivalent) and state. States with no county areas
(rare in Overture) fall back to the state polygon as a single unit."""
import sys, json, os, pyarrow.compute as pc
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__))); import ov, shapely
root = sys.argv[1]; os.makedirs(root, exist_ok=True)
tb = ov.read('divisions', 'division_area', (-180, -90, 180, 90), ['id', 'names', 'subtype', 'region', 'class', 'geometry'],
             (pc.field('country') == 'US') & pc.field('subtype').isin(['county', 'region']))
by = {}; states = {}
for r in tb.to_pylist():
    if r['class'] not in (None, 'land') or not r['region']: continue
    st = r['region'].split('-')[-1].lower(); g = shapely.from_wkb(r['geometry'])
    if r['subtype'] == 'region': states[st] = (r['names']['primary'], g); continue
    by.setdefault(st, []).append((r, g))
summary = {}
for st, (sname, sg) in states.items():
    d = os.path.join(root, st, 'counties'); os.makedirs(d, exist_ok=True)
    json.dump({"type": "Feature", "properties": {"name": sname}, "geometry": shapely.geometry.mapping(sg)}, open(os.path.join(root, st, 'state.geojson'), 'w'))
    items = by.get(st) or [({'id': st, 'names': {'primary': sname}}, sg)]
    idx = []; seen = set()
    for r, g in items:
        name = r['names']['primary']; slug = ''.join(ch for ch in name.lower().replace(' county', '').replace(' ', '-') if ch.isalnum() or ch == '-')
        while slug in seen: slug += '-x'
        seen.add(slug)
        json.dump({"type": "Feature", "properties": {"id": r['id'], "name": name}, "geometry": shapely.geometry.mapping(g)}, open(os.path.join(d, slug + '.geojson'), 'w'))
        idx.append(dict(slug=slug, name=name, id=r['id'], bbox=list(g.bounds), area=g.area))
    idx.sort(key=lambda x: x['slug']); json.dump(idx, open(os.path.join(d, 'index.json'), 'w'), indent=0)
    summary[st] = dict(name=sname, units=len(idx), bbox=list(sg.bounds))
json.dump(summary, open(os.path.join(root, 'states.json'), 'w'), indent=1)
print(len(summary), sorted((k, v['units']) for k, v in summary.items()))
