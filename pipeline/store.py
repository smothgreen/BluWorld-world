"""Tile store: loose files (z/x/y.ext, the layout served to phones) or one SQLite pack per run (out/tiles.sqlite).
Packs exist because millions of 1 KB tiles cost ~8x their size in filesystem blocks; a pack costs what the bytes cost.
The pack is used when out/tiles.sqlite exists or BW_PACK=1. export_store.py turns a pack back into loose files."""
import os, sqlite3

class Store:
    def __init__(self, out):
        self.out = out; self.db = os.path.join(out, 'tiles.sqlite')
        self.pack = os.path.exists(self.db) or os.environ.get('BW_PACK') == '1'
        self._c = None; self._pid = None; self._n = 0
    def _conn(self):
        if self._c is None or self._pid != os.getpid():
            os.makedirs(self.out, exist_ok=True)
            self._c = sqlite3.connect(self.db, timeout=600); self._pid = os.getpid()
            self._c.execute('PRAGMA journal_mode=WAL'); self._c.execute('PRAGMA synchronous=NORMAL')
            self._c.execute('CREATE TABLE IF NOT EXISTS t (z INTEGER, x INTEGER, y INTEGER, ext TEXT, data BLOB, PRIMARY KEY (z, x, y, ext)) WITHOUT ROWID')
            self._c.commit()
        return self._c
    def path(self, z, x, y, ext): return os.path.join(self.out, str(z), str(x), f'{y}.{ext}')
    def get(self, z, x, y, ext):
        if self.pack:
            r = self._conn().execute('SELECT data FROM t WHERE z=? AND x=? AND y=? AND ext=?', (z, x, y, ext)).fetchone()
            return r[0] if r else None
        p = self.path(z, x, y, ext)
        return open(p, 'rb').read() if os.path.exists(p) else None
    def has(self, z, x, y, ext):
        if self.pack: return self._conn().execute('SELECT 1 FROM t WHERE z=? AND x=? AND y=? AND ext=?', (z, x, y, ext)).fetchone() is not None
        return os.path.exists(self.path(z, x, y, ext))
    def put(self, z, x, y, ext, data):
        """Writes only if the bytes differ. Returns True when written (content-addressed publishing)."""
        if self.get(z, x, y, ext) == data: return False
        if self.pack:
            c = self._conn(); c.execute('INSERT OR REPLACE INTO t VALUES (?,?,?,?,?)', (z, x, y, ext, data)); self._n += 1
            if self._n % 500 == 0: c.commit()
            return True
        p = self.path(z, x, y, ext); os.makedirs(os.path.dirname(p), exist_ok=True)
        tmp = f'{p}.{os.getpid()}.tmp'; open(tmp, 'wb').write(data); os.replace(tmp, p); return True
    def keys(self, z, ext):
        if self.pack:
            yield from self._conn().execute('SELECT x, y FROM t WHERE z=? AND ext=?', (z, ext)).fetchall(); return
        d = os.path.join(self.out, str(z))
        if not os.path.isdir(d): return
        for xs in os.listdir(d):
            for f in os.listdir(os.path.join(d, xs)):
                if f.endswith('.' + ext): yield int(xs), int(f[:-len(ext) - 1])
    def commit(self):
        if self.pack and self._c is not None: self._c.commit()
