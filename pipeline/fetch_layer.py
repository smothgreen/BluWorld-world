"""python3 fetch_layer.py <theme> <type> <x0,y0,x1,y1> <out.parquet> [cols]"""
import sys, time, pyarrow.parquet as pq
sys.path.insert(0,'/home/user/bwworld'); import ov
th,ty,bb,out=sys.argv[1:5]; bbox=tuple(map(float,bb.split(',')))
cols=sys.argv[5].split(',') if len(sys.argv)>5 else None
d=ov.dataset(th,ty); 
if cols is None: print(d.schema)
t=time.time(); tb=ov.read(th,ty,bbox,cols); pq.write_table(tb,out,compression='zstd')
print(th,ty,tb.num_rows,'rows',round(time.time()-t,1),'s')
