"""python3 fetch_layer.py <theme> <type> <x0,y0,x1,y1> <out.parquet> [cols]
Streams matching record batches to disk with bounded read-ahead, so memory stays well under 1 GB even for big areas."""
import os, sys, time, pyarrow as pa, pyarrow.parquet as pq, pyarrow.compute as pc
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__))); import ov
th, ty, bb, out = sys.argv[1:5]; x0, y0, x1, y1 = map(float, bb.split(','))
cols = sys.argv[5].split(',') if len(sys.argv) > 5 else None
d = ov.dataset(th, ty)
if cols is None: print(d.schema); cols = d.schema.names
f = (pc.field('bbox', 'xmax') >= x0) & (pc.field('bbox', 'xmin') <= x1) & (pc.field('bbox', 'ymax') >= y0) & (pc.field('bbox', 'ymin') <= y1)
t = time.time(); sc = d.scanner(columns=cols, filter=f, batch_readahead=4, fragment_readahead=4)
w = None; n = 0
for b in sc.to_batches():
    if b.num_rows == 0: continue
    if w is None: w = pq.ParquetWriter(out, b.schema, compression='zstd')
    w.write_batch(b); n += b.num_rows
if w is None: pq.write_table(sc.projected_schema.empty_table(), out, compression='zstd')
else: w.close()
print(th, ty, n, 'rows', round(time.time() - t, 1), 's')
