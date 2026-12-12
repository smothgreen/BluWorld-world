"""Z-buffer software renderer for offline previews (numba): perspective camera, flat lambert shading, sun shadow map, fog,
2x supersampling. Still NOT a Unity capture (no textures, no Unity shaders) but depth is exact, unlike render3d's painter.
render(V, C, T, eye, look, W, H, fov, png) with V (n,3) Unity frame (x=E, y=up, z=N), C (n,3) uint8, T (m,3)."""
import math, os
import numpy as np
from numba import njit
from PIL import Image

@njit(cache=True)
def _raster(sx, sy, sz, T, W, H, zbuf, ibuf):
    for t in range(T.shape[0]):
        i0, i1, i2 = T[t, 0], T[t, 1], T[t, 2]
        z0, z1, z2 = sz[i0], sz[i1], sz[i2]
        if z0 <= 0.5 or z1 <= 0.5 or z2 <= 0.5: continue
        x0, y0, x1, y1, x2, y2 = sx[i0], sy[i0], sx[i1], sy[i1], sx[i2], sy[i2]
        area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0)
        if abs(area) < 1e-9: continue
        xmin = max(int(math.floor(min(x0, x1, x2))), 0); xmax = min(int(math.ceil(max(x0, x1, x2))), W - 1)
        ymin = max(int(math.floor(min(y0, y1, y2))), 0); ymax = min(int(math.ceil(max(y0, y1, y2))), H - 1)
        if xmin > xmax or ymin > ymax: continue
        iz0, iz1, iz2 = 1.0 / z0, 1.0 / z1, 1.0 / z2
        for py in range(ymin, ymax + 1):
            fy = py + 0.5
            for px in range(xmin, xmax + 1):
                fx = px + 0.5
                w0 = ((x1 - fx) * (y2 - fy) - (x2 - fx) * (y1 - fy)) / area
                w1 = ((x2 - fx) * (y0 - fy) - (x0 - fx) * (y2 - fy)) / area
                w2 = 1.0 - w0 - w1
                if w0 < 0 or w1 < 0 or w2 < 0: continue
                iz = w0 * iz0 + w1 * iz1 + w2 * iz2
                z = 1.0 / iz
                if z < zbuf[py, px]:
                    zbuf[py, px] = z; ibuf[py, px] = t

@njit(cache=True)
def _raster_ortho(sx, sy, sz, T, W, H, zbuf):
    for t in range(T.shape[0]):
        i0, i1, i2 = T[t, 0], T[t, 1], T[t, 2]
        x0, y0, x1, y1, x2, y2 = sx[i0], sy[i0], sx[i1], sy[i1], sx[i2], sy[i2]
        area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0)
        if abs(area) < 1e-9: continue
        xmin = max(int(math.floor(min(x0, x1, x2))), 0); xmax = min(int(math.ceil(max(x0, x1, x2))), W - 1)
        ymin = max(int(math.floor(min(y0, y1, y2))), 0); ymax = min(int(math.ceil(max(y0, y1, y2))), H - 1)
        if xmin > xmax or ymin > ymax: continue
        for py in range(ymin, ymax + 1):
            fy = py + 0.5
            for px in range(xmin, xmax + 1):
                fx = px + 0.5
                w0 = ((x1 - fx) * (y2 - fy) - (x2 - fx) * (y1 - fy)) / area
                w1 = ((x2 - fx) * (y0 - fy) - (x0 - fx) * (y2 - fy)) / area
                w2 = 1.0 - w0 - w1
                if w0 < 0 or w1 < 0 or w2 < 0: continue
                z = w0 * sz[i0] + w1 * sz[i1] + w2 * sz[i2]
                if z < zbuf[py, px]: zbuf[py, px] = z

SUN = np.array([-0.62, 0.46, -0.5]); SUN /= np.linalg.norm(SUN)   # golden hour (~27 deg) from the south-west: long shadows
SUNC = np.array([1.0, 0.86, 0.68]); AMB_SKY = np.array([0.56, 0.64, 0.82]); AMB_GND = np.array([0.42, 0.38, 0.36])   # warm key, cool fill

def render(V, C, T, eye, look, W=1600, H=1000, fov=55.0, png='out.png', ss=2, shadow=True, sky=((92, 131, 201), (226, 196, 196))):
    V = V.astype(np.float64); T = T.astype(np.int64)
    eye = np.array(eye, float); look = np.array(look, float)
    f = look - eye; f /= np.linalg.norm(f); r = np.cross(f, [0, 1, 0]); r /= np.linalg.norm(r); u = np.cross(r, f)
    Ws, Hs = W * ss, H * ss
    P = V - eye; x = P @ r; y = P @ u; z = P @ f
    fl = (Ws / 2) / np.tan(np.radians(fov / 2)); zz = np.maximum(z, 1e-3)
    sx = Ws / 2 - x * fl / zz; sy = Hs / 2 - y * fl / zz   # x flipped: Unity is left-handed
    zbuf = np.full((Hs, Ws), np.inf); ibuf = np.full((Hs, Ws), -1, np.int64)
    _raster(sx, sy, z, T, Ws, Hs, zbuf, ibuf)
    a, b, c = V[T[:, 0]], V[T[:, 1]], V[T[:, 2]]; n = np.cross(b - a, c - a); nl = np.linalg.norm(n, axis=1); nl[nl == 0] = 1; n /= nl[:, None]
    n *= np.where(np.einsum('ij,ij->i', n, eye - (a + b + c) / 3) < 0, -1.0, 1.0)[:, None]   # double-sided: face the camera
    lam = np.clip(n @ SUN, 0, 1); up = (n[:, 1] + 1) / 2
    base = C[T].astype(np.float64).mean(1)
    hit = ibuf >= 0; ti = ibuf[hit]
    # per-pixel world position from depth
    yy, xx = np.nonzero(hit); dz = zbuf[hit]
    vx = (Ws / 2 - (xx + 0.5)) * dz / fl; vy = (Hs / 2 - (yy + 0.5)) * dz / fl
    wp = eye + np.outer(vx, r) + np.outer(vy, u) + np.outer(dz, f)
    lit = np.ones(len(ti))
    if shadow:
        # orthographic shadow map around the visible area, from the sun
        sf = -SUN; sr = np.cross(sf, [0, 1, 0]); sr /= np.linalg.norm(sr); su = np.cross(sr, sf)
        Q = V - eye; qx = Q @ sr; qy = Q @ su; qz = Q @ sf
        wq = wp - eye; wx = wq @ sr; wy = wq @ su; wz = wq @ sf
        lo_x, hi_x = np.percentile(wx, 0.5) - 50, np.percentile(wx, 99.5) + 50; lo_y, hi_y = np.percentile(wy, 0.5) - 50, np.percentile(wy, 99.5) + 50
        S = 4096; k = (S - 1) / max(hi_x - lo_x, hi_y - lo_y)
        smap = np.full((S, S), np.inf)
        _raster_ortho((qx - lo_x) * k, (qy - lo_y) * k, qz, T, S, S, smap)
        px = np.clip(((wx - lo_x) * k).astype(np.int64), 0, S - 1); py = np.clip(((wy - lo_y) * k).astype(np.int64), 0, S - 1)
        bias = 0.35 + 1.5 / k
        sd = np.minimum.reduce([smap[py, px], smap[np.clip(py + 1, 0, S - 1), px], smap[py, np.clip(px + 1, 0, S - 1)]])
        lit = np.where(wz > sd + bias, 0.0, 1.0)
    amb = AMB_SKY[None, :] * up[ti, None] + AMB_GND[None, :] * (1 - up[ti, None])
    shade = amb * 0.78 + (0.78 * lam[ti] * lit)[:, None] * SUNC[None, :]
    col = base[ti] * shade
    f0 = float(os.environ.get('FOG0', 600)); f1 = float(os.environ.get('FOG1', 3500)); fog = np.clip((dz - f0) / f1, 0, 0.8)[:, None]
    col = col * (1 - fog) + np.array([214, 200, 206]) * fog
    img = np.zeros((Hs, Ws, 3)); t = (np.arange(Hs) / Hs)[:, None]
    img[:] = (np.array(sky[0]) * (1 - t) + np.array(sky[1]) * t)[:, None, :]
    img[hit] = col
    im = Image.fromarray(np.clip(img, 0, 255).astype(np.uint8))
    if ss > 1: im = im.resize((W, H), Image.LANCZOS)
    im.save(png); print(png, len(T), 'tris')
