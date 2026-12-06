"""Coverage report from bake manifests: per county buildings, tiles, size and height-source mix.
python3 -I pipeline/report.py <out_dir> <title> [out.md]"""
import glob, json, os, sys, time
out, title = sys.argv[1], sys.argv[2]; rows = []; T = dict(b=0, tiles=0, bytes=0); HS = {}
for f in sorted(glob.glob(os.path.join(out, 'manifest-*.json'))):
    n = os.path.basename(f)[9:-5]
    if n == 'overview' or n.endswith('-patch'): continue
    m = json.load(open(f)); hs = m.get('heightSources', {}); b = max(m['totals']['b'], 1)
    real = sum(v for k, v in hs.items() if k != 'fallback')
    rows.append((n, m['totals']['b'], len(m['tiles']), m['totals']['bytes'], 100 * real / b, m.get('built', '')))
    T['b'] += m['totals']['b']; T['tiles'] += len(m['tiles']); T['bytes'] += m['totals']['bytes']
    for k, v in hs.items(): HS[k] = HS.get(k, 0) + v
L = [f'# {title}: coverage ({time.strftime("%Y-%m-%d")})', '',
     f"{len(rows)} areas, {T['b']:,} buildings, {T['tiles']:,} street tiles, {T['bytes'] / 1e9:.2f} GB.", '',
     'Height sources: ' + ', '.join(f'{k} {v:,} ({100 * v / max(T["b"], 1):.1f}%)' for k, v in sorted(HS.items(), key=lambda kv: -kv[1])), '',
     '| Area | Buildings | Street tiles | MB | Real height % | Baked |', '| --- | --- | --- | --- | --- | --- |']
L += [f'| {n} | {b:,} | {t:,} | {by / 1e6:.0f} | {r:.0f} | {d} |' for n, b, t, by, r, d in sorted(rows, key=lambda r: -r[1])]
s = '\n'.join(L) + '\n'
if len(sys.argv) > 3: open(sys.argv[3], 'w').write(s)
print(s[:1200])
