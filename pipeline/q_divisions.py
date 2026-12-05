"""python3 -I q_divisions.py <region e.g. US-WI> <subtype county|region> <out_dir>  -> one geojson per division + index.json"""
import sys, json, os, pyarrow.compute as pc
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__))); import ov, shapely
reg, sub, out = sys.argv[1:4]; os.makedirs(out, exist_ok=True)
tb = ov.read('divisions', 'division_area', (-180, -90, 180, 90), ['id', 'names', 'subtype', 'region', 'class', 'geometry', 'bbox'],
             (pc.field('subtype') == sub) & (pc.field('region') == reg) & (pc.field('country') == 'US'))
idx = []
for r in tb.to_pylist():
    if r['class'] not in (None, 'land'): continue
    name = r['names']['primary']; slug = name.lower().replace(' county', '').replace(' ', '-').replace('.', '')
    g = shapely.from_wkb(r['geometry']); json.dump({"type": "Feature", "properties": {"id": r['id'], "name": name}, "geometry": shapely.geometry.mapping(g)}, open(f'{out}/{slug}.geojson', 'w'))
    idx.append(dict(slug=slug, name=name, id=r['id'], bbox=list(g.bounds), area=g.area))
idx.sort(key=lambda d: d['slug']); json.dump(idx, open(f'{out}/index.json', 'w'), indent=0); print(len(idx), [d['slug'] for d in idx][:80])
