"""Offline route flyover preview over the regional (z8) fallback level, meshed by the Unity mesh kit (MeshDump.exe).
NOT a Unity capture: painter's algorithm, flat local frame, no shaders. It shows what the always-present in-app level looks
like under a road-trip camera. The route here is hand-placed along I-94 (real routes come from MapKit in the app).
python3 -I flyover.py <tiles_dir with 8_x_y.bwo> <out_dir> [frames] [W H]"""
import glob, math, os, subprocess, sys
import numpy as np
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HERE); sys.path.insert(0, os.path.join(HERE, '..', 'pipeline'))
from render3d import load, render
from decode import decode
from PIL import Image, ImageDraw

tdir, out = sys.argv[1:3]; NF = int(sys.argv[3]) if len(sys.argv) > 3 else 24
Wd, Hd = (int(sys.argv[4]), int(sys.argv[5])) if len(sys.argv) > 5 else (960, 600)
os.makedirs(out, exist_ok=True)
ROUTE = [(-89.401, 43.073), (-89.53, 43.33), (-89.77, 43.63), (-90.15, 43.80), (-90.50, 43.98), (-90.85, 44.25), (-91.21, 44.55),
         (-91.50, 44.81), (-91.95, 44.92), (-92.40, 44.97), (-92.76, 44.97), (-93.06, 44.95), (-93.27, 44.98)]   # Madison -> Minneapolis (I-94, approx.)
LON0, LAT0 = -91.3, 44.0
a = 6378137.0; f_ = 1 / 298.257223563; e2 = f_ * (2 - f_); phi = math.radians(LAT0); D = 1 - e2 * math.sin(phi) ** 2
EM = math.radians(1) * a * math.cos(phi) / math.sqrt(D); NM = math.radians(1) * a * (1 - e2) / D ** 1.5
files = sorted(glob.glob(os.path.join(tdir, '8_*.bwo')))
binp = os.path.join(out, 'z8.bin')
if not os.path.exists(binp):
    subprocess.run(['mono', os.path.join(HERE, 'MeshDump.exe'), binp, str(LON0), str(LAT0), '0'] + files, check=True, stdout=subprocess.DEVNULL)
V, C, T, _ = load(binp)
tiles = [decode(open(p, 'rb').read()) for p in files]
def ground(lon, lat):
    for t in tiles:
        tEM = math.radians(1) * a * math.cos(math.radians(t['lat0'])); w, h = t['widthM'], t['heightM']
        e = (lon - t['lon0']) * tEM
        n = (lat - t['lat0']) * NM
        if abs(e) <= w / 2 and abs(n) <= h / 2:
            H = t['height']; k = H.shape[0] - 1; c = (e / w + 0.5) * k; r = (0.5 - n / h) * k
            c0 = min(int(c), k - 1); r0 = min(int(r), k - 1); fc = c - c0; fr = r - r0
            return float(H[r0, c0] * (1 - fc) * (1 - fr) + H[r0, c0 + 1] * fc * (1 - fr) + H[r0 + 1, c0] * (1 - fc) * fr + H[r0 + 1, c0 + 1] * fc * fr)
    return 0.0
# densify the route every ~1 km, local frame (x = E, y = up, z = N)
P = []
for (l0, b0), (l1, b1) in zip(ROUTE, ROUTE[1:]):
    L = math.hypot((l1 - l0) * EM, (b1 - b0) * NM); k = max(1, int(L / 1000))
    for j in range(k): P.append((l0 + (l1 - l0) * j / k, b0 + (b1 - b0) * j / k))
P.append(ROUTE[-1])
R = np.array([[(lo - LON0) * EM, ground(lo, la) + 80, (la - LAT0) * NM] for lo, la in P], np.float32)
# route ribbon (cyan), 900 m wide so it reads from 10+ km up
rv, rt = [], []
for i in range(len(R)):
    d = R[min(i + 1, len(R) - 1)] - R[max(i - 1, 0)]; d[1] = 0; d /= max(np.linalg.norm(d), 1e-6); nrm = np.array([-d[2], 0, d[0]]) * 450
    rv += [R[i] + nrm, R[i] - nrm]
    if i: b = 2 * i; rt += [[b - 2, b, b - 1], [b - 1, b, b + 1]]
rv = np.array(rv, np.float32); rt = np.array(rt) + len(V)
V = np.concatenate([V, rv]); C = np.concatenate([C, np.tile(np.array([40, 230, 255], np.uint8), (len(rv), 1))]); T = np.concatenate([T, rt])
cum = np.concatenate([[0], np.cumsum(np.linalg.norm(np.diff(R[:, [0, 2]], axis=0), axis=1))]); total = cum[-1]
def at(s):
    s = min(max(s, 0), total); i = min(np.searchsorted(cum, s), len(R) - 1); i0 = max(i - 1, 0)
    t = (s - cum[i0]) / max(cum[i] - cum[i0], 1e-6); return R[i0] + (R[i] - R[i0]) * t
# z12 overviews stream in near the camera (as in the app); z8 stays underneath everywhere else
import sqlite3
Z12 = sqlite3.connect(os.environ.get('BW_Z12', '/home/user/lod/z12.sqlite')); cache = os.path.join(out, 'z12'); os.makedirs(cache, exist_ok=True)
def z12_at(e, n):
    lon = LON0 + e / EM; lat = LAT0 + n / NM; m = 2 ** 12
    return int((lon + 180) / 360 * m), int((1 - math.asinh(math.tan(math.radians(lat))) / math.pi) / 2 * m)
def z12_mesh(X, Y):
    b = os.path.join(cache, f'{X}_{Y}.bin')
    if not os.path.exists(b):
        r = Z12.execute('SELECT data FROM t WHERE z=12 AND x=? AND y=?', (X, Y)).fetchone()
        if not r: return None
        src = os.path.join(cache, f'{X}_{Y}.bwo'); open(src, 'wb').write(r[0])
        subprocess.run(['mono', os.path.join(HERE, 'MeshDump.exe'), b, str(LON0), str(LAT0), '0', src], check=True, stdout=subprocess.DEVNULL)
    return load(b)[:3]
cen = V[T].mean(1)   # z8 triangle centres -> z12 tile they sit in
tri_tile = np.array([z12_at(e, n) for e, n in zip(cen[:, 0], cen[:, 2])])
NEAR = float(os.environ.get('BW_NEAR_KM', 60)) * 1000
os.environ.setdefault('FOG0', '30000'); os.environ.setdefault('FOG1', '160000')
frames = []
for k in range(NF):
    s = total * k / max(NF - 1, 1); here = at(s); ahead = at(s + 40000); back = at(s - 30000)
    d = ahead - back; d[1] = 0; d /= max(np.linalg.norm(d), 1e-6)
    eye = here - d * 30000 + np.array([0, 16000, 0]); look = here + d * 25000
    cx, cy = z12_at(here[0] + d[0] * 20000, here[2] + d[2] * 20000); rad = int(NEAR / 9000) + 1; loaded = set(); parts = []
    for X in range(cx - rad, cx + rad + 1):
        for Y in range(cy - rad, cy + rad + 1):
            mm = z12_mesh(X, Y)
            if mm is not None: loaded.add((X, Y)); parts.append(mm)
    hide = np.array([(int(a_), int(b_)) in loaded for a_, b_ in tri_tile])
    nroute = len(rv); base = V[:len(V) - nroute]; Tb = T[:len(T) - len(rt)][~hide[:len(T) - len(rt)]]
    VV = [base]; CC = [C[:len(V) - nroute]]; TT = [Tb]; off = len(base)
    for pv, pc, pt in parts: VV.append(pv); CC.append(pc); TT.append(pt + off); off += len(pv)
    VV.append(rv); CC.append(C[len(V) - nroute:]); TT.append(rt - (len(V) - nroute) + off)
    png = os.path.join(out, f'frame{k:03d}.png'); render(np.concatenate(VV), np.concatenate(CC), np.concatenate(TT), eye, look, Wd, Hd, 50.0, png, overlay=off)
    im = Image.open(png); dr = ImageDraw.Draw(im)
    dr.rectangle([0, Hd - 26, Wd, Hd], fill=(0, 0, 0)); dr.text((8, Hd - 20), f'PREVIEW (offline renderer, not a Unity capture)  z12 near + z8 regional  Madison to Minneapolis  {s / 1000:.0f} of {total / 1000:.0f} km', fill=(255, 255, 255))
    im.save(png); frames.append(im.convert('P', palette=Image.ADAPTIVE))
frames[0].save(os.path.join(out, 'flyover.gif'), save_all=True, append_images=frames[1:], duration=250, loop=0)
print('route km', round(total / 1000), 'frames', NF)
