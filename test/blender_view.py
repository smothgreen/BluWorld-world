"""Cycles preview of a spot, from the exact meshes the Unity mesh kit builds (MeshDump.exe) plus the Blender kit trees.
NOT a Unity capture: real lighting (warm sun, Nishita sky for cool fill) and smooth normals, but Cycles, not the phone shader.
python3 test/blender_view.py <out.png> <lon> <lat> <heading> <dist_m> <cam_h_m> [radius_m W H fov look_h_m]
Env: BW_KIT (kit .bwk, required), BW_DETAIL near|far (which detail mesh joins the shell), BW_SAMPLES (default 32)."""
import math, os, subprocess, sys
import numpy as np
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, HERE)
import bpy, bmesh
from mathutils import Vector
from spot import street_tiles
from render3d import load
import kit as K

def main():
    out, lon, lat, hd, dist, ch = sys.argv[1], *map(float, sys.argv[2:7])
    radius = float(sys.argv[7]) if len(sys.argv) > 7 else 350
    W, H, fov = (int(sys.argv[8]), int(sys.argv[9]), float(sys.argv[10])) if len(sys.argv) > 10 else (1600, 1000, 55.0)
    look_h = float(sys.argv[11]) if len(sys.argv) > 11 else None
    files = street_tiles(lon, lat, radius); binp = out + '.bin'
    subprocess.run(['mono', os.environ.get('BW_MESHDUMP', os.path.join(HERE, 'MeshDump.exe')), binp, str(lon), str(lat), '0'] + files, check=True, stdout=subprocess.DEVNULL)
    V, C, T, TR = load(binp); os.remove(binp)
    near = np.hypot(V[:, 0], V[:, 2]) < 40; g = float(np.percentile(V[near, 1], 10)) if near.any() else 0.0
    # keep what the camera can plausibly see (radius) to bound memory
    keep_t = (np.hypot(V[T, 0], V[T, 2]) < radius * 1.2).all(1); T = T[keep_t]
    bpy.ops.wm.read_factory_settings(use_empty=True); sc = bpy.context.scene
    me = bpy.data.meshes.new('world'); P = np.stack([V[:, 0], V[:, 2], V[:, 1]], 1)   # Unity (E, up, N) -> Blender (E, N, up)
    me.vertices.add(len(P)); me.vertices.foreach_set('co', P.ravel())
    me.loops.add(len(T) * 3); me.loops.foreach_set('vertex_index', T.ravel().astype(np.int32))
    me.polygons.add(len(T)); me.polygons.foreach_set('loop_start', np.arange(0, len(T) * 3, 3, dtype=np.int32)); me.polygons.foreach_set('loop_total', np.full(len(T), 3, np.int32))
    col = me.color_attributes.new('col', 'BYTE_COLOR', 'CORNER')
    lc = np.concatenate([C[T.ravel()].astype(np.float32) / 255.0, np.ones((len(T) * 3, 1), np.float32)], 1)
    col.data.foreach_set('color_srgb', lc.ravel()); me.update(calc_edges=True); me.validate()
    bm = bmesh.new(); bm.from_mesh(me); bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=0.002); bm.to_mesh(me); bm.free()
    me.shade_smooth(); me.set_sharp_from_angle(angle=math.radians(38))
    mat = bpy.data.materials.new('vc'); mat.use_nodes = True; nt = mat.node_tree; bsdf = nt.nodes['Principled BSDF']
    vc = nt.nodes.new('ShaderNodeVertexColor'); vc.layer_name = 'col'
    nt.links.new(vc.outputs['Color'], bsdf.inputs['Base Color'])   # byte colour attributes are sRGB, Blender linearises them; bsdf.inputs['Roughness'].default_value = 0.72
    me.materials.append(mat); ob = bpy.data.objects.new('world', me); sc.collection.objects.link(ob)
    # camera
    a = math.radians(hd); side = float(os.environ.get('BW_SIDE', 0))   # metres to the right of the line of sight
    ex, ey = -math.sin(a) * dist + math.cos(a) * side, -math.cos(a) * dist - math.sin(a) * side
    ne = np.hypot(V[:, 0] - ex, V[:, 2] - ey) < 6; ge = float(np.percentile(V[ne, 1], 5)) if ne.any() else g
    eye = (ex, ey, ge + ch); tgt = (math.cos(a) * side, -math.sin(a) * side, ge + (look_h if look_h is not None else min(ch * 0.25, 12)))
    cam = bpy.data.cameras.new('cam'); cam.angle = math.radians(fov); cam.clip_end = 6000; co = bpy.data.objects.new('cam', cam); sc.collection.objects.link(co); sc.camera = co
    co.location = eye; co.rotation_euler = (Vector(tgt) - Vector(eye)).to_track_quat('-Z', 'Y').to_euler()
    # trees: one mesh per kit piece, linked duplicates (Cycles instances them)
    kit = K.load(os.environ['BW_KIT']); tm = {}
    def tree_mesh(name):
        if name in tm: return tm[name]
        p, c, t = kit[name]; m2 = bpy.data.meshes.new(name); m2.from_pydata(p.tolist(), [], t.tolist())
        a = m2.color_attributes.new('col', 'BYTE_COLOR', 'CORNER'); cc = c[t.ravel()].astype(np.float32) / 255.0
        a.data.foreach_set('color_srgb', np.concatenate([cc, np.ones((len(cc), 1), np.float32)], 1).ravel()); m2.shade_smooth(); m2.set_sharp_from_angle(angle=math.radians(50))
        m2.materials.append(mat); tm[name] = m2; return m2
    names = {0: 'tree_green', 1: 'tree_red', 2: 'tree_gold'}
    for i, (x, y, z, s) in enumerate(TR):
        if math.hypot(x, z) > radius * 1.2: continue
        kind = int(s // 10) - 1 if s >= 10 else 0; sc_ = s - 10 * (kind + 1) if s >= 10 else s
        nm = names.get(kind, 'tree_green')
        if kind == 0 and i % 2: nm = 'tree_green2'
        if kind == 4: nm = 'tree_far_green'; y -= 0.75 * sc_ / 0.3   # shrub: light mesh sunk into the lawn (as the streamer does)
        dcam = math.hypot(x - eye[0], z - eye[1])   # same LOD bands the streamer uses: near < 70 m, mid < 220 m, far beyond
        if kind == 4: pass
        elif dcam > 220: nm = {'tree_red': 'tree_far_red', 'tree_gold': 'tree_far_gold'}.get(nm, 'tree_far_green')
        elif dcam > 70: nm = {'tree_red': 'tree_mid_red', 'tree_gold': 'tree_mid_gold'}.get(nm, 'tree_mid_green')
        o = bpy.data.objects.new(f't{i}', tree_mesh(nm)); o.location = (x, z, y); o.rotation_euler = (0, 0, (i * 2.399) % 6.283); o.scale = (sc_, sc_, sc_)
        sc.collection.objects.link(o)
    # light: golden-hour sun from the south-west, Nishita sky for the cool fill
    sun = bpy.data.lights.new('sun', 'SUN'); sun.energy = float(os.environ.get('BW_SUN', 2.4)); sun.color = (1.0, 0.84, 0.64); sun.angle = math.radians(1.2)
    so = bpy.data.objects.new('sun', sun); sc.collection.objects.link(so); elev = math.radians(26); az = math.radians(235)   # sun bearing (from north, clockwise)
    d = (-math.sin(az) * math.cos(elev), -math.cos(az) * math.cos(elev), -math.sin(elev))   # light travel direction

    so.rotation_euler = Vector(d).to_track_quat('-Z', 'Y').to_euler()
    w = bpy.data.worlds.new('w'); sc.world = w; w.use_nodes = True; wn = w.node_tree; sky = wn.nodes.new('ShaderNodeTexSky')
    try: sky.sky_type = 'NISHITA'; sky.sun_elevation = elev; sky.sun_rotation = math.radians(235 - 180); sky.sun_disc = False; sky.air_density = 1.4; sky.dust_density = 2.0
    except Exception: pass
    bg = wn.nodes['Background']; bg.inputs['Strength'].default_value = 0.25; wn.links.new(sky.outputs['Color'], bg.inputs['Color'])
    # what the camera sees of the sky: the BluWorld gradient (blue overhead to peach-pink at the horizon), not the physical sky
    lp = wn.nodes.new('ShaderNodeLightPath'); mix = wn.nodes.new('ShaderNodeMixShader'); bg2 = wn.nodes.new('ShaderNodeBackground')
    tc = wn.nodes.new('ShaderNodeTexCoord'); sep = wn.nodes.new('ShaderNodeSeparateXYZ'); ramp = wn.nodes.new('ShaderNodeValToRGB')
    wn.links.new(tc.outputs['Generated'], sep.inputs[0]); wn.links.new(sep.outputs['Z'], ramp.inputs['Fac'])
    ramp.color_ramp.elements[0].position = 0.5; ramp.color_ramp.elements[0].color = (0.69, 0.48, 0.52, 1)
    ramp.color_ramp.elements[1].position = 0.64; ramp.color_ramp.elements[1].color = (0.10, 0.23, 0.58, 1)
    wn.links.new(ramp.outputs['Color'], bg2.inputs['Color']); bg2.inputs['Strength'].default_value = 1.0
    outn = wn.nodes['World Output']; wn.links.new(lp.outputs['Is Camera Ray'], mix.inputs['Fac']); wn.links.new(bg.outputs[0], mix.inputs[1]); wn.links.new(bg2.outputs[0], mix.inputs[2]); wn.links.new(mix.outputs[0], outn.inputs['Surface'])
    # mist for aerial depth
    sc.render.engine = 'CYCLES'; sc.cycles.device = 'CPU'; sc.cycles.samples = int(os.environ.get('BW_SAMPLES', 32)); sc.cycles.use_denoising = True
    sc.cycles.max_bounces = 3; sc.render.resolution_x = W; sc.render.resolution_y = H; sc.render.film_transparent = False
    sc.view_settings.view_transform = 'AgX'; sc.view_settings.look = 'AgX - Medium High Contrast'; sc.view_settings.exposure = float(os.environ.get('BW_EXPOSURE', -0.2))
    sc.render.filepath = out; bpy.ops.render.render(write_still=True); print(out, len(T), 'tris', len(TR), 'trees')

if __name__ == '__main__':
    main()
