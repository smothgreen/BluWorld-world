"""Top-down proof renders straight from decoded tiles (not from the source data).
python3 -I render.py coverage <out_dir> <png>                     whole-region coverage map (buildings per tile, height-source mix)
python3 -I render.py area <out_dir> <x0> <y0> <x1> <y1> <px_per_tile> <png>   map of a tile range, shaded by elevation
"""
import json, math, os, sys
import numpy as np
from PIL import Image, ImageDraw
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from decode import decode

LC_RGB = {0: (214, 206, 180), 1: (64, 120, 190), 2: (64, 112, 58), 3: (128, 140, 84), 4: (150, 178, 100), 5: (196, 186, 120),
          6: (96, 140, 120), 7: (190, 176, 150), 8: (176, 170, 160), 9: (156, 184, 112), 10: (120, 170, 90), 11: (170, 166, 160),
          12: (226, 210, 160), 13: (130, 186, 96), 14: (150, 190, 110), 15: (186, 170, 130)}
ROAD_RGB = lambda c: (250, 250, 250) if c <= 5 else ((236, 232, 224) if c <= 9 else ((200, 120, 100) if c == 20 else (226, 214, 190)))
HS_RGB = [(220, 60, 60), (240, 150, 40), (230, 210, 60), (90, 170, 220), (120, 120, 220), (160, 160, 160), (220, 60, 160)]

def area(out, x0, y0, x1, y1, ppt, png):
    W, H = (x1 - x0 + 1) * ppt, (y1 - y0 + 1) * ppt; img = Image.new('RGB', (W, H), (40, 40, 40)); d = ImageDraw.Draw(img, 'RGBA')
    for x in range(x0, x1 + 1):
        for y in range(y0, y1 + 1):
            p = os.path.join(out, '16', str(x), f'{y}.bwt')
            if not os.path.exists(p): continue
            t = decode(p); ox, oy = (x - x0) * ppt, (y - y0) * ppt; sx = ppt / t['widthM']; sy = ppt / t['heightM']
            def P(a): return [(ox + ppt / 2 + e * sx, oy + ppt / 2 - n * sy) for e, n in a]
            lc = t['landcover']; n = lc.shape[0]
            hs = t['height']; hh = np.array(Image.fromarray(hs).resize((n, n)))
            gy, gx = np.gradient(hh); shade = np.clip(1 - (gx - gy) * 0.08, 0.7, 1.25)
            rgb = np.array([[LC_RGB.get(int(v), (255, 0, 255)) for v in row] for row in lc], np.float32) * shade[..., None]
            img.paste(Image.fromarray(np.clip(rgb, 0, 255).astype(np.uint8)).resize((ppt, ppt), Image.NEAREST), (ox, oy))
            for wp in t['water']:
                d.polygon(P(wp['rings'][0]), fill=(60, 118, 196) if wp['kind'] == 1 else (90, 200, 230))
            for w_, pts in t['waterLines']: d.line(P(pts), fill=(60, 118, 196), width=max(1, int(w_ * sx)))
            for r in sorted(t['roads'], key=lambda r: -r['code']):
                d.line(P(r['pts']), fill=ROAD_RGB(r['code']), width=max(1, int(r['w'] * sx)))
            for tr in t['trees']:
                cx, cy = ox + ppt / 2 + tr['e'] * 0.02 * sx, oy + ppt / 2 - tr['n'] * 0.02 * sy; rr = max(1, 3.5 * sx)
                d.ellipse((cx - rr, cy - rr, cx + rr, cy + rr), fill=(46, 92, 40, 200))
            for b in sorted(t['buildings'], key=lambda b: b['h']):
                v = int(np.clip(150 + b['h'] * 2.2, 150, 245)); col = (v, int(v * 0.9), int(v * 0.8)) if b['tier'] < 2 else (240, 120, 80)
                d.polygon(P(b['rings'][0]), fill=col, outline=(90, 80, 70))
    img.save(png); print(png, img.size)

def coverage(out, png):
    m = json.load(open(os.path.join(out, 'manifest.json'))); T = m['tiles']
    xs = [t[0] for t in T]; ys = [t[1] for t in T]; x0, y0 = min(xs), min(ys); W, H = max(xs) - x0 + 1, max(ys) - y0 + 1
    a = np.zeros((H, W, 3), np.uint8); a[:] = (30, 30, 34)
    for x, y, nb, sh, b in T:
        v = min(255, int(40 + math.sqrt(b) * 12)); a[y - y0, x - x0] = (v // 3, v // 2, v) if b else (60, 80, 60)
    img = Image.fromarray(a).resize((W * 4, H * 4), Image.NEAREST); img.save(png); print(png, img.size)

if __name__ == '__main__':
    if sys.argv[1] == 'coverage': coverage(sys.argv[2], sys.argv[3])
    else: area(sys.argv[2], *map(int, sys.argv[3:8]), sys.argv[8])
