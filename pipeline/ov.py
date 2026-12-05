"""Overture reader via pyarrow (anonymous S3), bbox-filtered by the bbox struct columns."""
import os, pyarrow.dataset as ds, pyarrow.compute as pc, pyarrow.fs as pfs
os.environ.setdefault('AWS_CA_BUNDLE','/root/.ccr/ca-bundle.crt')
REL='2026-11-18.0'
FS=pfs.S3FileSystem(anonymous=True, region='us-west-2')
def dataset(theme, typ):
    return ds.dataset(f'overturemaps-us-west-2/release/{REL}/theme={theme}/type={typ}/', filesystem=FS, format='parquet')
def read(theme, typ, bbox, columns, extra=None):
    x0,y0,x1,y1=bbox; d=dataset(theme,typ)
    f=(pc.field('bbox','xmax')>=x0)&(pc.field('bbox','xmin')<=x1)&(pc.field('bbox','ymax')>=y0)&(pc.field('bbox','ymin')<=y1)
    if extra is not None: f=f&extra
    return d.to_table(columns=columns, filter=f)
