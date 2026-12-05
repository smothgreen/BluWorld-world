"""Top-down state map straight from the z12 overview tiles: land cover, water, building mass. python3 -I state_map.py <out_dir> <png> [px_per_tile]"""
import os, sys, numpy as np
from PIL import Image, ImageDraw
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'pipeline')); sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..'))
from decode import decode
from render import LC_RGB
out, png = sys.argv[1], sys.argv[2]; ppt = int(sys.argv[3]) if len(sys.argv) > 3 else 32
T = []
for xs in os.listdir(os.path.join(out, '12')):
    for f in os.listdir(os.path.join(out, '12', xs)): T.append((int(xs), int(f[:-4])))
x0 = min(t[0] for t in T); y0 = min(t[1] for t in T); W = (max(t[0] for t in T) - x0 + 1) * ppt; H = (max(t[1] for t in T) - y0 + 1) * ppt
img = Image.new('RGB', (W, H), (54, 104, 170)); d = ImageDraw.Draw(img)
lut = np.array([LC_RGB.get(k, (200, 200, 200)) for k in range(256)], np.float32)
for x, y in T:
    t = decode(os.path.join(out, '12', str(x), f'{y}.bwo'))
    rgb = lut[t['landcover']]; mass = t['massCov'][..., None]; rgb = rgb * (1 - mass * 0.8) + np.array([235, 225, 210]) * mass * 0.8
    h = t['height'][:-1, :-1]; gy, gx = np.gradient(h); rgb *= np.clip(1 - (gx - gy) * 0.02, 0.75, 1.25)[..., None]
    tile = Image.fromarray(np.clip(rgb, 0, 255).astype(np.uint8)).resize((ppt, ppt), Image.BILINEAR)
    ox, oy = (x - x0) * ppt, (y - y0) * ppt; img.paste(tile, (ox, oy))
    s = ppt / t['widthM']
    for code, w, pts in t['roads']:
        if code <= 2: d.line([(ox + ppt / 2 + e * s, oy + ppt / 2 - n * s) for e, n in pts], fill=(250, 246, 236), width=1)
img.save(png); print(png, img.size, len(T), 'tiles')
