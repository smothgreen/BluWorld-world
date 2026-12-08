"""Offline preview of meshes built by the Unity mesh kit (MeshDump.exe output). Painter's algorithm, perspective camera.
This is NOT a Unity capture: no textures, shaders or real lighting. It only proves the tiles and mesh builder.
python3 -I render3d.py <mesh.bin> <png> <eye_e> <eye_h> <eye_n> <look_e> <look_h> <look_n> [W H fov]
"""
import struct, sys
import numpy as np
from PIL import Image, ImageDraw

def load(p):
    b = open(p, 'rb').read(); o = 0; V, Cc, T, TR = [], [], [], []; base = 0
    while o < len(b):
        nv, = struct.unpack_from('<i', b, o); o += 4
        v = np.frombuffer(b, '<f4', nv * 3, o).reshape(nv, 3); o += nv * 12
        c = np.frombuffer(b, 'u1', nv * 3, o).reshape(nv, 3); o += nv * 3
        nt, = struct.unpack_from('<i', b, o); o += 4
        t = np.frombuffer(b, '<i4', nt * 3, o).reshape(nt, 3); o += nt * 12
        ntr, = struct.unpack_from('<i', b, o); o += 4
        tr = np.frombuffer(b, '<f4', ntr * 4, o).reshape(ntr, 4); o += ntr * 16
        V.append(v); Cc.append(c); T.append(t + base); TR.append(tr); base += nv
    return np.concatenate(V), np.concatenate(Cc), np.concatenate(T), np.concatenate(TR)

def tree_mesh(tr):
    """Crown = octahedron-ish blob (two stacked pyramids), trunk omitted at this distance."""
    if len(tr) == 0: return np.zeros((0, 3), np.float32), np.zeros((0, 3), np.uint8), np.zeros((0, 3), np.int64)
    k = np.array([[0, 1, 0], [1, 0, 0], [0, 0, 1], [-1, 0, 0], [0, 0, -1], [0, -1, 0]], np.float32)
    faces = np.array([[0, 2, 1], [0, 3, 2], [0, 4, 3], [0, 1, 4], [5, 1, 2], [5, 2, 3], [5, 3, 4], [5, 4, 1]])
    V, C, T = [], [], []
    for i, (x, y, z, s) in enumerate(tr):
        r = 3.2 * s; c = np.array([x, y + 6.0 * s, z]); v = c + k * np.array([r, r * 1.05, r])
        V.append(v); T.append(faces + i * 6)
        g = (np.array([62, 104, 50]) if (i * 2654435761) % 5 else np.array([176, 98, 46])).astype(np.float32)
        C.append(np.tile(g, (6, 1)))
    return np.concatenate(V).astype(np.float32), np.concatenate(C).astype(np.uint8), np.concatenate(T)

def render(V, C, T, eye, look, W=1600, H=1000, fov=55.0, png='out.png', overlay=None):
    """overlay: triangles whose vertex indices are >= this are drawn last (route ribbons, UI that stays on top)."""
    eye = np.array(eye, float); look = np.array(look, float)
    f = look - eye; f /= np.linalg.norm(f); r = np.cross(f, [0, 1, 0]); r /= np.linalg.norm(r); u = np.cross(r, f)
    # Unity is left-handed (x=E, y=up, z=N); flip x on screen so east stays to the right when looking north
    P = V - eye; x = P @ r; y = P @ u; z = P @ f
    fl = (W / 2) / np.tan(np.radians(fov / 2)); sx = W / 2 - x * fl / np.maximum(z, 1e-3); sy = H / 2 - y * fl / np.maximum(z, 1e-3)
    tz = z[T]; keep = (tz > 2).all(1)
    T = T[keep]
    a, b, c = V[T[:, 0]], V[T[:, 1]], V[T[:, 2]]; n = np.cross(b - a, c - a); nl = np.linalg.norm(n, axis=1); nl[nl == 0] = 1; n /= nl[:, None]
    sun = np.array([-0.45, 0.75, -0.48]); sun /= np.linalg.norm(sun)
    lam = np.abs(n @ sun) * 0.55 + 0.55
    col = C[T].mean(1) * lam[:, None]
    depth = z[T].mean(1); import os; f0 = float(os.environ.get("FOG0", 600)); f1 = float(os.environ.get("FOG1", 3500)); fog = np.clip((depth - f0) / f1, 0, 0.75)[:, None]
    col = col * (1 - fog) + np.array([186, 206, 226]) * fog
    order = np.argsort(-depth)
    if overlay is not None:
        top = T[:, 0] >= overlay; order = np.concatenate([order[~top[order]], order[top[order]]])
    img = Image.new('RGB', (W, H)); d = ImageDraw.Draw(img)
    for yy in range(H):   # sky gradient
        t = yy / H; d.line([(0, yy), (W, yy)], fill=(int(120 + 80 * t), int(162 + 50 * t), int(214 + 20 * t)))
    X, Y = sx[T], sy[T]
    for i in order:
        xs, ys = X[i], Y[i]
        if xs.max() < 0 or xs.min() > W or ys.max() < 0 or ys.min() > H: continue
        cc = tuple(int(v) for v in np.clip(col[i], 0, 255))
        d.polygon([(xs[0], ys[0]), (xs[1], ys[1]), (xs[2], ys[2])], fill=cc)
    img.save(png); print(png, len(T), 'tris drawn')

if __name__ == '__main__':
    V, C, T, TR = load(sys.argv[1])
    tv, tc, tt = tree_mesh(TR); T = np.concatenate([T, tt + len(V)]); V = np.concatenate([V, tv]); C = np.concatenate([C, tc])
    a = list(map(float, sys.argv[3:9])); extra = sys.argv[9:]
    W, H, fov = (int(extra[0]), int(extra[1]), float(extra[2])) if extra else (1600, 1000, 55.0)
    render(V, C, T, a[:3], a[3:], W, H, fov, sys.argv[2])
