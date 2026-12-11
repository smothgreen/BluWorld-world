"""Offline preview of one spot, straight from the live tile host: fetch the z12 bundles around a point, mesh the z16 street
tiles with the Unity mesh kit (MeshDump.exe) and render a camera. NOT a Unity capture (software z-buffer, flat shading, no Unity shaders).
python3 -I spot.py <out.png> <lon> <lat> <heading_deg> <dist_m> <cam_height_m> [radius_m=350] [W H fov]
Camera stands dist_m behind the point along heading (0 = looking north), cam_height_m above the ground, looking at the point.
BW_STYLES=styles/building-styles.json applies style rules. Cache: /home/user/spotcache."""
import math, os, struct, subprocess, sys, urllib.error, urllib.request
import numpy as np
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HERE)
from render3d import load, tree_mesh
from zraster import render

HOST = os.environ.get('BW_HOST', 'https://pub-7ac7f6b771e749eea60d34f053dcb114.r2.dev/us/v2')
CACHE = os.environ.get('BW_SPOTCACHE', '/home/user/spotcache')

def tile(lon, lat, z):
    n = 2 ** z; return int((lon + 180) / 360 * n), int((1 - math.asinh(math.tan(math.radians(lat))) / math.pi) / 2 * n)

def bundle(X, Y, ext='bwb'):
    """Entries of one z12 bundle (.bwb tiles or .bwib id sidecars). Only successful downloads and 404s (no coverage) are
    cached; other failures raise, so a transient error never hides a bundle."""
    p = os.path.join(CACHE, f'12_{X}_{Y}.{ext}')
    if not os.path.exists(p):
        os.makedirs(CACHE, exist_ok=True)
        try:
            b = urllib.request.urlopen(urllib.request.Request(f'{HOST}/12/{X}/{Y}.{ext}', headers={'User-Agent': 'bluworld-spot/1.0'}), timeout=60).read()
        except urllib.error.HTTPError as e:
            if e.code != 404: raise
            b = b''
        open(p + '.part', 'wb').write(b); os.replace(p + '.part', p)
    b = open(p, 'rb').read()
    if len(b) < 6: return []
    n = struct.unpack('<H', b[4:6])[0]; out = []
    for i in range(n):
        k, dx, dy, o, l = struct.unpack('<BBBII', b[6 + 11 * i:17 + 11 * i]); out.append((k, dx, dy, b[o:o + l]))
    return out

def street_tiles(lon, lat, radius):
    """Paths of z16 .bwt files within radius_m of the point."""
    dlat = radius / 111000; dlon = radius / (111000 * math.cos(math.radians(lat)))
    x0, y1 = tile(lon - dlon, lat - dlat, 16); x1, y0 = tile(lon + dlon, lat + dlat, 16); want = {(x, y) for x in range(x0, x1 + 1) for y in range(y0, y1 + 1)}
    paths = []
    for X, Y in {(x >> 4, y >> 4) for x, y in want}:
        for k, dx, dy, data in bundle(X, Y):
            x, y = X * 16 + dx, Y * 16 + dy
            if k == 1 and (x, y) in want:
                p = os.path.join(CACHE, f'16_{x}_{y}.bwt'); open(p, 'wb').write(data); paths.append(p)
    return sorted(paths)

def main():
    out, lon, lat, hd, dist, ch = sys.argv[1], *map(float, sys.argv[2:7])
    radius = float(sys.argv[7]) if len(sys.argv) > 7 else 350
    W, H, fov = (int(sys.argv[8]), int(sys.argv[9]), float(sys.argv[10])) if len(sys.argv) > 10 else (1600, 1000, 55.0)
    files = street_tiles(lon, lat, radius)
    if not files: sys.exit('no street tiles here')
    binp = out + '.bin'
    subprocess.run(['mono', os.environ.get('BW_MESHDUMP', os.path.join(HERE, 'MeshDump.exe')), binp, str(lon), str(lat), '0'] + files, check=True, stdout=subprocess.DEVNULL)
    V, C, T, TR = load(binp); os.remove(binp)
    near = np.hypot(V[:, 0], V[:, 2]) < 40
    g = float(np.percentile(V[near, 1], 10)) if near.any() else 0.0
    if os.environ.get('BW_KIT'):
        import kit as K; tv, tc, tt = K.trees(K.load(os.environ['BW_KIT']), TR)
    else:
        tv, tc, tt = tree_mesh(TR)
    T = np.concatenate([T, tt + len(V)]); V = np.concatenate([V, tv]); C = np.concatenate([C, tc])
    a = math.radians(hd); eye = [-math.sin(a) * dist, g + ch, -math.cos(a) * dist]; look = [0, g + min(ch * 0.25, 12), 0]
    if os.environ.get('BW_LOOK_H'): look[1] = g + float(os.environ['BW_LOOK_H'])
    os.environ.setdefault('FOG0', str(dist * 2)); os.environ.setdefault('FOG1', str(radius * 6))
    render(V, C, T, eye, look, W, H, fov, out)

if __name__ == '__main__':
    main()
