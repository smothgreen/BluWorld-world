"""python3 -I export_store.py <pack dir or tiles.sqlite> <out_dir>   -> loose z/x/y.ext files (the layout the phone streams)"""
import os, sqlite3, sys
src, out = sys.argv[1:3]; db = src if src.endswith('.sqlite') else os.path.join(src, 'tiles.sqlite')
n = 0
for z, x, y, ext, data in sqlite3.connect(db).execute('SELECT z, x, y, ext, data FROM t'):
    d = os.path.join(out, str(z), str(x)); os.makedirs(d, exist_ok=True); open(os.path.join(d, f'{y}.{ext}'), 'wb').write(data); n += 1
print('exported', n)
