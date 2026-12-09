"""Upload the z8 regional / z5 national levels: one object per tile (us/v2/<z>/<x>/<y>.bwo), the whole pack gzipped for
bundling into the app (us/v2/lod/us-lod.sqlite.gz), and us/v2/lod/manifest.json. python3 -I lod_upload.py <lod.sqlite>"""
import gzip, hashlib, json, os, shutil, sqlite3, sys
from concurrent.futures import ThreadPoolExecutor
import boto3
src = sys.argv[1]
s3 = boto3.client('s3', endpoint_url=os.environ['R2_ENDPOINT'], aws_access_key_id=os.environ['R2_ACCESS_KEY_ID'],
                  aws_secret_access_key=os.environ['R2_SECRET_ACCESS_KEY'], region_name='auto'); B = os.environ.get('R2_BUCKET', 'bluworld-tiles')
rows = sqlite3.connect(src).execute('SELECT z, x, y, data FROM t').fetchall()
def put(r):
    z, x, y, d = r; s3.put_object(Bucket=B, Key=f'us/v2/{z}/{x}/{y}.bwo', Body=d, ContentType='application/octet-stream'); return z, x, y, len(d), hashlib.sha256(d).hexdigest()[:16]
with ThreadPoolExecutor(16) as ex: man = list(ex.map(put, rows))
gz = src + '.gz'
with open(src, 'rb') as f, gzip.open(gz, 'wb', 9) as g: shutil.copyfileobj(f, g)
s3.upload_file(gz, B, 'us/v2/lod/us-lod.sqlite.gz')
by = {}
for z, x, y, n, h in man: by.setdefault(str(z), {})[f'{x}/{y}'] = [n, h]
s3.put_object(Bucket=B, Key='us/v2/lod/manifest.json', Body=json.dumps(dict(format='BWO1', levels=by, packBytes=os.path.getsize(gz))).encode())
print({z: (len(v), sum(a[0] for a in v.values())) for z, v in by.items()}, 'pack gz', os.path.getsize(gz))
