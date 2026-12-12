"""Preview render of the kit (Cycles, CPU). NOT a Unity capture.  python3 blender/render_kit.py <house-kit.blend> <png>"""
import sys, math, bpy
from mathutils import Vector
bpy.ops.wm.open_mainfile(filepath=sys.argv[1])
sc = bpy.context.scene
for m in bpy.data.materials:
    m.use_nodes = True; nt = m.node_tree; bsdf = nt.nodes.get('Principled BSDF')
    ca = nt.nodes.new('ShaderNodeVertexColor'); ca.layer_name = 'col'; nt.links.new(ca.outputs['Color'], bsdf.inputs['Base Color'])
    bsdf.inputs['Roughness'].default_value = 0.15 if m.name.startswith('glass') else 0.8
# backdrop wall behind each window/door piece
bpy.ops.mesh.primitive_plane_add(size=200, location=(10, 0, -0.3))
gnd = bpy.context.object; gm = bpy.data.materials.new('ground'); gm.diffuse_color = (0.35, 0.45, 0.25, 1); gm.use_nodes = True
gm.node_tree.nodes['Principled BSDF'].inputs['Base Color'].default_value = (0.18, 0.3, 0.1, 1); gnd.data.materials.append(gm)
for ob in list(bpy.data.objects):
    if ob.type == 'MESH' and ob.name.startswith(('win', 'door')):
        bpy.ops.mesh.primitive_plane_add(size=1, location=(ob.location.x, ob.location.y - 0.002, ob.location.z + 1.0), rotation=(math.radians(90), 0, 0))
        w = bpy.context.object; w.scale = (2.6, 3.0, 1); wm = bpy.data.materials.new('wallp'); wm.use_nodes = True
        wm.node_tree.nodes['Principled BSDF'].inputs['Base Color'].default_value = (0.62, 0.55, 0.42, 1); w.data.materials.append(wm)
sun = bpy.data.lights.new('sun', 'SUN'); sun.energy = 4.5; sun.color = (1.0, 0.82, 0.62); sun.angle = math.radians(2)
so = bpy.data.objects.new('sun', sun); sc.collection.objects.link(so); so.rotation_euler = (math.radians(65), 0, math.radians(-30))
w = bpy.data.worlds.new('w'); sc.world = w; w.use_nodes = True; w.node_tree.nodes['Background'].inputs['Color'].default_value = (0.38, 0.52, 0.85, 1); w.node_tree.nodes['Background'].inputs['Strength'].default_value = 0.9
cam = bpy.data.cameras.new('cam'); co = bpy.data.objects.new('cam', cam); sc.collection.objects.link(co); sc.camera = co
co.location = (15, 40, 14); d = Vector((15, 8, 3)) - co.location; co.rotation_euler = d.to_track_quat('-Z', 'Y').to_euler(); cam.lens = 30
sc.render.engine = 'CYCLES'; sc.cycles.samples = 48; sc.cycles.device = 'CPU'; sc.render.resolution_x = 1600; sc.render.resolution_y = 900
sc.view_settings.view_transform = 'AgX'; sc.render.filepath = sys.argv[2]; bpy.ops.render.render(write_still=True)
