"""Builds the EVA wrist unit in Blender (bpy module), renders previews, exports.

Axes: +X toward the hand, +Z out of the screen, +Y away from the wearer.
Units are metres, sized for a kerbal forearm of about 4 cm radius.
Usage: python3 build_wrist.py <screen_png> <out_dir> [samples]
"""
import sys, math, os
import bpy
from mathutils import Vector

screen_png, out_dir = sys.argv[1], sys.argv[2]
samples = int(sys.argv[3]) if len(sys.argv) > 3 else 96

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
device = bpy.data.collections.new("WristUnit")
props = bpy.data.collections.new("PreviewOnly")
scene.collection.children.link(device)
scene.collection.children.link(props)


def mat(name, color, rough=0.5, metal=0.0, emit=None, emit_strength=1.0):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Base Color"].default_value = (*color, 1)
    b.inputs["Roughness"].default_value = rough
    b.inputs["Metallic"].default_value = metal
    if emit:
        b.inputs["Emission Color"].default_value = (*emit, 1)
        b.inputs["Emission Strength"].default_value = emit_strength
    return m


M_SHELL = mat("Shell_White", (0.82, 0.82, 0.78), 0.55)
M_ORANGE = mat("Trim_Orange", (0.95, 0.33, 0.04), 0.5)
M_DARK = mat("Bezel_Dark", (0.035, 0.04, 0.05), 0.35)
M_RUBBER = mat("Rubber", (0.06, 0.06, 0.065), 0.85)
M_METAL = mat("Metal", (0.55, 0.57, 0.6), 0.3, 1.0)
M_LED_G = mat("LED_Green", (0.1, 0.8, 0.2), 0.3, 0, (0.2, 1.0, 0.3), 6)
M_LED_A = mat("LED_Amber", (0.9, 0.5, 0.05), 0.3, 0, (1.0, 0.55, 0.05), 6)
M_SUIT = mat("Preview_Suit", (0.9, 0.9, 0.88), 0.8)
M_GLOVE = mat("Preview_Glove", (0.25, 0.26, 0.28), 0.8)

M_SCREEN = bpy.data.materials.new("Screen")
M_SCREEN.use_nodes = True
nt = M_SCREEN.node_tree
bsdf = nt.nodes["Principled BSDF"]
tex = nt.nodes.new("ShaderNodeTexImage")
tex.image = bpy.data.images.load(os.path.abspath(screen_png))
nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
nt.links.new(tex.outputs["Color"], bsdf.inputs["Emission Color"])
bsdf.inputs["Emission Strength"].default_value = 1.6
bsdf.inputs["Roughness"].default_value = 0.3


def place(obj, material, coll=device, name=None, smooth=False):
    for c in list(obj.users_collection):
        c.objects.unlink(obj)
    coll.objects.link(obj)
    obj.data.materials.append(material)
    if name:
        obj.name = name
        obj.data.name = name
    if smooth:
        for p in obj.data.polygons:
            p.use_smooth = True
    return obj


def apply_mods(obj):
    bpy.context.view_layer.objects.active = obj
    for m in list(obj.modifiers):
        bpy.ops.object.modifier_apply(modifier=m.name)


def box(name, size, loc, material, bevel=0.0, segs=3, rot=(0, 0, 0), coll=device):
    bpy.ops.mesh.primitive_cube_add(size=1, location=loc, rotation=rot)
    o = bpy.context.object
    o.scale = size
    bpy.ops.object.transform_apply(scale=True)
    place(o, material, coll, name)
    if bevel:
        b = o.modifiers.new("b", "BEVEL")
        b.width, b.segments = bevel, segs
        apply_mods(o)
        for p in o.data.polygons:
            p.use_smooth = True
        if hasattr(o.data, "use_auto_smooth"):
            o.data.use_auto_smooth = True
    return o


def cyl(name, r, depth, loc, material, axis="Z", verts=32, coll=device, bevel=0.0):
    rot = {"Z": (0, 0, 0), "X": (0, math.pi / 2, 0), "Y": (math.pi / 2, 0, 0)}[axis]
    bpy.ops.mesh.primitive_cylinder_add(radius=r, depth=depth, vertices=verts, location=loc, rotation=rot)
    o = bpy.context.object
    place(o, material, coll, name)
    if bevel:
        b = o.modifiers.new("b", "BEVEL")
        b.width, b.segments, b.limit_method, b.angle_limit = bevel, 2, "ANGLE", math.radians(40)
        apply_mods(o)
    bpy.ops.object.shade_auto_smooth() if hasattr(bpy.ops.object, "shade_auto_smooth") else None
    return o


def tube(name, r_out, r_in, length, x, material, verts=48, coll=device):
    """Thick-walled ring around the arm (axis X)."""
    bpy.ops.mesh.primitive_cylinder_add(radius=r_out, depth=length, vertices=verts, end_fill_type="NOTHING",
                                        location=(x, 0, 0), rotation=(0, math.pi / 2, 0))
    o = bpy.context.object
    place(o, material, coll, name)
    s = o.modifiers.new("s", "SOLIDIFY")
    s.thickness, s.offset = r_out - r_in, -1
    b = o.modifiers.new("b", "BEVEL")
    b.width, b.segments, b.limit_method, b.angle_limit = 0.0012, 2, "ANGLE", math.radians(40)
    apply_mods(o)
    bpy.ops.object.shade_auto_smooth() if hasattr(bpy.ops.object, "shade_auto_smooth") else None
    return o


ARM_R = 0.040
TOP = ARM_R + 0.004          # underside of the slab

# ---- cuff that wraps the forearm
tube("Cuff", ARM_R + 0.0065, ARM_R + 0.0005, 0.096, 0.0, M_SHELL)
tube("Cuff_Band_Hand", ARM_R + 0.0085, ARM_R + 0.0005, 0.010, 0.047, M_ORANGE)
tube("Cuff_Band_Elbow", ARM_R + 0.0085, ARM_R + 0.0005, 0.010, -0.047, M_ORANGE)
tube("Cuff_Seal_Hand", ARM_R + 0.0045, ARM_R - 0.0005, 0.008, 0.055, M_RUBBER)
tube("Cuff_Seal_Elbow", ARM_R + 0.0045, ARM_R - 0.0005, 0.008, -0.055, M_RUBBER)
# latch on the underside
box("Latch", (0.034, 0.022, 0.006), (0, 0, -(ARM_R + 0.008)), M_METAL, 0.0015)
box("Latch_Lever", (0.018, 0.012, 0.004), (0.004, 0, -(ARM_R + 0.012)), M_ORANGE, 0.001)

# ---- main slab with the screen
SLAB = (0.112, 0.078, 0.020)
slab_z = TOP + SLAB[2] / 2 - 0.004
box("Body", SLAB, (0, 0, slab_z), M_SHELL, 0.005, 4)
top_z = slab_z + SLAB[2] / 2
# skirt blending the slab into the cuff
box("Body_Skirt", (0.100, 0.060, 0.016), (0, 0, TOP - 0.004), M_SHELL, 0.004, 3)
# bumper rails on the long edges
for sy, n in ((1, "Far"), (-1, "Near")):
    box(f"Bumper_{n}", (0.090, 0.006, 0.014), (0, sy * 0.0395, slab_z), M_ORANGE, 0.0025)
# bezel + screen (screen is a separate flat quad named "Screen": 80 x 50 mm)
SCR = (0.080, 0.050)
scr_x = -0.008
box("Bezel", (SCR[0] + 0.010, SCR[1] + 0.010, 0.003), (scr_x, 0.003, top_z + 0.0008), M_DARK, 0.0012)
bpy.ops.mesh.primitive_plane_add(size=1, location=(scr_x, 0.003, top_z + 0.0025))
scr = bpy.context.object
scr.scale = (SCR[0], SCR[1], 1)
bpy.ops.object.transform_apply(scale=True)
place(scr, M_SCREEN, device, "Screen")

# ---- control strip on the hand side of the screen
strip_x = 0.0445
box("Strip", (0.014, 0.060, 0.003), (strip_x, 0.003, top_z + 0.0008), M_DARK, 0.0012)
cyl("Button_Home", 0.0048, 0.004, (strip_x, -0.014, top_z + 0.003), M_ORANGE, bevel=0.0008)
cyl("Button_Lamp", 0.0048, 0.004, (strip_x, 0.003, top_z + 0.003), M_SHELL, bevel=0.0008)
cyl("LED_Status", 0.0022, 0.003, (strip_x, 0.017, top_z + 0.0028), M_LED_G, verts=16)
cyl("LED_Warn", 0.0022, 0.003, (strip_x, 0.025, top_z + 0.0028), M_LED_A, verts=16)

# ---- corner bolts
for sx in (-1, 1):
    for sy in (-1, 1):
        cyl(f"Bolt_{'E' if sx < 0 else 'H'}{'N' if sy < 0 else 'F'}", 0.0024, 0.002,
            (sx * 0.0505, sy * 0.0335, top_z + 0.0006), M_METAL, verts=6)

# ---- stubby antenna on the far elbow corner
cyl("Antenna_Base", 0.005, 0.008, (-0.046, 0.043, slab_z + 0.002), M_DARK, bevel=0.001)
cyl("Antenna", 0.0022, 0.030, (-0.046, 0.043, slab_z + 0.020), M_RUBBER, verts=16)
bpy.ops.mesh.primitive_uv_sphere_add(radius=0.0034, location=(-0.046, 0.043, slab_z + 0.036), segments=16, ring_count=8)
place(bpy.context.object, M_ORANGE, device, "Antenna_Tip", smooth=True)

# ---- suit umbilical: socket on the elbow end, short hose toward the pack
cyl("Hose_Socket", 0.0075, 0.010, (-0.059, -0.018, slab_z - 0.002), M_METAL, axis="X", bevel=0.001)
curve = bpy.data.curves.new("HoseCurve", "CURVE")
curve.dimensions = "3D"
sp = curve.splines.new("BEZIER")
pts = [(-0.063, -0.018, slab_z - 0.002), (-0.095, -0.022, slab_z - 0.006), (-0.125, -0.034, slab_z - 0.022)]
sp.bezier_points.add(len(pts) - 1)
for bp, p in zip(sp.bezier_points, pts):
    bp.co = p
    bp.handle_left_type = bp.handle_right_type = "AUTO"
curve.bevel_depth, curve.bevel_resolution, curve.use_fill_caps = 0.0045, 6, True
hose = bpy.data.objects.new("Hose", curve)
device.objects.link(hose)
bpy.context.view_layer.objects.active = hose
bpy.ops.object.select_all(action="DESELECT")
hose.select_set(True)
bpy.ops.object.convert(target="MESH")
hose = bpy.context.object
hose.data.materials.append(M_RUBBER)
for p in hose.data.polygons:
    p.use_smooth = True

# ---- side grip buttons on the near edge (thumb side)
for i, x in enumerate((-0.022, 0.0, 0.022)):
    box(f"Side_Key_{i+1}", (0.014, 0.004, 0.007), (x, -0.0435, slab_z), M_DARK, 0.0012)

# ---- preview-only arm and glove
cyl("Preview_Arm", ARM_R, 0.34, (-0.03, 0, 0), M_SUIT, axis="X", verts=48, coll=props)
bpy.ops.mesh.primitive_uv_sphere_add(radius=0.05, location=(0.17, 0, 0), segments=32, ring_count=16)
g = place(bpy.context.object, M_GLOVE, props, "Preview_Glove", smooth=True)
g.scale = (1.15, 1.0, 0.75)
tube("Preview_Wrist_Ring", ARM_R + 0.005, ARM_R - 0.001, 0.014, 0.125, M_METAL, coll=props)

# ---- export (device only)
bpy.ops.object.select_all(action="DESELECT")
for o in device.objects:
    o.select_set(True)
tris = 0
for o in device.objects:
    o.data.calc_loop_triangles()
    tris += len(o.data.loop_triangles)
print("DEVICE_TRIS", tris, "OBJECTS", len(device.objects))
os.makedirs(out_dir, exist_ok=True)
bpy.ops.export_scene.gltf(filepath=os.path.join(out_dir, "eva_wrist_unit.glb"), use_selection=True, export_yup=True)
bpy.ops.wm.obj_export(filepath=os.path.join(out_dir, "eva_wrist_unit.obj"), export_selected_objects=True,
                      export_materials=True, export_triangulated_mesh=True, forward_axis='Y', up_axis='Z', export_uv=False)

# ---- studio and renders
world = bpy.data.worlds.new("W")
scene.world = world
world.use_nodes = True
world.node_tree.nodes["Background"].inputs[0].default_value = (0.05, 0.06, 0.08, 1)
world.node_tree.nodes["Background"].inputs[1].default_value = 1.0


def light(name, kind, loc, energy, size=0.3, rot=(0, 0, 0)):
    l = bpy.data.lights.new(name, kind)
    l.energy = energy
    if kind == "AREA":
        l.size = size
    o = bpy.data.objects.new(name, l)
    o.location, o.rotation_euler = loc, rot
    scene.collection.objects.link(o)
    return o


def aim(o, target):
    o.rotation_euler = (Vector(target) - o.location).to_track_quat("-Z", "Y").to_euler()


k = light("Key", "AREA", (0.15, -0.35, 0.45), 3.5, 0.4); aim(k, (0, 0, 0.04))
fl = light("Fill", "AREA", (-0.4, 0.3, 0.25), 1.2, 0.6); aim(fl, (0, 0, 0.04))
rm = light("Rim", "AREA", (0.3, 0.4, 0.1), 2, 0.3); aim(rm, (0, 0, 0.04))

cam_d = bpy.data.cameras.new("Cam")
cam = bpy.data.objects.new("Cam", cam_d)
scene.collection.objects.link(cam)
scene.camera = cam
cam_d.lens = 70
cam_d.clip_start = 0.01

scene.render.engine = "CYCLES"
scene.cycles.samples = samples
scene.cycles.use_denoising = True
scene.render.resolution_x, scene.render.resolution_y = 1600, 1000
scene.render.image_settings.file_format = "PNG"
scene.view_settings.view_transform = "Standard"
scene.render.film_transparent = False

shots = {
    "preview_hero": ((0.26, -0.42, 0.34), (0.01, 0.0, 0.02), 50, True),
    "preview_wearer_view": ((0.0, -0.16, 0.50), (0.0, 0.0, 0.05), 70, True),
    "preview_elbow_side": ((-0.36, -0.30, 0.20), (-0.01, 0.0, 0.03), 70, True),
    "preview_device_only": ((0.20, -0.26, 0.24), (0.0, 0.0, 0.02), 85, False),
}
only = sys.argv[4].split(",") if len(sys.argv) > 4 else list(shots)
for name in only:
    loc, tgt, lens, with_arm = shots[name]
    cam.location = loc
    cam_d.lens = lens
    aim(cam, tgt)
    for o in props.objects:
        o.hide_render = not with_arm
    scene.render.filepath = os.path.join(out_dir, name + ".png")
    bpy.ops.render.render(write_still=True)

bpy.ops.wm.save_as_mainfile(filepath=os.path.join(out_dir, "eva_wrist_unit.blend"))
