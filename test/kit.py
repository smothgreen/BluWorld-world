"""BWK1 kit reader for offline previews (same file the Unity runtime loads)."""
import struct
import numpy as np
def load(path):
    b = open(path, 'rb').read(); assert b[:4] == b'BWK1'; o = 4; n, = struct.unpack_from('<H', b, o); o += 2; out = {}
    for _ in range(n):
        L = b[o]; o += 1; name = b[o:o + L].decode(); o += L
        nv, = struct.unpack_from('<I', b, o); o += 4
        a = np.frombuffer(b, np.dtype([('p', '<f4', 3), ('c', 'u1', 3), ('s', 'u1')]), nv, o); o += nv * 16
        nt, = struct.unpack_from('<I', b, o); o += 4; t = np.frombuffer(b, '<u4', nt * 3, o).reshape(nt, 3).astype(np.int64); o += nt * 12
        out[name] = (a['p'].astype(np.float32), a['c'].astype(np.uint8), t)
    return out
def trees(kit, TR, near_r=None, cam=None):
    """Instance kit trees at (x, y, z, s[+10*(1+kind)]) in the Unity frame (x=E, y=up, z=N). Blender pieces are z-up."""
    names = {0: 'tree_green', 1: 'tree_red', 2: 'tree_gold'}; alt = {0: 'tree_green2'}
    V, C, T = [], [], []; base = 0
    for i, (x, y, z, s) in enumerate(TR):
        kind = int(s // 10) - 1 if s >= 10 else 0; sc = s - 10 * (kind + 1) if s >= 10 else s
        nm = names.get(kind, 'tree_green')
        if kind == 0 and i % 2: nm = alt[0]
        if near_r is not None and cam is not None and (x - cam[0]) ** 2 + (z - cam[2]) ** 2 > near_r ** 2: nm = {'tree_red': 'tree_far_red', 'tree_gold': 'tree_far_gold'}.get(nm, 'tree_far_green')
        p, c, t = kit[nm]; ang = (i * 2.399) % 6.283; ca, sa = np.cos(ang), np.sin(ang)
        px = (p[:, 0] * ca - p[:, 1] * sa) * sc; pn = (p[:, 0] * sa + p[:, 1] * ca) * sc; pz = p[:, 2] * sc
        V.append(np.stack([x + px, y + pz, z + pn], 1)); C.append(c); T.append(t + base); base += len(p)
    if not V: return np.zeros((0, 3), np.float32), np.zeros((0, 3), np.uint8), np.zeros((0, 3), np.int64)
    return np.concatenate(V).astype(np.float32), np.concatenate(C), np.concatenate(T)
