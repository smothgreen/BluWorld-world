"""BluWorld national tile bake, v1 (BWT1).

python3 -I bake.py <region> <boundary.geojson> <data_dir> <out_dir> [--madison-registry building-fidelity.csv] [--only x,y,...]

Reads pinned Overture layers (parquet, fetched by fetch_layer.py), USGS 3DEP 1/3" DEM GeoTIFFs and, optionally,
the Madison building-fidelity registry (for its measured LiDAR heights and crafted tiers). Writes one zlib-compressed
binary tile per z16 XYZ tile that touches the boundary (plus a one-tile border), a z12 overview level, a manifest
and a building registry. Deterministic: same inputs -> byte-identical tiles. Format: see TILE-FORMAT-BWT1.md.
"""
import glob, hashlib, json, math, os, struct, sys, time, zlib, csv, uuid
from multiprocessing import Pool
import numpy as np, pyarrow.parquet as pq, rasterio, shapely
from shapely import STRtree
from shapely.geometry import box, shape, Point
from shapely.ops import transform as sh_transform

VERSION = 1
Z = 16; ZO = 12
HM = 65          # heightmap samples per side (z16)
LC = 32          # land-cover cells per side (z16)
HMO = 129; LCO = 128   # z12 overview grids
Q = 0.02         # metres per i16 unit for geometry (+-655 m around the tile centre)

# ---------------- tile maths ----------------
def lonlat_to_tile(lon, lat, z):
    n = 2 ** z; x = (lon + 180) / 360 * n
    y = (1 - math.asinh(math.tan(math.radians(lat))) / math.pi) / 2 * n
    return x, y
def tile_bounds(x, y, z):
    n = 2 ** z
    def lat(yy): return math.degrees(math.atan(math.sinh(math.pi * (1 - 2 * yy / n))))
    return (x / n * 360 - 180, lat(y + 1), (x + 1) / n * 360 - 180, lat(y))   # lon0, lat0, lon1, lat1
_a = 6378137.0; _f = 1 / 298.257223563; _e2 = _f * (2 - _f)
def frame(lat0):
    phi = math.radians(lat0); D = 1 - _e2 * math.sin(phi) ** 2
    return math.radians(1) * _a * math.cos(phi) / math.sqrt(D), math.radians(1) * _a * (1 - _e2) / D ** 1.5   # m per deg lon, lat

# ---------------- classes ----------------
LCC = dict(unknown=0, water=1, forest=2, shrub=3, grass=4, crop=5, wetland=6, barren=7, urban=8, lawn=9, park=10,
           paved=11, sand=12, golf=13, pitch=14, farmyard=15)
LANDCOVER = dict(forest='forest', shrub='shrub', grass='grass', crop='crop', wetland='wetland', barren='barren', urban='urban',
                 moss='grass', mangrove='wetland', snow='barren')
def landuse_class(sub, cls):
    if sub == 'golf': return 'sand' if cls == 'bunker' else 'golf'
    if cls in ('pitch', 'track', 'playground'): return 'pitch'
    if sub == 'protected': return None   # national forests, reserves, tribal land: let land cover decide (was flat park green)
    if sub in ('park', 'recreation', 'managed', 'cemetery') or cls in ('grass', 'meadow', 'village_green'): return 'park'
    if sub == 'agriculture': return 'farmyard' if cls == 'farmyard' else 'crop'
    if sub == 'residential': return 'lawn'
    if sub in ('developed', 'pedestrian', 'transportation') or cls in ('commercial', 'retail', 'industrial', 'parking'): return 'paved'
    if cls in ('wood', 'forest'): return 'forest'
    if cls in ('wetland',): return 'wetland'
    return None
ROAD = {  # class -> (code, width m)
    'motorway': (1, 15), 'trunk': (2, 13), 'primary': (3, 11), 'secondary': (4, 9.5), 'tertiary': (5, 8), 'residential': (6, 7),
    'unclassified': (7, 6), 'living_street': (6, 6), 'service': (8, 4.5), 'track': (9, 3), 'footway': (10, 2), 'sidewalk': (10, 2),
    'crosswalk': (11, 3), 'path': (12, 1.8), 'cycleway': (13, 2.5), 'steps': (14, 2), 'bridleway': (12, 2), 'pedestrian': (15, 6),
    'unknown': (7, 5)}
RAIL = 20
KIND = dict(generic=0, house=1, shop=2, apartments=3, commercial=4, industrial=5, garage=6, shed=7, barn=8, office=9, school=10,
            university=11, church=12, civic=13, hospital=14, hotel=15, roof=16, dormitory=17, stadium=18, farm=19)
KIND_OF = {'house': 'house', 'detached': 'house', 'semidetached_house': 'house', 'bungalow': 'house', 'terrace': 'house', 'cabin': 'house',
           'residential': 'apartments', 'apartments': 'apartments', 'dormitory': 'dormitory', 'retail': 'shop', 'supermarket': 'shop',
           'commercial': 'commercial', 'industrial': 'industrial', 'warehouse': 'industrial', 'manufacture': 'industrial',
           'garage': 'garage', 'garages': 'garage', 'carport': 'garage', 'shed': 'shed', 'hut': 'shed', 'barn': 'barn', 'farm_auxiliary': 'barn',
           'silo': 'barn', 'farm': 'farm', 'office': 'office', 'school': 'school', 'kindergarten': 'school', 'university': 'university',
           'college': 'university', 'church': 'church', 'chapel': 'church', 'cathedral': 'church', 'religious': 'church', 'mosque': 'church',
           'temple': 'church', 'synagogue': 'church', 'civic': 'civic', 'government': 'civic', 'public': 'civic', 'fire_station': 'civic',
           'library': 'civic', 'hospital': 'hospital', 'hotel': 'hotel', 'roof': 'roof', 'shelter': 'roof', 'grandstand': 'stadium',
           'stadium': 'stadium', 'sports_centre': 'stadium'}
FALLBACK_H = dict(house=7.0, garage=3.5, shed=3.0, barn=8.0, roof=4.0, apartments=12.0, dormitory=18.0, industrial=8.0, commercial=8.0,
                  shop=6.0, office=12.0, school=9.0, university=14.0, church=12.0, civic=10.0, hospital=18.0, hotel=15.0, stadium=15.0,
                  farm=7.0, generic=7.0)
ROOF = dict(none=0, flat=1, gabled=2, hipped=3, pyramidal=4, gambrel=5, mansard=6, saltbox=7, dome=8, onion=9, round=10, skillion=11, spherical=12)
HSRC = dict(lidar=0, osm_height=1, osm_levels=2, esri=3, ml=4, fallback=5, usgs_lidar=6, correction=7)

def fnv(s):
    h = 2166136261
    for ch in s: h ^= ord(ch); h = (h * 16777619) & 0xffffffff
    return h & 0x7fffffff
def hrand(*k):   # deterministic [0,1)
    return (int(hashlib.blake2b(repr(k).encode(), digest_size=8).hexdigest(), 16) >> 11) / float(1 << 53)

# ---------------- globals (filled before fork) ----------------
G = {}

REGDIR = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'registry')

def load_notes():
    """Corrections (applied to every bake) and landmark records (tier overrides), keyed by GERS id or osm:<id>."""
    corr, lm = {}, {}
    cp = os.path.join(REGDIR, 'corrections.json')
    if os.path.exists(cp):
        for c in json.load(open(cp)): corr.setdefault(c['id'], {}).update(c.get('set', {}))
    for f in sorted(glob.glob(os.path.join(REGDIR, 'landmarks', '*.json'))):
        r = json.load(open(f))
        for k in ([r['id']] if r.get('id') else []) + (['osm:' + r['osm']] if r.get('osm') else []): lm[k] = r
    return corr, lm

def load(region, boundary, data, registry):
    t = time.time()
    CORR, LM = load_notes(); G['notes'] = dict(corrections=len(CORR), landmarks=len({id(v) for v in LM.values()}))
    B = shape(json.load(open(boundary))['geometry']); G['boundary'] = B
    # DEM mosaic over the boundary bbox (+0.01 deg)
    x0, y0, x1, y1 = B.bounds; pad = 0.02; bb = (x0 - pad, y0 - pad, x1 + pad, y1 + pad)
    res = 1 / 10800; W = int(round((bb[2] - bb[0]) / res)) + 1; H = int(round((bb[3] - bb[1]) / res)) + 1
    dem = np.full((H, W), np.nan, np.float32)
    for f in sorted(glob.glob(os.path.join(os.environ.get('BW_DEM_DIR', data), 'USGS_13_*.tif'))):
        with rasterio.open(f) as d:
            if d.bounds.right < bb[0] or d.bounds.left > bb[2] or d.bounds.top < bb[1] or d.bounds.bottom > bb[3]: continue
            win = rasterio.windows.from_bounds(*bb, transform=d.transform).round_offsets().round_lengths()
            a = d.read(1, window=win, boundless=True, fill_value=d.nodata).astype(np.float32); a[a <= -1e5] = np.nan
            wt = d.window_transform(win)
            c0 = int(round((wt.c - bb[0]) / res)); r0 = int(round((bb[3] - wt.f) / res))
            rs, cs = max(r0, 0), max(c0, 0); re, ce = min(r0 + a.shape[0], H), min(c0 + a.shape[1], W)
            sub = a[rs - r0:re - r0, cs - c0:ce - c0]; tgt = dem[rs:re, cs:ce]; m = np.isnan(tgt); tgt[m] = sub[m]
    G['dem'] = dem; G['dem_bb'] = bb; G['dem_res'] = res
    print('dem', dem.shape, 'nan', int(np.isnan(dem).sum()), round(time.time() - t, 1), 's', flush=True)
    # Madison registry
    reg = {}
    if registry and os.path.exists(registry):
        for r in csv.DictReader(open(registry, newline='')):
            try: reg[r['osm']] = (float(r['heightM']), r['heightSource'], int(r['tier'] or 0), r['name'])
            except (ValueError, KeyError): pass
    print('madison registry', len(reg), flush=True)
    # buildings
    bt = pq.read_table(os.path.join(data, f'{region}-buildings.parquet')).to_pylist()
    blds = []
    for r in bt:
        if r['is_underground']: continue
        g = shapely.from_wkb(r['geometry'])
        if g.is_empty: continue
        c = g.representative_point()
        osm = next((s['record_id'].split('@')[0] for s in r['sources'] if s['dataset'] == 'OpenStreetMap' and s.get('record_id')), None)
        hsrcs = [s['dataset'] for s in r['sources'] if (s.get('property') or '').startswith('/properties/height')]
        base = r['sources'][0]['dataset'] if r['sources'] else ''
        cls = r['class'] or ''; kind = KIND_OF.get(cls, 'generic')
        tier, name = 1, (r['names'] or {}).get('primary') or ''
        if r['height'] and r['height'] > 0:
            h = float(r['height']); ds_ = hsrcs[0] if hsrcs else base
            hs = {'OpenStreetMap': 'osm_height', 'Esri Community Maps': 'esri', 'Microsoft ML Buildings': 'ml', 'USGS Lidar': 'usgs_lidar'}.get(ds_, 'ml')
        elif r['num_floors']:
            h = r['num_floors'] * 3.2 + 1.0; hs = 'osm_levels'
        else:
            h = FALLBACK_H[kind]; hs = 'fallback'
        if osm and osm in reg:
            rh, rsrc, rtier, rname = reg[osm]
            if rsrc.startswith('LiDAR') or rsrc.startswith('OSM height'):
                h, hs = rh, ('lidar' if rsrc.startswith('LiDAR') else 'osm_height')
            tier = max(tier, rtier); name = name or rname
        # landmark records and corrections win over everything above
        rec = LM.get(r['id']) or (LM.get('osm:' + osm) if osm else None)
        if rec: tier = max(tier, int(rec.get('tier', 1))); name = name or rec.get('name', '')
        cset = dict(CORR.get('osm:' + osm, {}) if osm else {}); cset.update(CORR.get(r['id'], {}))
        if cset.get('hide'): continue
        if 'height' in cset: h, hs = float(cset['height']), 'correction'
        if 'kind' in cset and cset['kind'] in KIND: kind = cset['kind']
        if 'name' in cset: name = cset['name']
        if 'tier' in cset: tier = int(cset['tier'])
        rs_ = cset.get('roof') or r['roof_shape'] or ''
        if rs_ not in ROOF:
            area_m2 = g.area * frame(c.y)[0] * frame(c.y)[1]
            rs_ = 'gabled' if (kind in ('house', 'garage', 'shed', 'barn', 'farm') and area_m2 < 400 and h < 14) else 'flat'
        blds.append(dict(id=r['id'], osm=osm, g=g, lon=c.x, lat=c.y, h=min(h, 400.0), minh=float(cset.get('minHeight', r['min_height'] or 0)), hs=hs, kind=kind,
                         roof=rs_, tier=tier, name=name, src=base, cls=cls))
    G['blds'] = blds
    print('buildings', len(blds), round(time.time() - t, 1), 's', flush=True)
    # roads
    rt = pq.read_table(os.path.join(data, f'{region}-segments.parquet')).to_pylist(); roads = []
    for r in rt:
        flags = set()
        for f_ in (r['road_flags'] or []): flags.update(f_.get('values') or [])
        if 'is_tunnel' in flags: continue
        if r['subtype'] == 'rail': code, w = RAIL, 3.0
        elif r['subtype'] == 'road':
            cl = r['subclass'] if r['subclass'] in ('sidewalk', 'crosswalk') else r['class']
            code, w = ROAD.get(cl or 'unknown', ROAD['unknown'])
        else: continue
        roads.append((shapely.from_wkb(r['geometry']), code, w, 1 if 'is_bridge' in flags else 0, (r['names'] or {}).get('primary') or ''))
    G['roads'] = roads; G['road_tree'] = STRtree([x[0] for x in roads])
    # water
    wt_ = pq.read_table(os.path.join(data, f'{region}-water.parquet')).to_pylist(); wpoly, wline = [], []
    for r in wt_:
        g = shapely.from_wkb(r['geometry'])
        if r['subtype'] == 'human_made' and r['class'] == 'swimming_pool': kind = 2
        else: kind = 1
        if g.geom_type in ('Polygon', 'MultiPolygon'): wpoly.append((g, kind))
        elif g.geom_type in ('LineString', 'MultiLineString') and not r['is_intermittent']:
            wline.append((g, {'river': 12.0, 'canal': 6.0}.get(r['subtype'], 3.0)))
    rbb = (B.bounds[0] - 0.02, B.bounds[1] - 0.02, B.bounds[2] + 0.02, B.bounds[3] + 0.02)
    wpoly = split_big(wpoly, rbb)
    G['wpoly'] = wpoly; G['wpoly_tree'] = STRtree([x[0] for x in wpoly]); G['wline'] = wline; G['wline_tree'] = STRtree([x[0] for x in wline])
    # land cover + land use
    lc = [(shapely.from_wkb(r['geometry']), LANDCOVER.get(r['subtype'])) for r in pq.read_table(os.path.join(data, f'{region}-landcover.parquet')).to_pylist()]
    lc = [x for x in lc if x[1]]
    lu = [(shapely.from_wkb(r['geometry']), landuse_class(r['subtype'], r['class'])) for r in pq.read_table(os.path.join(data, f'{region}-landuse.parquet')).to_pylist()]
    lu = [x for x in lu if x[1] and x[0].geom_type in ('Polygon', 'MultiPolygon')]
    lc = split_big(lc, rbb); lu = split_big(lu, rbb)
    G['lc'] = lc; G['lc_tree'] = STRtree([x[0] for x in lc]); G['lu'] = lu; G['lu_tree'] = STRtree([x[0] for x in lu])
    print('roads', len(roads), 'water', len(wpoly), len(wline), 'landcover', len(lc), 'landuse', len(lu), round(time.time() - t, 1), 's', flush=True)
    # tile assignment
    by = {}
    for i, b in enumerate(blds):
        tx, ty = lonlat_to_tile(b['lon'], b['lat'], Z); by.setdefault((int(tx), int(ty)), []).append(i)
    G['by_tile'] = by
    Bb = B.buffer(0.004)
    x0t, y1t = lonlat_to_tile(B.bounds[0] - 0.01, B.bounds[1] - 0.01, Z); x1t, y0t = lonlat_to_tile(B.bounds[2] + 0.01, B.bounds[3] + 0.01, Z)
    tiles = []
    for x in range(int(x0t), int(x1t) + 1):
        for y in range(int(y0t), int(y1t) + 1):
            if Bb.intersects(box(*tile_bounds(x, y, Z))): tiles.append((x, y))
    G['tiles'] = tiles
    print('z16 tiles', len(tiles), flush=True)

def split_big(items, bb, maxv=1500, cell=0.02):
    """Cut polygons with many vertices into grid pieces inside the region bbox, so per-tile clipping stays cheap
    (Great Lakes and large land-cover polygons have 10^5+ vertices)."""
    out = []
    for g, v in items:
        if g.geom_type not in ('Polygon', 'MultiPolygon') or shapely.get_num_coordinates(g) <= maxv: out.append((g, v)); continue
        x0, y0, x1, y1 = g.bounds; x0, y0, x1, y1 = max(x0, bb[0]), max(y0, bb[1]), min(x1, bb[2]), min(y1, bb[3])
        if x0 >= x1 or y0 >= y1: continue
        gx = np.arange(math.floor(x0 / cell) * cell, x1, cell); gy = np.arange(math.floor(y0 / cell) * cell, y1, cell)
        for a in gx:
            for b in gy:
                piece = shapely.clip_by_rect(g, a, b, a + cell, b + cell)
                for p_ in polys_of(piece):
                    if not p_.is_empty and p_.area > 0: out.append((p_, v))
    return out

def dem_at(lon, lat):
    """Bilinear sample of the DEM mosaic; lon/lat arrays."""
    bb, res, dem = G['dem_bb'], G['dem_res'], G['dem']
    c = (np.asarray(lon) - bb[0]) / res; r = (bb[3] - np.asarray(lat)) / res
    c0 = np.clip(np.floor(c).astype(int), 0, dem.shape[1] - 2); r0 = np.clip(np.floor(r).astype(int), 0, dem.shape[0] - 2)
    fc = np.clip(c - c0, 0, 1); fr = np.clip(r - r0, 0, 1)
    v = (dem[r0, c0] * (1 - fc) * (1 - fr) + dem[r0, c0 + 1] * fc * (1 - fr) + dem[r0 + 1, c0] * (1 - fc) * fr + dem[r0 + 1, c0 + 1] * fc * fr)
    return v

# ---------------- encoding helpers ----------------
class W:
    def __init__(s): s.b = bytearray()
    def p(s, fmt, *v): s.b += struct.pack('<' + fmt, *v)
    def raw(s, x): s.b += x
    def str(s, t):
        e = t.encode('utf-8')[:255]; s.p('B', len(e)); s.b += e

def qring(coords, lon0, lat0, EM, NM):
    a = np.asarray(coords, dtype=np.float64)
    e = np.round((a[:, 0] - lon0) * EM / Q); n = np.round((a[:, 1] - lat0) * NM / Q)
    q = np.stack([e, n], 1).clip(-32767, 32767).astype('<i2')
    keep = np.ones(len(q), bool); keep[1:] = np.any(q[1:] != q[:-1], axis=1)   # drop repeats
    return q[keep]

def polys_of(g):
    if g.is_empty: return []
    if g.geom_type == 'Polygon': return [g]
    if g.geom_type in ('MultiPolygon', 'GeometryCollection'): return [p for p in getattr(g, 'geoms', []) if p.geom_type == 'Polygon']
    return []
def lines_of(g):
    if g.is_empty: return []
    if g.geom_type == 'LineString': return [g]
    if g.geom_type in ('MultiLineString', 'GeometryCollection'): return [p for p in g.geoms if p.geom_type == 'LineString']
    return []

def write_polys(w, polys, lon0, lat0, EM, NM, extra):
    """u16 count { extra fields, u8 nRings { u16 nPts i16[2n] } } ; outer ring first, then holes."""
    recs = []
    for p, ex in polys:
        rings = [qring(p.exterior.coords[:-1], lon0, lat0, EM, NM)] + [qring(i.coords[:-1], lon0, lat0, EM, NM) for i in p.interiors]
        rings = [r for r in rings if len(r) >= 3][:255]
        if rings and len(rings[0]) >= 3: recs.append((rings, ex))
    w.p('H', min(len(recs), 65535))
    for rings, ex in recs[:65535]:
        extra(w, ex); w.p('B', len(rings))
        for r in rings: w.p('H', min(len(r), 65535)); w.raw(r[:65535].tobytes())

# ---------------- tile builders ----------------
def landcover_grid(tb, n):
    """Rasterise land cover, then land use (largest first, so smaller polygons win), then water, clipped to the tile."""
    from PIL import Image, ImageDraw
    lon0, lat0, lon1, lat1 = tb
    xs = lon0 + (np.arange(n) + 0.5) / n * (lon1 - lon0); ys = lat1 - (np.arange(n) + 0.5) / n * (lat1 - lat0)
    img = Image.new('L', (n, n), 0); d = ImageDraw.Draw(img); tbox = box(*tb)
    sx = n / (lon1 - lon0); sy = n / (lat1 - lat0)
    def px(coords): return [((x - lon0) * sx - 0.5 + 0.5, (lat1 - y) * sy - 0.5 + 0.5) for x, y in coords]
    def draw(g, val):
        for p in polys_of(shapely.clip_by_rect(g, *tb)):
            if len(p.exterior.coords) < 3: continue
            d.polygon(px(p.exterior.coords), fill=val)
            for h in p.interiors:
                if len(h.coords) >= 3: d.polygon(px(h.coords), fill=None)   # holes handled below
    def layer(tree, items, val_of, order_key=None):
        idx = list(tree.query(tbox))
        if order_key: idx.sort(key=order_key)
        for j in idx:
            v = val_of(items[j])
            if v is None: continue
            g = items[j][0]
            for p in polys_of(shapely.clip_by_rect(g, *tb)):
                if len(p.exterior.coords) < 3: continue
                if p.interiors:   # draw into a mask so holes keep what was under them
                    m = Image.new('1', (n, n), 0); md = ImageDraw.Draw(m); md.polygon(px(p.exterior.coords), fill=1)
                    for h in p.interiors:
                        if len(h.coords) >= 3: md.polygon(px(h.coords), fill=0)
                    img.paste(v, mask=m)
                else: d.polygon(px(p.exterior.coords), fill=v)
    layer(G['lc_tree'], G['lc'], lambda it: LCC[it[1]])
    layer(G['lu_tree'], G['lu'], lambda it: LCC[it[1]], order_key=lambda j: -G['lu'][j][0].area)
    layer(G['wpoly_tree'], G['wpoly'], lambda it: LCC['water'] if it[1] == 1 else None)
    return np.asarray(img, np.uint8).copy(), xs, ys

def heightmap(tb, n):
    lon0, lat0, lon1, lat1 = tb
    xs = np.linspace(lon0, lon1, n); ys = np.linspace(lat1, lat0, n)
    X, Y = np.meshgrid(xs, ys); h = dem_at(X, Y)
    if np.isnan(h).all(): h = np.zeros_like(h)
    h = np.where(np.isnan(h), np.nanmean(h), h)
    hmin = float(np.floor(h.min() * 10) / 10)
    q = np.round((h - hmin) / 0.05).clip(0, 65535).astype('<u2')
    return hmin, q

def tile_trees(tb, lc, lcx, lcys, bgeoms, lon0, lat0, EM, NM, x, y):
    """Deterministic tree points (numpy RNG seeded by the tile): jittered per land-cover cell, density by class,
    kept off buildings, roads and water. Forest density is capped; the device can thicken canopy visually."""
    dens = np.zeros(256, np.float32)
    for k, v in {LCC['forest']: 0.9, LCC['park']: 0.35, LCC['lawn']: 0.3, LCC['wetland']: 0.2, LCC['shrub']: 0.3, LCC['golf']: 0.15,
                 LCC['farmyard']: 0.2}.items(): dens[k] = v
    rng = np.random.default_rng([Z, x, y]); n = lc.shape[0]
    d = dens[lc]; k = np.floor(d).astype(int) + (rng.random(d.shape) < (d - np.floor(d)))
    jj, ii = np.nonzero(k)
    if len(jj) == 0: return []
    reps = k[jj, ii]; jj = np.repeat(jj, reps); ii = np.repeat(ii, reps)
    dx = (tb[2] - tb[0]) / n; dy = (tb[3] - tb[1]) / n
    lon = lcx[ii] + (rng.random(len(ii)) - 0.5) * dx; lat = lcys[jj] + (rng.random(len(jj)) - 0.5) * dy; size = rng.random(len(ii))
    P = shapely.points(lon, lat); bad = np.zeros(len(lon), bool)
    if bgeoms:
        bi, _ = STRtree(bgeoms).query(P, predicate='within'); bad[bi] = True
    ri, rj = G['road_tree'].query(P, predicate='dwithin', distance=0.00005)
    if len(ri):
        codes = np.array([G['roads'][j][1] for j in rj]); m = (codes < 10) | (codes == RAIL); bad[ri[m]] = True
    wi, _ = G['wpoly_tree'].query(P, predicate='within'); bad[wi] = True
    ok = ~bad
    e = np.round((lon[ok] - lon0) * EM / Q).astype(int); nn = np.round((lat[ok] - lat0) * NM / Q).astype(int); s_ = (size[ok] * 255).astype(int)
    return list(zip(e.tolist(), nn.tolist(), s_.tolist()))

# ---------------- BWT2 encoding (compact: varints, deltas, no trees, ids/names in a sidecar) ----------------
HM2 = 49; HQ2 = 0.1; GQ2 = 0.05
def uv(out, v):
    while v >= 0x80: out.append((v & 0x7f) | 0x80); v >>= 7
    out.append(v)
def sv(out, v): uv(out, (v << 1) ^ (v >> 63) if v < 0 else v << 1)
def pts_v2(out, coords, lon0, lat0, EM, NM, closed):
    a = np.asarray(coords, dtype=np.float64)
    q = np.stack([np.round((a[:, 0] - lon0) * EM / GQ2), np.round((a[:, 1] - lat0) * NM / GQ2)], 1).astype(np.int64)
    keep = np.ones(len(q), bool); keep[1:] = np.any(q[1:] != q[:-1], axis=1); q = q[keep]
    if closed and len(q) > 1 and (q[0] == q[-1]).all(): q = q[:-1]
    if len(q) < (3 if closed else 2): return False
    uv(out, len(q)); px = py = 0
    for X, Y in q.tolist(): sv(out, X - px); sv(out, Y - py); px, py = X, Y
    return True
def rings_v2(out, p, lon0, lat0, EM, NM):
    tmp = bytearray(); n = 0
    for r in [p.exterior] + list(p.interiors):
        if pts_v2(tmp, r.coords, lon0, lat0, EM, NM, True): n += 1
        elif n == 0: return False
    uv(out, n); out += tmp; return True

def build_tile(xy):
    x, y = xy; tb = tile_bounds(x, y, Z); lon0, lat0 = (tb[0] + tb[2]) / 2, (tb[1] + tb[3]) / 2; EM, NM = frame(lat0)
    tbox = box(*tb); out = bytearray(); side = bytearray()
    out += b'BWT2' + struct.pack('<HBxIIddff', 2, Z, x, y, lon0, lat0, (tb[2] - tb[0]) * EM, (tb[3] - tb[1]) * NM)
    # terrain: 49x49 (~9 m, the 10 m source's own detail), 0.1 m steps, planar prediction, zigzag varints
    xs = np.linspace(tb[0], tb[2], HM2); ys = np.linspace(tb[3], tb[1], HM2); X, Y = np.meshgrid(xs, ys); h = dem_at(X, Y)
    if np.isnan(h).all(): h = np.zeros_like(h)
    h = np.where(np.isnan(h), np.nanmean(h), h); Qh = np.round(h / HQ2).astype(np.int64)
    P = np.zeros_like(Qh); P[0, 1:] = Qh[0, :-1]; P[1:, 0] = Qh[:-1, 0]; P[1:, 1:] = Qh[1:, :-1] + Qh[:-1, 1:] - Qh[:-1, :-1]
    res = Qh - P; q00 = int(Qh[0, 0]); res[0, 0] = 0
    out += struct.pack('<Hfi', HM2, HQ2, q00)
    for v in res.ravel().tolist(): sv(out, v)
    hmin = float(Qh.min() * HQ2)
    lc, lcx, lcy = landcover_grid(tb, LC); out += struct.pack('<H', LC); out += lc.astype(np.uint8).tobytes()
    # buildings
    ids = G['by_tile'].get((x, y), []); bl = [G['blds'][i] for i in ids]; bl.sort(key=lambda b: b['id'])
    recs = []; tmp = bytearray()
    for b in bl:
        polys = polys_of(b['g'])
        if not polys: continue
        p = max(polys, key=lambda q: q.area)
        ring_ll = list(p.exterior.coords[:-1]); gl = dem_at([c[0] for c in ring_ll], [c[1] for c in ring_ll])
        base = float(np.nanmin(gl)) if not np.isnan(gl).all() else hmin
        one = bytearray()
        sv(one, int(round(base / HQ2)) - q00); uv(one, int(round(b['h'] * 10))); uv(one, int(round(b['minh'] * 10)))
        one += bytes((KIND[b['kind']], ROOF.get(b['roof'], 1), HSRC[b['hs']], b['tier']))
        if not rings_v2(one, p, lon0, lat0, EM, NM): continue
        tmp += one; recs.append((b, p, base))
    uv(out, len(recs)); out += tmp
    # roads (clipped to the tile)
    rr = bytearray(); nr = 0; rnames = []
    for k in sorted(G['road_tree'].query(tbox, predicate='intersects')):
        g, code, wd, br, nm = G['roads'][k]
        for ln in lines_of(g.intersection(tbox)):
            one = bytearray(bytes((code, min(255, int(round(wd * 2))), br)))
            if pts_v2(one, ln.coords, lon0, lat0, EM, NM, False): rr += one; nr += 1; rnames.append(nm)
    uv(out, nr); out += rr
    # water polygons (clipped) and water lines
    wp = bytearray(); nw = 0
    for k in sorted(G['wpoly_tree'].query(tbox, predicate='intersects')):
        g, kind = G['wpoly'][k]
        for p in polys_of(g.intersection(tbox)):
            one = bytearray((kind,))
            if rings_v2(one, p, lon0, lat0, EM, NM): wp += one; nw += 1
    uv(out, nw); out += wp
    wl = bytearray(); nl = 0
    for k in sorted(G['wline_tree'].query(tbox, predicate='intersects')):
        g, wd = G['wline'][k]
        for ln in lines_of(g.intersection(tbox)):
            one = bytearray((min(255, int(round(wd * 2))),))
            if pts_v2(one, ln.coords, lon0, lat0, EM, NM, False): wl += one; nl += 1
    uv(out, nl); out += wl
    # sidecar: building ids + names, road names (fetched only when something is tapped or labelled)
    side += b'BWI2'; uv(side, len(recs))
    for b, _, _ in recs: side += uuid.UUID(b['id']).bytes if len(b['id']) == 36 else hashlib.md5(b['id'].encode()).digest()
    for b, _, _ in recs: e = b['name'].encode('utf-8')[:255]; side.append(len(e)); side += e
    uv(side, len(rnames))
    for nm in rnames: e = nm.encode('utf-8')[:255]; side.append(len(e)); side += e
    raw = bytes(out); comp = zlib.compress(raw, 9); scomp = zlib.compress(bytes(side), 9)
    stats = dict(b=len(recs), r=nr, wp=nw, wl=nl, t=0, hs=[r[0]['hs'] for r in recs], side=len(scomp))
    return (x, y), comp, len(raw), stats, scomp

# ---------------- z12 overview ----------------
def build_overview(xy):
    x, y = xy; tb = tile_bounds(x, y, ZO); lon0, lat0 = (tb[0] + tb[2]) / 2, (tb[1] + tb[3]) / 2; EM, NM = frame(lat0); tbox = box(*tb)
    w = W(); w.raw(b'BWO1'); w.p('HBxII', VERSION, ZO, x, y); w.p('dd', lon0, lat0); w.p('ff', (tb[2] - tb[0]) * EM, (tb[3] - tb[1]) * NM)
    hmin, hq = heightmap(tb, HMO); w.p('fHf', hmin, HMO, 0.05); w.raw(hq.tobytes())
    lc, _, _ = landcover_grid(tb, LCO); w.p('H', LCO); w.raw(lc.astype(np.uint8).tobytes())
    # building mass grid: per cell max height (0.5 m units, u8) and coverage (0..255)
    n = LCO; hmax = np.zeros((n, n), np.float32); cov = np.zeros((n, n), np.float32)
    cw = (tb[2] - tb[0]) / n; ch = (tb[3] - tb[1]) / n
    sx = 2 ** (Z - ZO)
    for tx in range(x * sx, (x + 1) * sx):
        for ty in range(y * sx, (y + 1) * sx):
            for i in G['by_tile'].get((tx, ty), []):
                b = G['blds'][i]; ci = int((b['lon'] - tb[0]) / cw); cj = int((tb[3] - b['lat']) / ch)
                if 0 <= ci < n and 0 <= cj < n:
                    hmax[cj, ci] = max(hmax[cj, ci], b['h']); cov[cj, ci] += b['g'].area * EM * NM
    cov = np.clip(cov / (cw * EM * ch * NM) * 255, 0, 255)
    w.raw(np.clip(np.round(hmax * 2), 0, 255).astype(np.uint8).tobytes()); w.raw(cov.astype(np.uint8).tobytes())
    # major roads, simplified (~10 m)
    rr = []
    for k in sorted(G['road_tree'].query(tbox, predicate='intersects')):
        g, code, wd, br, nm = G['roads'][k]
        if code > 5 and code != RAIL: continue
        for ln in lines_of(g.intersection(tbox).simplify(0.0001)):
            q = qring(ln.coords, lon0, lat0, EM, NM) if False else None
            a = np.asarray(ln.coords); q = np.stack([np.round((a[:, 0] - lon0) * EM), np.round((a[:, 1] - lat0) * NM)], 1).clip(-32767, 32767).astype('<i2')
            if len(q) >= 2: rr.append((code, wd, q))
    w.p('I', len(rr))
    for code, wd, q in rr: w.p('BBH', code, int(round(wd * 10)), len(q)); w.raw(q.tobytes())
    # water, simplified, metre units
    wp = []
    for k in sorted(G['wpoly_tree'].query(tbox, predicate='intersects')):
        g, kind = G['wpoly'][k]
        if kind != 1 or g.area * EM * NM < 2000: continue
        for p in polys_of(g.intersection(tbox).simplify(0.00008)): wp.append(p)
    w.p('H', len(wp))
    for p in wp:
        a = np.asarray(p.exterior.coords[:-1]); q = np.stack([np.round((a[:, 0] - lon0) * EM), np.round((a[:, 1] - lat0) * NM)], 1).clip(-32767, 32767).astype('<i2')
        w.p('H', len(q)); w.raw(q.tobytes())
    raw = bytes(w.b); return (x, y), zlib.compress(raw, 9), len(raw)

def main():
    a = sys.argv[1:]; region, boundary, data, out = a[:4]
    registry = a[a.index('--madison-registry') + 1] if '--madison-registry' in a else None
    only = [tuple(map(int, s.split(','))) for s in a[a.index('--only') + 1].split(';')] if '--only' in a else None
    skip_existing = '--skip-existing' in a; no_overview = '--no-overview' in a
    for_b = a[a.index('--for-buildings') + 1].split(',') if '--for-buildings' in a else None
    load(region, boundary, data, registry)
    tiles = only or G['tiles']; t = time.time()
    if for_b:   # fast loop for landmark work: only the tiles holding these buildings (GERS ids or osm:<id>)
        want = set(for_b); tiles = sorted({(int(tx), int(ty)) for b in G['blds'] if b['id'] in want or ('osm:' + str(b['osm'])) in want
                                           for tx, ty in [lonlat_to_tile(b['lon'], b['lat'], Z)]}); no_overview = True
        print('tiles for buildings', tiles, flush=True)
    if skip_existing:
        n0 = len(tiles); tiles = [xy for xy in tiles if not os.path.exists(os.path.join(out, str(Z), str(xy[0]), f'{xy[1]}.bwt'))]
        print('skip existing', n0 - len(tiles), 'of', n0, flush=True)
    man = dict(format='BWT2', version=2, region=region, z=Z, overviewZ=ZO, built=time.strftime('%Y-%m-%dT%H:%M:%SZ', time.gmtime()),
               sources=json.load(open(os.path.join(data, 'SOURCES.json'))) if os.path.exists(os.path.join(data, 'SOURCES.json')) else {},
               tiles=[], overview=[])
    tot = dict(b=0, r=0, wp=0, wl=0, t=0, bytes=0, raw=0); hsc = {}
    with Pool(int(os.environ.get('BW_PROCS', os.cpu_count()))) as pool:
        for k, ((x, y), comp, rawn, st, scomp) in enumerate(pool.imap_unordered(build_tile, tiles, chunksize=8)):
            d = os.path.join(out, str(Z), str(x)); os.makedirs(d, exist_ok=True)
            fp = os.path.join(d, f'{y}.bwt'); tmp = fp + f'.{os.getpid()}.tmp'
            # content-addressed: unchanged tiles are not rewritten, so publishing and phone caches only move what changed
            if os.path.exists(fp) and open(fp, 'rb').read() == comp: tot['unchanged'] = tot.get('unchanged', 0) + 1
            else: open(tmp, 'wb').write(comp); os.replace(tmp, fp); tot['changed'] = tot.get('changed', 0) + 1
            sp = os.path.join(d, f'{y}.bwi')
            if not (os.path.exists(sp) and open(sp, 'rb').read() == scomp): open(sp + '.tmp', 'wb').write(scomp); os.replace(sp + '.tmp', sp)
            tot['sidecar'] = tot.get('sidecar', 0) + len(scomp)
            man['tiles'].append([x, y, len(comp), hashlib.sha256(comp).hexdigest()[:16], st['b']])
            for kk in ('b', 'r', 'wp', 'wl', 't'): tot[kk] += st[kk]
            for h in st['hs']: hsc[h] = hsc.get(h, 0) + 1
            tot['bytes'] += len(comp); tot['raw'] += rawn
            if k % 1000 == 0: print(k, '/', len(tiles), round(time.time() - t, 1), 's', flush=True)
        if not only and not no_overview:
            ov = sorted({(x >> (Z - ZO), y >> (Z - ZO)) for x, y in tiles})
            for (x, y), comp, rawn in pool.imap_unordered(build_overview, ov):
                d = os.path.join(out, str(ZO), str(x)); os.makedirs(d, exist_ok=True)
                open(os.path.join(d, f'{y}.bwo'), 'wb').write(comp)
                man['overview'].append([x, y, len(comp), hashlib.sha256(comp).hexdigest()[:16]]); tot['bytes_overview'] = tot.get('bytes_overview', 0) + len(comp)
    man['tiles'].sort(); man['overview'].sort(); man['totals'] = tot; man['heightSources'] = hsc
    man['bakeSeconds'] = round(time.time() - t, 1); man['notes'] = G.get('notes', {})
    man['code'] = hashlib.sha256(open(os.path.abspath(__file__), 'rb').read()).hexdigest()[:16]
    mname = f'manifest-{region}-patch.json' if for_b else (f'manifest-{region}.json' if no_overview else 'manifest.json')
    json.dump(man, open(os.path.join(out, mname), 'w'), separators=(',', ':'))
    print(json.dumps(dict(totals=tot, heightSources=hsc, seconds=man['bakeSeconds'])), flush=True)

if __name__ == '__main__':
    main()
