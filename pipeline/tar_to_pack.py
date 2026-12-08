"""python3 -I tar_to_pack.py <out.sqlite> <tar.gz or tar part files...>  -> SQLite pack (store.py layout) from loose-file archives
(the Wisconsin and Minnesota v2 archives predate packs). Reads members as a stream; nothing is extracted to disk."""
import sqlite3, subprocess, sys, tarfile
out, srcs = sys.argv[1], sys.argv[2:]
c = sqlite3.connect(out); c.execute('CREATE TABLE IF NOT EXISTS t (z INTEGER, x INTEGER, y INTEGER, ext TEXT, data BLOB, PRIMARY KEY (z, x, y, ext)) WITHOUT ROWID')
cat = subprocess.Popen(['cat'] + srcs, stdout=subprocess.PIPE)
mode = 'r|gz' if srcs[0].endswith('.gz') or '.gz.' in srcs[0] else 'r|'
n = 0
with tarfile.open(fileobj=cat.stdout, mode=mode) as tf:
    for m in tf:
        if not m.isfile(): continue
        p = m.name.lstrip('./').split('/')
        while len(p) > 3 and not p[0].isdigit(): p = p[1:]   # archives with a top folder (wi2/12/x/y.bwo)
        if len(p) != 3 or not p[0].isdigit(): continue
        y, ext = p[2].rsplit('.', 1)
        if ext not in ('bwt', 'bwi', 'bwo'): continue
        c.execute('INSERT OR REPLACE INTO t VALUES (?,?,?,?,?)', (int(p[0]), int(p[1]), int(y), ext, tf.extractfile(m).read())); n += 1
        if n % 100000 == 0: c.commit(); print(n, flush=True)
c.commit(); print('tiles', n)
