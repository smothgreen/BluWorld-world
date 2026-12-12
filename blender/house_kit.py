"""BluWorld house + street-tree kit, authored in Blender (bpy). Original geometry, no purchased assets.
Run:  python3 blender/house_kit.py <out_dir>     (Blender as a Python module: pip install bpy)
Writes <out_dir>/house-kit.blend (editable source), house-kit.glb (preview/import), house-kit.bwk (compact runtime kit that
unity/BwHouseKit.cs stamps into tile meshes; the same file drives the offline previews).

Piece frame: x = along the wall (right when facing it), y = out of the wall (+y toward the street), z = up. Metres.
Every face carries a paint slot (material name) so the runtime recolours per house:
  trim, glass, glass_hi, door, wall, wall_dark, roof, brick, porch_floor, metal, bark, leaf_red, leaf_gold, leaf_green
BWK1 (little endian): b'BWK1', u16 pieces; per piece: u8 name_len, name, u32 nv, nv x (f32 x,y,z, u8 r,g,b, u8 slot), u32 nt, nt x 3 u32.
"""
import math, os, struct, sys
import bpy, bmesh
from mathutils import Vector

SLOTS = ['trim', 'glass', 'glass_hi', 'door', 'wall', 'wall_dark', 'roof', 'brick', 'porch_floor', 'metal', 'bark', 'leaf_red', 'leaf_gold', 'leaf_green']
BASE = {  # default colours (sRGB 0-255) taken from the BluWorld references: warm whites, sky glass, maple reds and golds
    'trim': (242, 238, 228), 'glass': (92, 132, 178), 'glass_hi': (178, 208, 236), 'door': (128, 52, 40), 'wall': (214, 200, 170),
    'wall_dark': (150, 138, 116), 'roof': (84, 80, 82), 'brick': (150, 74, 56), 'porch_floor': (170, 160, 146), 'metal': (60, 62, 66),
    'bark': (46, 38, 34), 'leaf_red': (200, 66, 42), 'leaf_gold': (226, 158, 48), 'leaf_green': (96, 136, 64)}

def reset():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    for s in SLOTS:
        m = bpy.data.materials.new(s); c = BASE[s]; m.diffuse_color = (*(pow(v / 255, 2.2) for v in c), 1)

class Piece:
    """Collects boxes/quads/prisms into one bmesh with per-vertex colour and per-face slot."""
    def __init__(s, name):
        s.name = name; s.bm = bmesh.new(); s.col = s.bm.loops.layers.color.new('col')
    def face(s, pts, slot, cols=None, smooth=False):
        vs = [s.bm.verts.new(p) for p in pts]; f = s.bm.faces.new(vs); f.material_index = SLOTS.index(slot); f.smooth = smooth
        for i, l in enumerate(f.loops):
            c = cols[i] if cols else BASE[slot]; l[s.col] = (c[0] / 255, c[1] / 255, c[2] / 255, 1)
        return f
    def box(s, x0, y0, z0, x1, y1, z1, slot, shade=True, skip=()):
        P = lambda x, y, z: Vector((x, y, z))
        c = BASE[slot]; k = lambda f: tuple(min(255, int(v * f)) for v in c) if shade else c
        faces = {'top': ([P(x0, y0, z1), P(x1, y0, z1), P(x1, y1, z1), P(x0, y1, z1)], 1.06), 'bottom': ([P(x0, y1, z0), P(x1, y1, z0), P(x1, y0, z0), P(x0, y0, z0)], 0.7),
                 'front': ([P(x0, y1, z0), P(x1, y1, z0), P(x1, y1, z1), P(x0, y1, z1)], 1.0), 'back': ([P(x1, y0, z0), P(x0, y0, z0), P(x0, y0, z1), P(x1, y0, z1)], 0.8),
                 'left': ([P(x0, y0, z0), P(x0, y1, z0), P(x0, y1, z1), P(x0, y0, z1)], 0.9), 'right': ([P(x1, y1, z0), P(x1, y0, z0), P(x1, y0, z1), P(x1, y1, z1)], 0.9)}
        for n, (pts, f) in faces.items():
            if n in skip: continue
            s.face(pts, slot, [k(f)] * 4)
    def done(s):
        me = bpy.data.meshes.new(s.name); s.bm.to_mesh(me); s.bm.free()
        for m in SLOTS: me.materials.append(bpy.data.materials[m])
        ob = bpy.data.objects.new(s.name, me); bpy.context.scene.collection.objects.link(ob); return ob

# ---------------- windows ----------------
def window(name, w, h, depth, muntins=True):
    """Double-hung window on the wall plane y=0. LOD0: casing and sill stand proud (depth), glass sits back near the wall,
    reveal faces between them make it read as inset. Glass carries a sky gradient plus a soft diagonal highlight."""
    p = Piece(name); t = 0.11; d = depth
    # casing
    p.box(-w / 2 - t, 0, -0.02, -w / 2, d, h + 0.02, 'trim', skip=('back',))
    p.box(w / 2, 0, -0.02, w / 2 + t, d, h + 0.02, 'trim', skip=('back',))
    p.box(-w / 2 - t - 0.04, 0, h, w / 2 + t + 0.04, d + 0.02, h + 0.14, 'trim', skip=('back',))       # head with a small cap
    p.box(-w / 2 - t - 0.06, 0, -0.07, w / 2 + t + 0.06, d + 0.06, -0.01, 'trim', skip=('back',))      # sill
    # reveal (inside faces of the opening, wall_dark), from glass plane to casing face
    g = 0.015
    p.face([Vector((-w / 2, g, 0)), Vector((-w / 2, d, 0)), Vector((-w / 2, d, h)), Vector((-w / 2, g, h))], 'wall_dark')
    p.face([Vector((w / 2, d, 0)), Vector((w / 2, g, 0)), Vector((w / 2, g, h)), Vector((w / 2, d, h))], 'wall_dark')
    p.face([Vector((-w / 2, g, h)), Vector((-w / 2, d, h)), Vector((w / 2, d, h)), Vector((w / 2, g, h))], 'wall_dark')
    # glass: two sashes, sky gradient (light at the top, deeper blue below) and a diagonal highlight band
    top, bot = BASE['glass_hi'], BASE['glass']
    def gq(z0, z1):
        a = lambda z: tuple(int(bot[i] + (top[i] - bot[i]) * (z / h) ** 0.8) for i in range(3))
        p.face([Vector((-w / 2, g, z0)), Vector((w / 2, g, z0)), Vector((w / 2, g, z1)), Vector((-w / 2, g, z1))], 'glass', [a(z0), a(z0), a(z1), a(z1)])
    gq(0, h / 2 - 0.03); gq(h / 2 + 0.03, h)
    hi = BASE['glass_hi']; e = g + 0.003
    p.face([Vector((-w / 2 + 0.08, e, h * 0.62)), Vector((-w / 2 + 0.26, e, h * 0.62)), Vector((-w / 2 + 0.52, e, h * 0.95)), Vector((-w / 2 + 0.34, e, h * 0.95))], 'glass_hi', [hi] * 4)
    # meeting rail and muntin
    p.box(-w / 2, g, h / 2 - 0.04, w / 2, g + 0.05, h / 2 + 0.04, 'trim', skip=('back',))
    if muntins: p.box(-0.02, g, h / 2, 0.02, g + 0.03, h, 'trim', skip=('back',))
    return p.done()

def window_far(name, w, h):
    """LOD1: flat casing quad + glass quad, no depth (4 tris). Used past the detail radius."""
    p = Piece(name); t = 0.11
    p.face([Vector((-w / 2 - t, 0.02, -0.07)), Vector((w / 2 + t, 0.02, -0.07)), Vector((w / 2 + t, 0.02, h + 0.14)), Vector((-w / 2 - t, 0.02, h + 0.14))], 'trim')
    top, bot = BASE['glass_hi'], BASE['glass']
    p.face([Vector((-w / 2, 0.03, 0)), Vector((w / 2, 0.03, 0)), Vector((w / 2, 0.03, h)), Vector((-w / 2, 0.03, h))], 'glass', [bot, bot, top, top])
    return p.done()

# ---------------- doors, porches, chimneys ----------------
def door(name):
    w, h, d = 0.95, 2.1, 0.12; p = Piece(name); t = 0.13
    p.box(-w / 2 - t, 0, 0, -w / 2, d, h + 0.02, 'trim', skip=('back', 'bottom'))
    p.box(w / 2, 0, 0, w / 2 + t, d, h + 0.02, 'trim', skip=('back', 'bottom'))
    p.box(-w / 2 - t - 0.06, 0, h, w / 2 + t + 0.06, d + 0.04, h + 0.2, 'trim', skip=('back',))         # pediment-ish head
    g = 0.02
    p.face([Vector((-w / 2, g, 0)), Vector((w / 2, g, 0)), Vector((w / 2, g, h)), Vector((-w / 2, g, h))], 'door')
    for z0, z1 in ((0.15, 0.9), (1.0, 1.45)):                                                            # raised panels
        for x0 in (-w / 2 + 0.1, 0.06): p.box(x0, g, z0, x0 + w / 2 - 0.16, g + 0.025, z1, 'door', skip=('back',))
    top, bot = BASE['glass_hi'], BASE['glass']
    p.face([Vector((-w / 2 + 0.12, g + 0.03, 1.55)), Vector((w / 2 - 0.12, g + 0.03, 1.55)), Vector((w / 2 - 0.12, g + 0.03, h - 0.12)), Vector((-w / 2 + 0.12, g + 0.03, h - 0.12))], 'glass', [bot, bot, top, top])
    p.box(0.28, g, 1.0, 0.36, g + 0.07, 1.06, 'metal')                                                   # knob
    for i, (yy, zz) in enumerate(((0.35, 0.0), (0.7, -0.18), (1.05, -0.36))):                             # three stoop steps
        p.box(-w / 2 - 0.3, 0, zz - 0.18, w / 2 + 0.3, yy, zz, 'porch_floor', skip=('back',))
    return p.done()

def column(name):
    """Porch column, 1 m tall (runtime scales z): square shaft with base and cap."""
    p = Piece(name)
    p.box(-0.13, -0.13, 0, 0.13, 0.13, 0.08, 'trim', skip=('bottom',))
    p.box(-0.09, -0.09, 0.08, 0.09, 0.09, 0.9, 'trim', skip=('bottom', 'top'))
    p.box(-0.14, -0.14, 0.9, 0.14, 0.14, 1.0, 'trim', skip=('bottom',))
    return p.done()

def rail(name):
    """1 m railing segment (runtime scales x): top and bottom rail, 6 balusters."""
    p = Piece(name)
    p.box(-0.5, -0.04, 0.82, 0.5, 0.04, 0.9, 'trim', skip=('left', 'right'))
    p.box(-0.5, -0.03, 0.08, 0.5, 0.03, 0.14, 'trim', skip=('left', 'right'))
    for i in range(6):
        x = -0.5 + (i + 0.5) / 6; p.box(x - 0.02, -0.02, 0.14, x + 0.02, 0.02, 0.82, 'trim', skip=('top', 'bottom'))
    return p.done()

def chimney(name):
    p = Piece(name)
    p.box(-0.32, -0.32, 0, 0.32, 0.32, 1.0, 'brick', skip=('bottom', 'top'))
    p.box(-0.38, -0.38, 1.0, 0.38, 0.38, 1.1, 'trim', skip=())
    p.box(-0.14, -0.14, 1.1, 0.14, 0.14, 1.22, 'metal', skip=('bottom',))
    return p.done()

# ---------------- trees ----------------
def tree(name, leaf, seed, far=False, sub=2):
    """Rounded canopy of lumpy clusters, trunk and three branches running up into it (crown style B). Vertex colour bakes a
    warm sunlit top, cool shaded underside and darker inner lumps, so it reads without per-leaf geometry."""
    import random; rnd = random.Random(seed); p = Piece(name)
    base = BASE[leaf]
    def lump(cx, cy, cz, r, sub):
        bm = bmesh.new(); bmesh.ops.create_icosphere(bm, subdivisions=sub, radius=r)
        for v in bm.verts:
            n = v.co.normalized(); v.co = v.co * (0.86 + 0.24 * rnd.random()); v.co += Vector((cx, cy, cz))
        def shade(q):
            up = (q.z - (cz - r)) / (2 * r); side = (q.x - cx) * -0.55 + (q.y - cy) * -0.6   # sun from the south-west
            k = 0.52 + 0.52 * up + 0.16 * max(-1, min(1, side / r)) + 0.06 * (math.sin(q.x * 12.9 + q.y * 78.2 + q.z * 37.7) * 0.5)
            return (min(255, int(base[0] * k + 22 * up)), min(255, int(base[1] * k + 12 * up)), min(255, int(base[2] * k * 0.9)))
        for f in bm.faces:
            pts = [v.co.copy() for v in f.verts]
            p.face(pts, leaf, [shade(q) for q in pts], smooth=True)
        bm.free()
    if far:
        lump(0, 0, 6.2, 3.4, 2)
        p.box(-0.18, -0.18, 0, 0.18, 0.18, 3.2, 'bark', skip=('bottom', 'top'))
        return p.done()
    # trunk (hexagonal, tapering) and branches
    def limb(a, b, r0, r1, sides=6):
        d = (b - a).normalized(); u = d.cross(Vector((0, 0, 1)))
        if u.length < 1e-3: u = Vector((1, 0, 0))
        u.normalize(); v = d.cross(u)
        ring = lambda c, r: [c + (u * math.cos(2 * math.pi * i / sides) + v * math.sin(2 * math.pi * i / sides)) * r for i in range(sides)]
        A, B = ring(a, r0), ring(b, r1)
        for i in range(sides):
            j = (i + 1) % sides; p.face([A[i], A[j], B[j], B[i]], 'bark')
    limb(Vector((0, 0, -0.2)), Vector((0, 0, 3.4)), 0.24, 0.16)
    for k in range(3):
        ang = 2 * math.pi * (k / 3 + rnd.random() * 0.2); end = Vector((math.cos(ang) * 1.6, math.sin(ang) * 1.6, 5.2 + rnd.random()))
        limb(Vector((0, 0, 3.0)), end, 0.12, 0.05, 5)
    # canopy clusters
    lump(0, 0, 6.4, 2.6, sub)
    for k in range(9):
        ang = 2 * math.pi * k / 9 + rnd.random() * 0.4; rr = 1.7 + rnd.random() * 0.9
        lump(math.cos(ang) * rr, math.sin(ang) * rr, 5.6 + rnd.random() * 1.6, 1.5 + rnd.random() * 0.5, sub)
    lump(0.3, -0.2, 8.0, 1.6, sub)
    return p.done()

# ---------------- export ----------------
def export_bwk(path, objs):
    out = [b'BWK1', struct.pack('<H', len(objs))]
    for ob in objs:
        me = ob.data; me.calc_loop_triangles(); col = me.color_attributes.get('col')
        verts, tris, index = [], [], {}
        for lt in me.loop_triangles:
            slot = me.polygons[lt.polygon_index].material_index; tri = []
            for li in lt.loops:
                co = tuple(round(v, 4) for v in me.vertices[me.loops[li].vertex_index].co)
                c = col.data[li].color if col is not None else (1, 1, 1, 1)
                rgb = tuple(int(round(max(0, min(1, v)) * 255)) for v in c[:3])
                key = (co, rgb, slot)
                if key not in index: index[key] = len(verts); verts.append(key)
                tri.append(index[key])
            tris.append(tri)
        nm = ob.name.encode(); out.append(struct.pack('<B', len(nm)) + nm + struct.pack('<I', len(verts)))
        out.append(b''.join(struct.pack('<fffBBBB', *co, *rgb, slot) for co, rgb, slot in verts))
        out.append(struct.pack('<I', len(tris)) + b''.join(struct.pack('<III', *t) for t in tris))
        print(f'{ob.name:16s} verts {len(verts):5d} tris {len(tris):5d}')
    open(path, 'wb').write(b''.join(out))

def main(out):
    os.makedirs(out, exist_ok=True); reset()
    objs = [window('win', 0.9, 1.5, 0.13), window('win_wide', 1.5, 1.4, 0.13, muntins=False), window('win_small', 0.7, 0.9, 0.11),
            window_far('win_far', 0.9, 1.5), window_far('win_wide_far', 1.5, 1.4), window_far('win_small_far', 0.7, 0.9),
            door('door'), column('column'), rail('rail'), chimney('chimney'),
            tree('tree_red', 'leaf_red', 1), tree('tree_gold', 'leaf_gold', 2), tree('tree_green', 'leaf_green', 3), tree('tree_green2', 'leaf_green', 4),
            tree('tree_mid_red', 'leaf_red', 1, sub=1), tree('tree_mid_gold', 'leaf_gold', 2, sub=1), tree('tree_mid_green', 'leaf_green', 3, sub=1),
            tree('tree_far_red', 'leaf_red', 5, far=True), tree('tree_far_gold', 'leaf_gold', 6, far=True), tree('tree_far_green', 'leaf_green', 7, far=True)]
    for i, ob in enumerate(objs): ob.location.x = (i % 6) * 6; ob.location.y = (i // 6) * 12
    export_bwk(os.path.join(out, 'house-kit.bwk'), objs)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(os.path.join(out, 'house-kit.blend')))
    try: bpy.ops.export_scene.gltf(filepath=os.path.join(out, 'house-kit.glb'), export_format='GLB')
    except Exception as e: print('glb export skipped:', e)

if __name__ == '__main__':
    main(sys.argv[1] if len(sys.argv) > 1 else 'blender/out')
