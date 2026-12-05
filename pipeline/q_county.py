import sys, json, time, pyarrow.compute as pc
sys.path.insert(0,'/home/user/bwworld'); import ov, shapely
t=time.time()
tb=ov.read('divisions','division_area',(-89.9,42.8,-88.95,43.35),['id','names','subtype','region','geometry'],
   (pc.field('subtype')=='county')&(pc.field('region')=='US-WI'))
for r in tb.to_pylist():
    print(r['id'], r['names']['primary'])
    if r['names']['primary'].startswith('Dane'):
        g=shapely.from_wkb(r['geometry']); print(g.bounds, g.area)
        json.dump({"type":"Feature","properties":{"id":r['id'],"name":r['names']['primary']},"geometry":shapely.geometry.mapping(g)},open(sys.argv[1],'w'))
print(time.time()-t,'s')
