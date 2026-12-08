"""python3 -I q_pr.py <us_root>  -> <us_root>/pr/ in the q_us_counties.py layout. Puerto Rico is its own Overture country:
its 78 municipios are subtype 'region' and the island outline is the land 'dependency'."""
import sys, json, os, pyarrow.compute as pc
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__))); import ov, shapely
root = sys.argv[1]; d = os.path.join(root, 'pr', 'counties'); os.makedirs(d, exist_ok=True)
tb = ov.read('divisions', 'division_area', (-68, 17.5, -65, 19), ['id', 'names', 'subtype', 'class', 'geometry'],
             (pc.field('country') == 'PR') & pc.field('subtype').isin(['region', 'dependency']) & (pc.field('class') == 'land'))
idx = []; seen = set()
for r in tb.to_pylist():
    g = shapely.from_wkb(r['geometry']); name = r['names']['primary']
    if r['subtype'] == 'dependency':
        json.dump({"type": "Feature", "properties": {"name": name}, "geometry": shapely.geometry.mapping(g)}, open(os.path.join(root, 'pr', 'state.geojson'), 'w')); continue
    slug = ''.join(ch for ch in name.lower().replace(' ', '-') if ch.isalnum() or ch == '-')
    while slug in seen: slug += '-x'
    seen.add(slug)
    json.dump({"type": "Feature", "properties": {"id": r['id'], "name": name}, "geometry": shapely.geometry.mapping(g)}, open(os.path.join(d, slug + '.geojson'), 'w'))
    idx.append(dict(slug=slug, name=name, id=r['id'], bbox=list(g.bounds), area=g.area))
idx.sort(key=lambda x: x['slug']); json.dump(idx, open(os.path.join(d, 'index.json'), 'w'), indent=0)
print('pr units', len(idx))
