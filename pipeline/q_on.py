"""Ontario units in the q_us_counties.py layout, clipped to a corridor box.
python3 -I q_on.py <root> <name> x0 y0 x1 y1  -> <root>/<name>/counties/*.geojson + index.json, <root>/<name>/state.geojson
Units are Overture's Ontario county-level divisions (census divisions), clipped to the box."""
import sys, json, os, pyarrow.compute as pc
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__))); import ov, shapely
from shapely.geometry import box, mapping
root, name = sys.argv[1:3]; bb = tuple(map(float, sys.argv[3:7])); B = box(*bb)
tb = ov.read('divisions', 'division_area', bb, ['id', 'names', 'subtype', 'region', 'class', 'geometry'],
             (pc.field('country') == 'CA') & (pc.field('region') == 'CA-ON') & pc.field('subtype').isin(['county', 'region']) & (pc.field('class') == 'land'))
d = os.path.join(root, name, 'counties'); os.makedirs(d, exist_ok=True); idx = []; seen = set(); prov = None
for r in tb.to_pylist():
    g = shapely.from_wkb(r['geometry'])
    if r['subtype'] == 'region': prov = g.intersection(B); continue
    g = g.intersection(B)
    if g.is_empty or g.area < 1e-6: continue
    nm = r['names']['primary']; slug = ''.join(ch for ch in nm.lower().replace(' ', '-') if ch.isalnum() or ch == '-')
    while slug in seen: slug += '-x'
    seen.add(slug)
    json.dump({"type": "Feature", "properties": {"id": r['id'], "name": nm}, "geometry": mapping(g)}, open(os.path.join(d, slug + '.geojson'), 'w'))
    idx.append(dict(slug=slug, name=nm, id=r['id'], bbox=list(g.bounds), area=g.area))
idx.sort(key=lambda x: x['slug']); json.dump(idx, open(os.path.join(d, 'index.json'), 'w'), indent=0)
json.dump({"type": "Feature", "properties": {"name": "Ontario " + name}, "geometry": mapping(prov)}, open(os.path.join(root, name, 'state.geojson'), 'w'))
print(name, 'units', len(idx), 'area', round(sum(i['area'] for i in idx), 2), [i['slug'] for i in idx])
