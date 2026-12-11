"""Build 1/3 arc-second DEM cells (USGS_13_<cell>.tif layout and grid) for areas outside the US: USGS 3DEP where it exists,
holes filled from Canada's MRDEM-30 (NRCan, 30 m DTM, one cloud-optimised GeoTIFF read by window over HTTPS).
python3 -I dem_ca.py <dem_dir> <cell> [<cell> ...]     cells like n44w080 (north edge, west edge)"""
import math, os, shutil, sys, urllib.request
import numpy as np, rasterio
from rasterio.warp import reproject, transform_bounds, Resampling
from rasterio.transform import from_origin
os.environ.setdefault('CURL_CA_BUNDLE', '/root/.ccr/ca-bundle.crt'); os.environ.setdefault('GDAL_HTTP_MULTIRANGE', 'YES')
MR = '/vsicurl/https://canelevation-dem.s3.ca-central-1.amazonaws.com/mrdem-30/mrdem-30-dtm.tif'
USGS = 'https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/13/TIFF/current/{n}/USGS_13_{n}.tif'
dem = sys.argv[1]; R = 1 / 10800; NP = 10812; ND = -999999.0
for n in sys.argv[2:]:
    out = os.path.join(dem, f'USGS_13_{n}.tif')
    if os.path.exists(out) and os.path.exists(out + '.ca'): print(n, 'have'); continue
    N = int(n[1:3]); W = -int(n[4:7]); tr = from_origin(W - 6 * R, N + 6 * R, R, R)
    a = np.full((NP, NP), np.nan, np.float32); src = 'none'
    try:
        tmp = out + '.usgs'
        with urllib.request.urlopen(USGS.format(n=n), timeout=120) as r, open(tmp, 'wb') as w: shutil.copyfileobj(r, w, 1 << 22)
        with rasterio.open(tmp) as d:
            u = d.read(1).astype(np.float32); u[u <= -1e5] = np.nan
            if u.shape == a.shape and abs(d.transform.c - tr.c) < R / 2 and abs(d.transform.f - tr.f) < R / 2: a = u
            else: reproject(u, a, src_transform=d.transform, src_crs=d.crs, dst_transform=tr, dst_crs='EPSG:4269', resampling=Resampling.bilinear, src_nodata=np.nan, dst_nodata=np.nan)
        os.remove(tmp); src = 'usgs'
    except urllib.error.HTTPError as e:
        if e.code != 404: raise
    hole = np.isnan(a)
    if hole.any():
        with rasterio.open(MR) as m:
            b = transform_bounds('EPSG:4269', m.crs, W - 0.01, N - 1.01, W + 1.01, N + 0.01)
            win = rasterio.windows.from_bounds(*b, transform=m.transform).round_offsets().round_lengths()
            v = m.read(1, window=win, boundless=True, fill_value=m.nodata).astype(np.float32)
            if m.nodata is not None: v[v == m.nodata] = np.nan
            f = np.full_like(a, np.nan)
            reproject(v, f, src_transform=m.window_transform(win), src_crs=m.crs, dst_transform=tr, dst_crs='EPSG:4269', resampling=Resampling.bilinear, src_nodata=np.nan, dst_nodata=np.nan)
        a[hole] = f[hole]; src += '+mrdem'
    a = np.where(np.isnan(a), ND, a).astype(np.float32)
    with rasterio.open(out, 'w', driver='GTiff', width=NP, height=NP, count=1, dtype='float32', crs='EPSG:4269', transform=tr, nodata=ND,
                       compress='deflate', predictor=3, tiled=True, blockxsize=512, blockysize=512) as w: w.write(a, 1)
    open(out + '.ca', 'w').write(src); print(n, src, 'holes left', int((a == ND).sum()), flush=True)
