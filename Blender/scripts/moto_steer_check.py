"""CHAOS B1 — steering lock of the SH: how far the front assembly (SH_Steer + SH_WheelF) turns about the raked
steering axis before it runs into the fixed body (SH_Body). Read-only on Blender/HanoiMoto.blend (nothing saved).

    blender -b Blender/HanoiMoto.blend --python Blender/scripts/moto_steer_check.py [-- --render]

For every angle (2 deg steps) each vertex of the turned assembly is measured against the nearest body face: how deep it
sits behind it (along the face normal), minus what is already there when straight. Body faces within NECK_R of the axis
(the neck the fork turns in) are ignored. lock = the last angle (both sides) with every depth <= DEPTH_OK, minus
STEER_MARGIN, at most STEER_CAP. Result -> Blender/moto/steer_lock.json
(read by build_moto.py --export into vehicles.json rig.steer_lock; --write also patches the current vehicles.json
without re-exporting); --render adds previews/moto_steer_lock.png.
"""
import json
import math
import os
import sys

import bpy
from mathutils import Matrix, Vector
from mathutils.bvhtree import BVHTree

ROOT = r"D:\Project III\BuildingGenerate"
OUT_JSON = os.path.join(ROOT, "Blender", "moto", "steer_lock.json")
PREVIEW = os.path.join(ROOT, "Blender", "previews", "moto_steer_lock.png")
STEER_MAX = 50          # deg: angles tested 0..STEER_MAX each side
STEER_MARGIN = 2.0      # deg kept free before the first contact
STEER_CAP = 35.0        # deg: never more, even if nothing collides (real scooters lock at ~40)
LIMITING = ('SH_Steer',)  # parts that set the lock; the front tyre grazes the dark lower leg shield (hidden), reported only
DEPTH_OK = 0.015        # m: a part may sink this far into the body (hidden by the outer surface) before it counts
DEPTH_LOOK = 0.08       # m: only body faces this close are looked at for the depth
NECK_R = 0.12           # m: body faces this close to the steering axis are the neck the fork turns in, not a stop


def world_tris(ob):
    dg = bpy.context.evaluated_depsgraph_get()
    ev = ob.evaluated_get(dg)
    me = ev.to_mesh()
    M = ob.matrix_world
    verts = [M @ v.co for v in me.vertices]
    me.calc_loop_triangles()
    tris = [tuple(t.vertices) for t in me.loop_triangles]
    ev.to_mesh_clear()
    return verts, tris


def steer_frame():
    st = bpy.data.objects['SH_Steer']
    pivot = st.matrix_world.translation.copy()
    axis = Vector(st['steer_axis']).normalized()
    return pivot, axis


def turned(verts, pivot, axis, deg):
    R = Matrix.Rotation(math.radians(deg), 3, axis)
    return [pivot + R @ (v - pivot) for v in verts]


def assembly():
    """Vertices / triangles of SH_Steer + SH_WheelF in world space, with the object each triangle came from."""
    verts, tris, owner = [], [], []
    for name in ('SH_Steer', 'SH_WheelF'):
        v, t = world_tris(bpy.data.objects[name])
        base = len(verts)
        verts += v
        tris += [(a + base, b + base, c + base) for a, b, c in t]
        owner += [name] * len(t)
    return verts, tris, owner


def depth_into(tree, verts):
    """Deepest a vertex sits behind the nearest body face (along that face's normal), m; 0 = all outside."""
    worst = 0.0
    for v in verts:
        hit = tree.find_nearest(v, DEPTH_LOOK)
        if hit[0] is None:
            continue
        p, n = hit[0], hit[1]
        d = -(v - p).dot(n)
        if d > worst:
            worst = d
    return worst


def check():
    body_v, body_t = world_tris(bpy.data.objects['SH_Body'])
    sv, st, owner = assembly()
    pivot, axis = steer_frame()

    def off_axis(c):
        d = c - pivot
        return (d - axis * d.dot(axis)).length
    body_t = [t for t in body_t if off_axis(sum((body_v[k] for k in t), Vector()) / 3) > NECK_R]
    body = BVHTree.FromPolygons(body_v, body_t)
    parts = {name: [i for i in range(len(sv)) if any(i in t for t, o in zip(st, owner) if o == name)]
             for name in ('SH_Steer', 'SH_WheelF')}
    rest = {k: depth_into(body, [sv[i] for i in idx]) for k, idx in parts.items()}
    table, lims = {}, []
    for sign in (1, -1):
        last_ok = STEER_CAP
        for a in range(2, STEER_MAX + 1, 2):
            tv = turned(sv, pivot, axis, sign * a)
            row = {k: round(depth_into(body, [tv[i] for i in idx]) - rest[k], 4) for k, idx in parts.items()}
            table[sign * a] = row
            if last_ok == STEER_CAP and max(row[k] for k in LIMITING) > DEPTH_OK:
                last_ok = a - 2
        lims.append(last_ok)
    lock = round(min(min(lims) - (STEER_MARGIN if min(lims) < STEER_CAP else 0), STEER_CAP), 1)
    report = dict(steer_lock_deg=lock, depth_ok=DEPTH_OK, limiting=LIMITING, rest_depth={k: round(v, 4) for k, v in rest.items()},
                  neck_r=NECK_R, depth_by_angle=table, margin=STEER_MARGIN, cap=STEER_CAP,
                  pivot=tuple(round(x, 4) for x in pivot), axis=tuple(round(x, 4) for x in axis),
                  note="positive angle = right-hand rotation about the axis in Blender coords; depth = m behind "
                       "the nearest body face, minus the depth already there when straight")
    os.makedirs(os.path.dirname(OUT_JSON), exist_ok=True)
    with open(OUT_JSON, 'w', encoding='utf-8') as f:
        json.dump(report, f, indent=1)
    print('[steer]', json.dumps(report))
    return report


# ---------------------------------------------------------------- preview (does not save the file)
def render(lock):
    scn = bpy.context.scene
    try:
        scn.render.engine = 'BLENDER_EEVEE_NEXT'
    except TypeError:
        try:
            scn.render.engine = 'BLENDER_EEVEE'
        except TypeError:
            pass
    scn.render.film_transparent = False
    if scn.world is None:
        scn.world = bpy.data.worlds.new('W')
    scn.world.color = (0.8, 0.8, 0.8)
    for o in scn.objects:
        o.hide_render = o.name not in ('SH_Body', 'SH_Steer', 'SH_WheelF', 'SH_WheelR')
    sun = bpy.data.objects.new('SteerSun', bpy.data.lights.new('SteerSun', 'SUN'))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(40), 0, math.radians(30))
    scn.collection.objects.link(sun)
    cam = bpy.data.objects.new('SteerCam', bpy.data.cameras.new('SteerCam'))
    scn.collection.objects.link(cam)
    scn.camera = cam
    pivot, axis = steer_frame()
    st, wf = bpy.data.objects['SH_Steer'], bpy.data.objects['SH_WheelF']
    m_st, m_wf = st.matrix_world.copy(), wf.matrix_world.copy()
    views = {
        'top': ((0, -0.15, 3.2), (0, -0.15, 0), 'ORTHO', 1.9),
        '34': ((-1.55, -2.2, 1.35), (0, -0.25, 0.55), 'PERSP', 0),   # front-right 3/4 like the reference photo
    }
    scn.render.resolution_x, scn.render.resolution_y = 600, 600
    tiles = []
    tmp = os.path.join(os.path.dirname(PREVIEW), '_steer_tiles')
    os.makedirs(tmp, exist_ok=True)
    for vname, (loc, tgt, kind, scale) in views.items():
        cam.location = loc
        d = Vector(tgt) - Vector(loc)
        cam.rotation_euler = d.to_track_quat('-Z', 'Y').to_euler()
        cam.data.type = kind
        if kind == 'ORTHO':
            cam.data.ortho_scale = scale
        else:
            cam.data.lens = 50
        for a in (-lock, 0.0, lock):
            T = Matrix.Translation(pivot) @ Matrix.Rotation(math.radians(a), 4, axis) @ Matrix.Translation(-pivot)
            st.matrix_world = T @ m_st
            wf.matrix_world = T @ m_wf
            p = os.path.join(tmp, f'{vname}_{a:+.0f}.png')
            scn.render.filepath = p
            bpy.ops.render.render(write_still=True)
            tiles.append(p)
    st.matrix_world, wf.matrix_world = m_st, m_wf
    # compose 3 x 2 sheet
    imgs = [bpy.data.images.load(p) for p in tiles]
    w, h = imgs[0].size
    import numpy as np
    sheet = np.zeros((2 * h, 3 * w, 4), dtype=np.float32)
    for k, im in enumerate(imgs):
        px = np.array(im.pixels[:], dtype=np.float32).reshape(h, w, 4)
        r, c = k // 3, k % 3
        sheet[(1 - r) * h:(2 - r) * h, c * w:(c + 1) * w] = px
    out = bpy.data.images.new('steer_sheet', 3 * w, 2 * h, alpha=True)
    out.pixels = sheet.ravel()
    out.filepath_raw = PREVIEW
    out.file_format = 'PNG'
    out.save()
    print('[steer] preview', PREVIEW)


if __name__ == "__main__":
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    rep = check()
    if "--write" in argv:
        vj = os.path.join(ROOT, "Export", "Vehicles", "vehicles.json")
        data = json.load(open(vj, encoding='utf-8'))
        for v in data['vehicles']:
            if v['name'] == 'SM_Moto_SH':
                v['rig']['steer_lock'] = rep['steer_lock_deg']
        with open(vj, 'w', encoding='utf-8') as f:
            json.dump(data, f, indent=1)
        print('[steer] vehicles.json rig.steer_lock =', rep['steer_lock_deg'])
    if "--render" in argv:                   # -- --render [--angle 30]: preview at that angle instead of the lock
        ang = float(argv[argv.index("--angle") + 1]) if "--angle" in argv else rep['steer_lock_deg']
        render(ang)
