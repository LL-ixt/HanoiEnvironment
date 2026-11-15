"""SIGNAL S1 — city traffic light (Sketchfab "City Traffic Light" by ghhhpoka, CC-BY 4.0, see CREDIT) -> LODs + FBX.

Source glTF: C:/Users/Admin/Downloads/city_traffic_light/scene.gltf (copy kept in Blender/signal/). 55 loose meshes, ~12k tris,
23.5 units tall (pole + short bracket, one 3-lamp vehicle head, one 2-lamp pedestrian head).
Done here (not geometry edits except where noted):
  - scale 0.25 -> pole 5.9 m, lamps 25 cm; origin = ground at the pole axis; the vehicle head faces -Y in Blender = +Z in Unity (the FBX export maps Blender -Y to Unity +Z);
  - the source has green on top (red at the bottom); Vietnamese signals have RED ON TOP -> the red / green lamp discs swap places;
  - parts merged per LOD into ONE mesh with 7 material slots (SIG_Body, SIG_Grey, SIG_VR, SIG_VY, SIG_VG, SIG_PR, SIG_PG), so Unity
    lights a lamp by swapping that slot's material (on = emissive, off = dark);
  - LOD0/1/2 by Decimate (collapse) per part; small parts dropped at the far LODs.
Run (no GUI needed):
    blender -b --python Blender/scripts/build_signal.py -- --build      (-> Blender/HanoiSignal.blend, Export/Signals/FBX/SM_TrafficLight.fbx, signals.json)
    blender -b Blender/HanoiSignal.blend --python Blender/scripts/build_signal.py -- --preview   (-> Blender/previews/signal_s1_*.png)
"""
import json
import math
import os
import shutil
import sys

import bpy
from mathutils import Matrix, Vector

ROOT = r"D:\Project III\BuildingGenerate"
SCRIPTS = os.path.join(ROOT, "Blender", "scripts")
if SCRIPTS not in sys.path:
    sys.path.insert(0, SCRIPTS)
import hanoi_common

SRC = os.path.join(ROOT, "Blender", "signal", "scene.gltf")
BLEND = os.path.join(ROOT, "Blender", "HanoiSignal.blend")
EXPORT_DIR = os.path.join(ROOT, "Export", "Signals")
PREVIEW_DIR = os.path.join(ROOT, "Blender", "previews")
CREDIT = ('This work is based on "City Traffic Light" (https://sketchfab.com/3d-models/city-traffic-light-d64c2de815a5417d8a473a7d247af495) '
          'by ghhhpoka (https://sketchfab.com/ghhhpoka) licensed under CC-BY-4.0 (http://creativecommons.org/licenses/by/4.0/)')
SCALE = 0.25
NAME = 'SM_TrafficLight'
SLOTS = ['SIG_Body', 'SIG_Grey', 'SIG_VR', 'SIG_VY', 'SIG_VG', 'SIG_PR', 'SIG_PG']
LAMP_COLOURS = {'SIG_VR': (0.9, 0.04, 0.03), 'SIG_VY': (1.0, 0.62, 0.0), 'SIG_VG': (0.05, 0.9, 0.2),
                'SIG_PR': (0.9, 0.04, 0.03), 'SIG_PG': (0.05, 0.9, 0.2)}
BODY_COLOURS = {'SIG_Body': (0.03, 0.03, 0.035), 'SIG_Grey': (0.28, 0.28, 0.3)}
# glTF material (the node name 'Cube_Material.0NN_0') -> lamp slot; all others by colour
LAMP_OF = {'041': 'SIG_PR', '040': 'SIG_PG', '055': 'SIG_VR', '053': 'SIG_VY', '054': 'SIG_VG'}
# per LOD: (ratio for lamp discs, ratio for the other parts, parts under this many tris are dropped)
LODS = [(0.4, 0.55, 0), (0.1, 0.25, 30), (0.04, 0.08, 40)]


def tris(me):
    me.calc_loop_triangles()
    return len(me.loop_triangles)


def material(name):
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    mat.use_nodes = True
    bsdf = next(n for n in mat.node_tree.nodes if n.type == 'BSDF_PRINCIPLED')
    col = LAMP_COLOURS.get(name) or BODY_COLOURS[name]
    bsdf.inputs['Base Color'].default_value = col + (1,)
    bsdf.inputs['Roughness'].default_value = 0.4 if name in LAMP_COLOURS else 0.8
    if name in LAMP_COLOURS:                    # preview only: the lamps glow
        bsdf.inputs['Emission Color'].default_value = col + (1,)
        bsdf.inputs['Emission Strength'].default_value = 3.0
    mat.diffuse_color = col + (1,)
    return mat


def import_source():
    """The loose source meshes in their final frame (scaled, facing -Y, red lamps on top) as (slot, world-space Mesh)."""
    bpy.ops.import_scene.gltf(filepath=SRC)
    parts = []
    for ob in list(bpy.data.objects):
        if ob.type != 'MESH':
            continue
        key = ob.name.split('Material.')[-1].split('_')[0]
        col = (0, 0, 0, 1)
        if ob.data.materials and ob.data.materials[0].node_tree:
            b = next((n for n in ob.data.materials[0].node_tree.nodes if n.type == 'BSDF_PRINCIPLED'), None)
            if b:
                col = b.inputs['Base Color'].default_value
        slot = LAMP_OF.get(key)
        if slot is None:
            slot = 'SIG_Grey' if max(col[:3]) > 0.2 else 'SIG_Body'
        me = ob.data.copy()
        me.transform(ob.matrix_world)
        parts.append([slot, me, ob.name])
    for ob in list(bpy.data.objects):
        bpy.data.objects.remove(ob, do_unlink=True)
    # red <-> green swap (before scaling, source units): vehicle head 3.04 apart, pedestrian head 1.51 apart
    for slot, me, _ in parts:
        dz = {'SIG_VR': 3.04, 'SIG_VG': -3.04, 'SIG_PR': 1.51, 'SIG_PG': -1.51}.get(slot, 0.0)
        if dz:
            me.transform(Matrix.Translation((0, 0, dz)))
    # scale, face the vehicle head to -Y, stand on the ground
    zmin = min(v.co.z for _, me, _ in parts for v in me.vertices)
    fix = Matrix.Rotation(-math.pi / 2, 4, 'Z') @ Matrix.Scale(SCALE, 4) @ Matrix.Translation((0, 0, -zmin))
    for _, me, _ in parts:
        me.transform(fix)
    return parts


def lod_mesh(parts, lod):
    """One merged mesh with the 7 slots: every part decimated by the LOD's ratio."""
    lamp_r, other_r, drop = LODS[lod]
    mats = [material(s) for s in SLOTS]
    bm_parts = []
    # slot order: the FBX lists materials by first use, so the parts are merged in slot order (Unity reads the slots by index)
    for slot, me, _ in sorted(parts, key=lambda p: SLOTS.index(p[0])):
        n = tris(me)
        is_lamp = slot in LAMP_COLOURS
        if n < drop and not is_lamp:
            continue
        ratio = lamp_r if is_lamp else other_r
        ob = bpy.data.objects.new('tmp', me)
        bpy.context.scene.collection.objects.link(ob)
        if ratio < 1.0 and n > 24:
            md = ob.modifiers.new('dec', 'DECIMATE')
            md.decimate_type = 'COLLAPSE'
            md.ratio = max(ratio, 12.0 / n)
        bpy.context.view_layer.update()
        ev = ob.evaluated_get(bpy.context.evaluated_depsgraph_get())
        out = bpy.data.meshes.new_from_object(ev)
        bpy.data.objects.remove(ob, do_unlink=True)
        for p in out.polygons:
            p.material_index = SLOTS.index(slot)
        bm_parts.append(out)
    # merge
    import bmesh
    bm = bmesh.new()
    for out in bm_parts:
        bm.from_mesh(out)
        bpy.data.meshes.remove(out)
    me = bpy.data.meshes.new(f'{NAME}_LOD{lod}')
    bm.to_mesh(me)
    bm.free()
    for m in mats:
        me.materials.append(m)
    me.shade_smooth()
    me.set_sharp_from_angle(angle=math.radians(40))
    return me


def build():
    bpy.ops.wm.read_factory_settings(use_empty=True)
    os.makedirs(os.path.dirname(SRC), exist_ok=True)
    if not os.path.exists(SRC):
        dl = r"C:\Users\Admin\Downloads\city_traffic_light"
        for f in ('scene.gltf', 'scene.bin', 'license.txt'):
            shutil.copy2(os.path.join(dl, f), os.path.join(os.path.dirname(SRC), f))
    parts = import_source()
    col = hanoi_common.collection('SIGNAL')
    root = bpy.data.objects.new(NAME, None)
    col.objects.link(root)
    rep = {'name': NAME, 'credit': CREDIT, 'tris': {}, 'slots': SLOTS}
    for lod in range(len(LODS)):
        me = lod_mesh(parts, lod)
        ob = bpy.data.objects.new(me.name, me)
        col.objects.link(ob)
        ob.parent = root
        ob.location = (0, lod * 2.0, 0)             # side by side in the .blend only
        rep['tris'][f'LOD{lod}'] = tris(me)
        if lod == 0:
            lo = [min(v.co[k] for v in me.vertices) for k in range(3)]
            hi = [max(v.co[k] for v in me.vertices) for k in range(3)]
    bpy.context.view_layer.update()
    os.makedirs(os.path.join(EXPORT_DIR, 'FBX'), exist_ok=True)
    hanoi_common.export_fbx(os.path.join(EXPORT_DIR, 'FBX', f'{NAME}.fbx'), [root], zero_roots=True)
    rep['size'] = [round(hi[0] - lo[0], 3), round(hi[2] - lo[2], 3), round(hi[1] - lo[1], 3)]
    rep['units'] = ('metres, Unity axes; origin = ground at the pole axis; the vehicle head faces +Z (Blender -Y), '
                    'the pedestrian head faces the side (towards the crossing); red lamps on top')
    with open(os.path.join(EXPORT_DIR, 'signals.json'), 'w', encoding='utf-8') as f:
        json.dump({'signals': [rep]}, f, indent=1)
    with open(os.path.join(EXPORT_DIR, 'CREDIT.txt'), 'w', encoding='utf-8') as f:
        f.write(CREDIT + '\n')
    return rep


# ---------------------------------------------------------------- preview
def render_preview():
    sc = bpy.context.scene
    for ob in list(bpy.data.objects):
        if ob.type in ('CAMERA', 'LIGHT'):
            bpy.data.objects.remove(ob, do_unlink=True)
    try:
        sc.render.engine = 'BLENDER_EEVEE'
    except TypeError:
        sc.render.engine = 'BLENDER_EEVEE_NEXT'
    sc.view_settings.view_transform = 'Standard'
    sc.world = sc.world or bpy.data.worlds.new('W')
    sc.world.use_nodes = True
    sc.world.node_tree.nodes['Background'].inputs['Color'].default_value = (0.5, 0.6, 0.75, 1)
    sun = bpy.data.objects.new('Sun', bpy.data.lights.new('Sun', 'SUN'))
    sc.collection.objects.link(sun)
    sun.rotation_euler = (math.radians(50), 0, math.radians(35))
    sun.data.energy = 3.0
    os.makedirs(PREVIEW_DIR, exist_ok=True)

    def shot(path, loc, target, lens, res):
        cam = bpy.data.objects.new('Cam', bpy.data.cameras.new('Cam'))
        sc.collection.objects.link(cam)
        cam.location = loc
        cam.data.lens = lens
        cam.rotation_euler = (Vector(target) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler()
        sc.camera = cam
        sc.render.resolution_x, sc.render.resolution_y = res
        sc.render.filepath = path
        bpy.ops.render.render(write_still=True)
        print('[preview]', os.path.basename(path))
    shot(os.path.join(PREVIEW_DIR, 'signal_s1_lods.png'), (7, -16, 3.2), (0, 2.0, 3.0), 38, (1800, 900))
    shot(os.path.join(PREVIEW_DIR, 'signal_s1_head.png'), (-1.6, -4.2, 5.0), (0.2, -0.2, 4.9), 45, (1000, 1000))


if __name__ == "__main__":
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if "--preview" in argv:
        render_preview()
    else:
        print('[signal]', json.dumps(build()))
        hanoi_common.save_kit(BLEND)
