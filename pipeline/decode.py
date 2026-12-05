"""Reference decoder for BWT1 (z16) and BWO1 (overview) tiles. The Unity C# reader must match this byte for byte.
python3 -I decode.py <tile.bwt>   -> prints a summary
"""
import struct, sys, zlib
import numpy as np

class R:
    def __init__(s, b): s.b = b; s.o = 0
    def u(s, fmt):
        v = struct.unpack_from('<' + fmt, s.b, s.o); s.o += struct.calcsize('<' + fmt); return v if len(v) > 1 else v[0]
    def arr(s, dt, n):
        a = np.frombuffer(s.b, dtype=dt, count=n, offset=s.o); s.o += a.nbytes; return a
    def str(s):
        n = s.u('B'); t = s.b[s.o:s.o + n].decode('utf-8'); s.o += n; return t

def decode(path_or_bytes):
    b = path_or_bytes if isinstance(path_or_bytes, bytes) else open(path_or_bytes, 'rb').read()
    r = R(zlib.decompress(b)); magic = r.b[:4]; r.o = 4
    t = dict(magic=magic.decode())
    t['version'], t['z'], t['x'], t['y'] = r.u('HBxII'); t['lon0'], t['lat0'] = r.u('dd'); t['widthM'], t['heightM'] = r.u('ff')
    hmin, n, step = r.u('fHf'); t['hmin'] = hmin; t['height'] = hmin + r.arr('<u2', n * n).reshape(n, n).astype(np.float32) * step
    n = r.u('H'); t['landcover'] = r.arr('u1', n * n).reshape(n, n)
    if magic == b'BWO1':
        n = t['landcover'].shape[0]
        t['massH'] = r.arr('u1', n * n).reshape(n, n) / 2.0; t['massCov'] = r.arr('u1', n * n).reshape(n, n) / 255.0
        t['roads'] = []
        for _ in range(r.u('I')):
            code, w, k = r.u('BBH'); t['roads'].append((code, w / 10, r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32)))
        t['water'] = []
        for _ in range(r.u('H')):
            k = r.u('H'); t['water'].append(r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32))
        assert r.o == len(r.b), (r.o, len(r.b)); return t
    Q = 0.02; bl = []
    for _ in range(r.u('I')):
        gid = r.b[r.o:r.o + 16].hex(); r.o += 16
        seed, base, h, minh, roofh, kind, roof, hs, tier = r.u('IffffBBBB')
        rings = []
        for _ in range(r.u('B')):
            k = r.u('H'); rings.append(r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32) * Q)
        bl.append(dict(id=gid, seed=seed, base=base, h=h, minh=minh, kind=kind, roof=roof, hsrc=hs, tier=tier, rings=rings, name=r.str()))
    t['buildings'] = bl; rd = []
    for _ in range(r.u('I')):
        code, w, br, k = r.u('BBBH'); pts = r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32) * Q; rd.append(dict(code=code, w=w / 10, bridge=br, pts=pts, name=r.str()))
    t['roads'] = rd; wp = []
    for _ in range(r.u('H')):
        kind = r.u('B'); rings = []
        for _ in range(r.u('B')):
            k = r.u('H'); rings.append(r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32) * Q)
        wp.append(dict(kind=kind, rings=rings))
    t['water'] = wp; wl = []
    for _ in range(r.u('H')):
        w, k = r.u('BH'); wl.append((w / 2, r.arr('<i2', 2 * k).reshape(k, 2).astype(np.float32) * Q))
    t['waterLines'] = wl
    n = r.u('I'); tr = r.arr([('e', '<i2'), ('n', '<i2'), ('s', 'u1')], n); t['trees'] = tr
    assert r.o == len(r.b), (r.o, len(r.b))
    return t

if __name__ == '__main__':
    t = decode(sys.argv[1])
    print({k: (len(v) if isinstance(v, list) else v) for k, v in t.items() if k not in ('height', 'landcover', 'trees', 'massH', 'massCov')},
          'trees', len(t.get('trees', [])), 'h range', float(t['height'].min()), float(t['height'].max()))
