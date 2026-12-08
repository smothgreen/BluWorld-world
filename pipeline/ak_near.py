"""Alaska near-town units: everything within BUF km of an Overture road segment or building, clipped to the Alaska land
outline west of the antimeridian (the far-west Aleutians east of 180 are left for later), cut into 1-degree pieces.
python3 -I ak_near.py <us_root> <out_root> [buf_km]  -> <out_root>/ak/counties/*.geojson + index.json (run_us.py layout)"""
import json, math, os, sys
import numpy as np, shapely
from shapely.geometry import shape, box, mapping
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__))); import ov
us, out = sys.argv[1:3]; BUF = float(sys.argv[3]) if len(sys.argv) > 3 else 3.0
ak = shape(json.load(open(os.path.join(us, 'ak', 'state.geojson')))['geometry']).intersection(box(-180, 50, -129, 72))
BB = (-180, 50, -129, 72); pts = []
import pyarrow.compute as pc
SKIP = ['path', 'footway', 'track', 'cycleway', 'bridleway', 'steps', 'unknown']   # backcountry trails would cover a third of the state
for theme, typ, f in (('transportation', 'segment', (pc.field('subtype') == 'road') & ~pc.field('class').isin(SKIP)), ('buildings', 'building', None)):
    if typ == 'segment':   # sample along each road (its bbox would fill a whole diagonal rectangle)
        t = ov.read(theme, typ, BB, ['geometry'], f).column('geometry').to_pylist()
        for g in shapely.from_wkb(t):
            n = max(2, int(g.length / 0.002) + 1)
            for q in shapely.line_interpolate_point(g, np.linspace(0, g.length, n)): pts.append((q.x, q.y, 0, 0))
    else:
        t = ov.read(theme, typ, BB, ['bbox'], f).column('bbox').to_pylist()
        pts += [((b['xmin'] + b['xmax']) / 2, (b['ymin'] + b['ymax']) / 2, b['xmax'] - b['xmin'], b['ymax'] - b['ymin']) for b in t]
    print(typ, len(t), flush=True)
# rasterise onto a ~1 km grid, dilate by BUF, polygonise via cell boxes merged per row run
R = 0.005; lat_c = 61.0; kx = R / math.cos(math.radians(lat_c))
nx = int((BB[2] - BB[0]) / kx) + 1; ny = int((BB[3] - BB[1]) / R) + 1; m = np.zeros((ny, nx), bool)
for x, y, w, h in pts:
    i0 = int((x - w / 2 - BB[0]) / kx); i1 = int((x + w / 2 - BB[0]) / kx); j0 = int((y - h / 2 - BB[1]) / R); j1 = int((y + h / 2 - BB[1]) / R)
    m[max(j0, 0):min(j1, ny - 1) + 1, max(i0, 0):min(i1, nx - 1) + 1] = True
r = max(1, int(round(BUF / (R * 111))))
def dilate(a, r):   # square dilation with a summed-area table (no scipy here)
    c = np.pad(a.astype(np.int32), ((r + 1, r), (r + 1, r))).cumsum(0).cumsum(1)
    return (c[2 * r + 1:, 2 * r + 1:] - c[:-2 * r - 1, 2 * r + 1:] - c[2 * r + 1:, :-2 * r - 1] + c[:-2 * r - 1, :-2 * r - 1]) > 0
m = dilate(m, r)
boxes = []
for j in range(ny):
    row = m[j]; i = 0
    while i < nx:
        if row[i]:
            k = i
            while k < nx and row[k]: k += 1
            boxes.append(box(BB[0] + i * kx, BB[1] + j * R, BB[0] + k * kx, BB[1] + (j + 1) * R)); i = k
        else: i += 1
near = shapely.union_all(boxes).intersection(ak)
print('near area deg2', round(near.area, 2), 'of', round(ak.area, 2), flush=True)
d = os.path.join(out, 'ak', 'counties'); os.makedirs(d, exist_ok=True); idx = []
x0, y0, x1, y1 = near.bounds
for i in range(math.floor(x0), math.ceil(x1)):
    for j in range(math.floor(y0), math.ceil(y1)):
        p = near.intersection(box(i, j, i + 1, j + 1))
        if p.is_empty or p.area < 1e-7: continue
        slug = f'near-{abs(i)}-{j}'
        json.dump({"type": "Feature", "properties": {"name": slug}, "geometry": mapping(p)}, open(os.path.join(d, slug + '.geojson'), 'w'))
        idx.append(dict(slug=slug, name=slug, bbox=list(p.bounds), area=p.area))
json.dump(idx, open(os.path.join(d, 'index.json'), 'w'))
json.dump({"type": "Feature", "properties": {"name": "Alaska"}, "geometry": mapping(ak)}, open(os.path.join(out, 'ak', 'state.geojson'), 'w'))
json.dump({"type": "Feature", "properties": {"name": "Alaska near-town"}, "geometry": mapping(near)}, open(os.path.join(out, 'ak', 'near.geojson'), 'w'))
print('units', len(idx))
