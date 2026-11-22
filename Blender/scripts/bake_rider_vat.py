"""CHAOS B2 — vertex animation texture (VAT) of the rider following the handlebar.

    blender -b Blender/HanoiRider.blend --python Blender/scripts/bake_rider_vat.py -- --bake [--preview] [--dry]

The rider SM_Rider_M (RIDER_EXPORT LOD0 / LOD1, built by build_rider.py --r3 from the frozen pose) is one static mesh.
To keep the hands on the grips when the bike steers (MotoRig.Drive, steering lock vehicles.json rig.steer_lock), the rig
of HanoiRider.blend (RIDER_RIG, base pose = rider_pose.json) is posed for FRAMES steering angles from -lock to +lock:
  - the grips turn about the raked steering axis (vehicles.json rig.steer_axis through rig.steer_pivot), the wrists
    and hands go with them (two-bone IK of the arms, elbow pole = base elbow moved half the wrist's way);
  - the upper body turns a little into the turn (spine_03, TWIST share), the head looks into it (HEAD share).
CHAOS foot down: the FRAMES steering frames are baked SETS times, set s = foot weight s / (SETS - 1). Weight 1 = the
bike leaned FOOT_LEAN deg to the left, the left foot on the ground beside the floorboard (solve_foot: leg two-bone IK,
toe down as far as needed for the knee to stay a little bent, lowest shoe point on the leaned ground), the pelvis
slid towards it, the torso upright, the right foot still on the floorboard, the hands still on the grips; weight 0.5
= the foot on its way (out of the floorboard and lifted). Set 0 is exactly the old steering bake.
The reduced LOD meshes cannot be frozen again per frame (decimate / convex hulls), so every LOD vertex is bound once to
the nearest triangle of the rigged source surface (body + clothes + shoes) in the base pose: its coordinates in that
triangle's frame are replayed on the posed triangle. Helmet vertices follow the head bone rigidly.

Output (Unity axes, x = -x, y = z, z = -y of Blender; origin = the bike origin):
  Export/Vehicles/VAT/SM_Rider_M_vat.bin   little-endian: float32 base positions [n][3] (check), then float16
                                            [sets][frames][n][8] = position delta xyz, 0, rotation quaternion xyzw
  vehicles.json "SM_Rider_M".vat           frames, sets, lock, n, lod_offsets, file, layout, foot (lean, ...)
  SM_Rider_M.fbx re-exported with a 2nd UV "VatId" = (id % 1024, id // 1024) (exact even in half precision)
  Blender/rider/rider_vat.json             report (binding distances, wrist / grip errors per frame)
  Blender/previews/rider_vat_sheet.png     (--preview) bike + rider at -lock, -lock/2, 0, +lock/2, +lock
  Blender/previews/rider_vat_foot_sheet.png (--preview) foot 0 / 0.5 / 1 straight, foot 1 at -lock/2 and +lock, leaned
--dry: bake and check everything (and render the foot sheet with --preview) but write nothing.
Nothing is saved into HanoiRider.blend (the pose is put back; the VatId layer exists only in the exported FBX).
Re-run after every build_rider.py --r3 (a new FBX has no VatId: Unity then leaves the rider static).
"""
import json
import math
import os
import struct
import sys

import bpy
import numpy as np
from mathutils import Matrix, Quaternion, Vector
from mathutils.bvhtree import BVHTree

ROOT = r"D:\Project III\BuildingGenerate"
SCRIPTS = os.path.join(ROOT, "Blender", "scripts")
if SCRIPTS not in sys.path:
    sys.path.insert(0, SCRIPTS)
import hanoi_common  # noqa: E402

RIDER_DIR = os.path.join(ROOT, "Blender", "rider")
POSE_JSON = os.path.join(RIDER_DIR, "rider_pose.json")
EXPORT_DIR = os.path.join(ROOT, "Export", "Vehicles")
VAT_DIR = os.path.join(EXPORT_DIR, "VAT")
VAT_BIN = os.path.join(VAT_DIR, "SM_Rider_M_vat.bin")
PREVIEW = os.path.join(ROOT, "Blender", "previews", "rider_vat_sheet.png")
PREVIEW_FOOT = os.path.join(ROOT, "Blender", "previews", "rider_vat_foot_sheet.png")
MOTO_RIG_FBX = os.path.join(EXPORT_DIR, "FBX", "SM_Moto_SH_Rig.fbx")
NAME = "SM_Rider_M"
MOTO_ID = "SM_Moto_SH"

FRAMES = 15             # steering angles from -lock to +lock (odd: the middle one is straight = the static mesh)
TWIST = 0.25            # share of the steering angle the upper body (spine_03) turns
HEAD = 0.30             # share the head turns (looks into the turn)
ELBOW_FOLLOW = 0.5      # the elbow pole moves this share of the wrist's way
BIND_RANGE = 0.02       # m: source triangles this close to a LOD vertex are candidates
BIND_NORMAL = 0.01      # m of distance a fully opposite normal costs when choosing among them
GRIP_RADIUS = 0.05      # m: LOD vertices this close to a grip (vehicles.json HAND_L/R) are checked to follow it

# CHAOS foot down: slow / standing riders put the LEFT foot on the ground (MotoRig sends the foot weight 0..1).
# SETS rows of steering frames: set s = foot weight s / (SETS - 1); set 0 = feet on the floorboard (as before).
SETS = 3
FOOT_LEAN = 5.0         # deg the bike leans onto the foot at weight 1 (= MotoRig.footLean, vehicles.json vat.foot.lean)
FOOT_ANKLE = (0.30, -0.14)   # Blender x (out = left), y (forward = -y) of the left ankle on the ground (floorboard ankle
                             # x 0.12, y -0.14 = beside it; toe turned out + down = ahead of it. The SH seat is high:
                             # further forward the rider would stand on the tip of his toe)
FOOT_TOE_OUT = 12.0     # deg the toe turns outwards
FOOT_PITCHES = range(0, 65, 5)   # deg toe down tried (flat first; tiptoe when the flat foot is out of reach)
FOOT_REACH = 0.975      # |hip - ankle| / (thigh + calf) at most: the knee stays a little bent
FOOT_CLEAR = 0.002      # m: lowest point of the shoe this far above the ground
FOOT_KNEE_POLE = (0.10, -0.6, 0.10)   # knee pole from the hip-ankle midpoint (x outward, forward, up)
FOOT_OUT_EXP = 0.6      # foot_at: share of the way out / forward = t ** this (out of the floorboard first)
FOOT_LIFT = 0.05        # m: foot_at lifts the ankle this much at t = 0.5 (clears the floorboard edge)
PELVIS_SHIFT = (0.03, 0.0, -0.015)  # m the pelvis slides towards the foot at weight 1 (bottom to the seat edge)
TORSO_UPRIGHT = 1.0     # share of FOOT_LEAN the torso turns back (stays upright while the bike leans)

# Blender -> Unity axes (x right, y up, z forward): (x, y, z) -> (-x, z, -y)
C = np.array([[-1.0, 0.0, 0.0], [0.0, 0.0, 1.0], [0.0, -1.0, 0.0]])


def to_unity(v):
    return [round(float(x), 5) for x in C @ np.asarray(v, dtype=np.float64)]


def vehicle(name):
    data = json.load(open(os.path.join(EXPORT_DIR, "vehicles.json"), encoding="utf-8"))
    return next(v for v in data['vehicles'] if v['name'] == name)


def from_unity(p):
    return Vector((-p[0], -p[2], p[1]))


def steer_frame():
    rig = vehicle(MOTO_ID)['rig']
    pivot = from_unity(rig['steer_pivot'])
    axis = from_unity(rig['steer_axis']).normalized()
    return pivot, axis, float(rig.get('steer_lock', 12.0))


def steer_matrix(unity_deg, pivot, axis):
    """World matrix of the handlebar turned by a Unity steering angle (+ = right). Blender is right-handed, z up,
    nose at -y: turning right is a negative rotation about the (mostly up) axis."""
    R = Matrix.Rotation(math.radians(-unity_deg), 4, axis)
    return Matrix.Translation(pivot) @ R @ Matrix.Translation(-pivot)


# ---------------------------------------------------------------- pose
def load_base_pose(rig):
    data = json.load(open(POSE_JSON, encoding="utf-8"))
    for b in rig.pose.bones:
        b.matrix_basis = Matrix(data[b.name]) if b.name in data else Matrix.Identity(4)
    bpy.context.view_layer.update()


class Bones:
    """Pose helpers on armature-space pose-bone matrices (the depsgraph is updated after every bone)."""

    def __init__(self, rig):
        self.pb = rig.pose.bones
        self.upd = bpy.context.view_layer.update

    def rotate(self, n, R):
        b = self.pb[n]
        h = b.head.copy()
        b.matrix = Matrix.Translation(h) @ R.to_4x4() @ Matrix.Translation(-h) @ b.matrix
        self.upd()

    def aim(self, n, target):
        b = self.pb[n]
        d0 = (b.tail - b.head).normalized()
        d1 = (target - b.head).normalized()
        self.rotate(n, d0.rotation_difference(d1).to_matrix())

    def two_bone(self, upper, lower, target, pole):
        """Exact two-bone IK (law of cosines), the middle joint towards the pole point. Returns the reach ratio
        |target - root| / (l1 + l2) (> 1: out of reach, the chain ends straight short of it)."""
        pb = self.pb
        S = pb[upper].head.copy()
        l1 = (pb[upper].tail - pb[upper].head).length
        l2 = (pb[lower].tail - pb[lower].head).length
        d = target - S
        L = min(max(d.length, 1e-3), l1 + l2 - 1e-4)
        dn = d.normalized()
        pv = pole - S
        pv = (pv - dn * pv.dot(dn)).normalized()
        a = (l1 * l1 - l2 * l2 + L * L) / (2 * L)
        K = S + dn * a + pv * math.sqrt(max(l1 * l1 - a * a, 0.0))
        self.aim(upper, K)
        self.aim(lower, S + dn * L)
        return d.length / (l1 + l2)

    def set_rotation(self, n, q):
        """Armature-space rotation of a bone, its head kept."""
        b = self.pb[n]
        sc = b.matrix.to_scale()
        b.matrix = Matrix.LocRotScale(b.head.copy(), q, sc)
        self.upd()


def ground_up():
    """World up seen from the bike leaned FOOT_LEAN deg onto the left foot (Blender: left = +x, the bike top goes to
    +x = rotation +FOOT_LEAN about y through the tyre contact line): ground = points p with p . up == 0."""
    a = math.radians(FOOT_LEAN)
    return Vector((-math.sin(a), 0.0, math.cos(a)))


def foot_at(t, base, foot):
    """Left ankle target, knee pole point and foot rotation (armature space) at foot weight t: out of the floorboard
    first (x / y share t ** FOOT_OUT_EXP), lifted FOOT_LIFT at the middle, down on the ground at t = 1."""
    A0, A1 = base['ankle_l'], foot['ankle']
    h = t ** FOOT_OUT_EXP
    A = Vector((A0.x + (A1.x - A0.x) * h, A0.y + (A1.y - A0.y) * h,
                A0.z + (A1.z - A0.z) * t * t + FOOT_LIFT * 4.0 * t * (1.0 - t)))
    pole = base['knee_l'].lerp(foot['pole'], t)
    q = base['foot_q_l'].slerp(foot['q'], t)
    return A, pole, q


def pose(rig, unity_deg, t, pivot, axis, base, foot=None):
    """Base pose, then (foot weight t > 0) the pelvis slid towards the left foot with the torso kept upright against
    the bike lean, the upper body / head into the turn, the hands on the turned grips (two-bone IK, re-solved every
    frame), the right foot back on the floorboard and the left foot on its way down (foot_at). Armature space = world:
    the rig sits at the origin, its tiny z offset is taken out by inv. t = 0 and straight = the static mesh exactly."""
    load_base_pose(rig)
    if unity_deg == 0.0 and t == 0.0:
        return
    B = Bones(rig)
    pb = B.pb
    inv = rig.matrix_world.inverted()
    mw = rig.matrix_world
    if t > 0.0:
        M = pb['pelvis'].matrix.copy()
        M.translation += Vector(PELVIS_SHIFT) * t
        pb['pelvis'].matrix = M
        B.upd()
        B.rotate('spine_01', Matrix.Rotation(-math.radians(FOOT_LEAN) * TORSO_UPRIGHT * t, 3, 'Y'))
    yaw = math.radians(-unity_deg)                      # Blender angle about z, same sense as the handlebar
    if yaw != 0.0:
        B.rotate('spine_03', Matrix.Rotation(yaw * TWIST, 3, 'Z'))
        B.rotate('head', Matrix.Rotation(yaw * (HEAD - TWIST), 3, 'Z'))   # the head already turned with spine_03
    T = inv @ steer_matrix(unity_deg, pivot, axis) @ mw   # armature space
    for side in ('l', 'r'):
        wrist0 = base['wrist_' + side]
        wrist = T @ wrist0
        pole = base['elbow_' + side] + (wrist - wrist0) * ELBOW_FOLLOW
        B.two_bone(f'upperarm_{side}', f'lowerarm_{side}', wrist, pole)
        pb[f'hand_{side}'].matrix = T @ base['hand_' + side]   # the hand keeps its grip, turned with the bar
        B.upd()
    if t > 0.0 and foot is not None:
        # right foot stays on the floorboard (the pelvis moved)
        B.two_bone('thigh_r', 'calf_r', base['ankle_r'], base['knee_r'])
        B.set_rotation('foot_r', base['foot_q_r'])
        A, kp, q = foot_at(t, base, foot)
        B.two_bone('thigh_l', 'calf_l', A, kp)
        B.set_rotation('foot_l', q)


def base_arm_state(rig):
    pb = rig.pose.bones
    s = {}
    for side in ('l', 'r'):
        s['wrist_' + side] = pb[f'hand_{side}'].head.copy()
        s['elbow_' + side] = pb[f'lowerarm_{side}'].head.copy()
        s['hand_' + side] = pb[f'hand_{side}'].matrix.copy()
        s['ankle_' + side] = pb[f'foot_{side}'].head.copy()
        s['knee_' + side] = pb[f'calf_{side}'].head.copy()
        s['foot_q_' + side] = pb[f'foot_{side}'].matrix.to_quaternion()
    return s


# ---------------------------------------------------------------- surfaces
def evaluated(ob, plain=False):
    """World vertex positions (n x 3) and triangles (m x 3) of the evaluated object (plain: its own mesh, for the
    frozen objects of a hidden collection, which are not in the depsgraph)."""
    if plain:
        ev, me = None, ob.data
    else:
        dg = bpy.context.evaluated_depsgraph_get()
        ev = ob.evaluated_get(dg)
        me = ev.to_mesh()
    n = len(me.vertices)
    co = np.empty(n * 3, dtype=np.float64)
    me.vertices.foreach_get('co', co)
    co = co.reshape(n, 3)
    me.calc_loop_triangles()
    m = len(me.loop_triangles)
    tri = np.empty(m * 3, dtype=np.int64)
    me.loop_triangles.foreach_get('vertices', tri)
    if ev is not None:
        ev.to_mesh_clear()
    M = np.array(ob.matrix_world)
    return co @ M[:3, :3].T + M[:3, 3], tri.reshape(m, 3)


def sources():
    return [o for o in bpy.data.collections["RIDER_RIG"].objects if o.type == 'MESH' and o.name != 'Helmet']


def surface():
    vs, ts, off = [], [], 0
    for o in sources():
        v, t = evaluated(o)
        vs.append(v)
        ts.append(t + off)
        off += len(v)
    return np.concatenate(vs), np.concatenate(ts)


def lod_meshes():
    return [bpy.data.objects[f"{NAME}_LOD{k}"] for k in (0, 1)]


def lod_points():
    pts, nrm = [], []
    for o in lod_meshes():
        M = o.matrix_world
        N = M.to_3x3().inverted().transposed()
        pts += [M @ v.co for v in o.data.vertices]
        nrm += [(N @ v.normal).normalized() for v in o.data.vertices]
    return pts, nrm


def tri_frames(V, T, idx):
    a, b, c = V[T[idx, 0]], V[T[idx, 1]], V[T[idx, 2]]
    e1, e2 = b - a, c - a
    n = np.cross(e1, e2)
    n /= np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-12)
    return a, e1, e2, n


def orthonormal(e1, n):
    x = e1 / np.maximum(np.linalg.norm(e1, axis=1, keepdims=True), 1e-12)
    y = np.cross(n, x)
    return np.stack([x, y, n], axis=2)            # columns = axes, shape (k, 3, 3)


def bind(V, T, pts, nrm):
    """Nearest source triangle of every LOD vertex (normal-aware) and its coordinates in that triangle's frame."""
    tree = BVHTree.FromPolygons([Vector(p) for p in V], T.tolist())
    idx, dist = np.zeros(len(pts), dtype=np.int64), np.zeros(len(pts))
    for i, (p, n) in enumerate(zip(pts, nrm)):
        cand = tree.find_nearest_range(p, BIND_RANGE)
        if cand:
            best = min(cand, key=lambda h: h[3] + BIND_NORMAL * (1.0 - h[1].dot(n)))
        else:
            best = tree.find_nearest(p)
        idx[i], dist[i] = best[2], best[3]
    a, e1, e2, n = tri_frames(V, T, idx)
    P = np.array([list(p) for p in pts])
    A = np.stack([e1, e2, n], axis=2)              # (k, 3, 3): v - a = A @ (u, w, h)
    coords = np.linalg.solve(A, (P - a)[..., None])[..., 0]
    return idx, dist, coords


def head_vertices(pts, helmet):
    """LOD vertices that belong to the helmet: closer to the frozen helmet than to anything else of the rider."""
    hv, ht = evaluated(helmet, plain=True)
    htree = BVHTree.FromPolygons([Vector(p) for p in hv], ht.tolist())
    others = [o for o in bpy.data.collections["RIDER_POSED"].objects if o.type == 'MESH' and o is not helmet]
    ov, otr = [], []
    off = 0
    for o in others:
        v, t = evaluated(o, plain=True)
        ov.append(v)
        otr.append(t + off)
        off += len(v)
    otree = BVHTree.FromPolygons([Vector(p) for p in np.concatenate(ov)], np.concatenate(otr).tolist())
    mask = np.zeros(len(pts), dtype=bool)
    for i, p in enumerate(pts):
        dh = htree.find_nearest(p)[3]
        do = otree.find_nearest(p)[3]
        mask[i] = dh is not None and (do is None or dh < do)
    return mask


# ---------------------------------------------------------------- foot down
def solve_foot(rig, pivot, axis, base, replay, sel):
    """Left ankle target / foot rotation of the foot on the ground (foot weight 1, handlebar straight): the foot keeps
    its floorboard orientation (flat), tilted with the leaned ground and the toe FOOT_TOE_OUT outwards; the ankle at
    FOOT_ANKLE, lowered until the lowest LOD vertex of the shoe (sel) is FOOT_CLEAR above the leaned ground. When the
    leg would be straighter than FOOT_REACH the toe goes down (FOOT_PITCHES) = on tiptoe, as short riders do on an SH."""
    up = ground_up()
    up_np = np.array(up)
    inv = rig.matrix_world.inverted()
    tilt = Matrix.Rotation(-math.radians(FOOT_LEAN), 3, 'Y')          # world z -> up of the leaned ground
    toe = Matrix.Rotation(math.radians(FOOT_TOE_OUT), 3, 'Z')         # left toe (-y) towards +x = outwards
    pb = rig.pose.bones
    leg = (pb['thigh_l'].tail - pb['thigh_l'].head).length + (pb['calf_l'].tail - pb['calf_l'].head).length
    hip = pb['thigh_l'].head + Vector(PELVIS_SHIFT)                   # the pelvis slides at weight 1
    best = None
    mw = rig.matrix_world
    sa = math.sin(math.radians(FOOT_LEAN))
    ca = math.cos(math.radians(FOOT_LEAN))

    def try_pose(A, q):
        """Pose with the ankle at A (armature space): lowest shoe point above the leaned ground (m)."""
        pose(rig, 0.0, 1.0, pivot, axis, base, dict(ankle=A.copy(), pole=(hip + A) / 2 + Vector(FOOT_KNEE_POLE), q=q))
        V, _ = surface()
        return float(np.min(replay(V)[sel] @ up_np))

    for p in FOOT_PITCHES:
        q = (tilt @ toe @ Matrix.Rotation(math.radians(p), 3, 'X')).to_quaternion() @ base['foot_q_l']
        # height of the ankle above the lowest shoe point for this foot rotation (the shoe is rigid on the foot),
        # measured with the ankle somewhere reachable on the way to the goal
        goal = inv @ Vector((FOOT_ANKLE[0], FOOT_ANKLE[1], 0.12))
        d = goal - hip
        A = hip + d.normalized() * min(d.length, 0.9 * leg)
        h = float(np.array(mw @ A) @ up_np) - try_pose(A, q)
        # ankle on the vertical through FOOT_ANKLE with (ankle . up) = h + FOOT_CLEAR (world), back to armature space
        x, y = FOOT_ANKLE
        A = inv @ Vector((x, y, (h + FOOT_CLEAR + sa * x) / ca))
        reach = (A - hip).length / leg
        gap = None
        if reach <= FOOT_REACH:
            for _ in range(3):                                           # check (and trim) with the real pose
                gap = try_pose(A, q) - FOOT_CLEAR
                if abs(gap) < 0.0005:
                    break
                A = A - up * gap
            reach = (A - hip).length / leg
        best = dict(ankle=A, pole=(hip + A) / 2 + Vector(FOOT_KNEE_POLE), q=q,
                    info=dict(pitch=p, reach=round(reach, 4), last_gap=None if gap is None else round(gap, 4),
                              ankle=[round(v, 4) for v in (mw @ A)]))
        print(f"[vat] foot: toe down {p} deg -> ankle {best['info']['ankle']}, reach {reach:.3f}, gap {gap}")
        if gap is not None and reach <= FOOT_REACH + 0.002 and abs(gap) < 0.003:
            break
    else:
        print("[vat] WARNING: left foot does not reach the ground within FOOT_REACH; using the last try")
    info = best.pop('info')
    return best, info


def bike_tree():
    """The bike (MOTO_REF, rest pose) as a BVH tree, None when it is not in the file."""
    ob = bpy.data.objects.get('Moto_SH_ref')
    if ob is None or ob.type != 'MESH':
        return None
    v, t = evaluated(ob, plain=True)
    return BVHTree.FromPolygons([Vector(p) for p in v], t.tolist())


def inside_bike(tree, P, tol=0.004):
    """LOD vertices more than tol behind the nearest bike surface (outward normals): count and deepest (m)."""
    if tree is None:
        return None
    k, deep = 0, 0.0
    for p in P:
        hit = tree.find_nearest(Vector(p), 0.2)
        if hit[0] is None:
            continue
        d = (Vector(p) - hit[0]).dot(hit[1])
        if d < -tol:
            k += 1
            deep = max(deep, -d)
    return dict(n=k, max=round(deep, 4))


# ---------------------------------------------------------------- bake
def bake(preview=False, dry=False):
    """dry: everything but writing the outputs (bin, FBX, vehicles.json, report); previews still rendered."""
    rig = bpy.data.objects['RiderRig']
    pivot, axis, lock = steer_frame()
    load_base_pose(rig)
    base = base_arm_state(rig)
    pts, nrm = lod_points()
    n = len(pts)
    counts = [len(o.data.vertices) for o in lod_meshes()]
    V0, T = surface()
    idx, dist, coords = bind(V0, T, pts, nrm)
    helmet = bpy.data.objects['Rider_Helmet']
    on_head = head_vertices(pts, helmet)
    a0, e10, e20, n0 = tri_frames(V0, T, idx)
    F0 = orthonormal(e10, n0)
    head0 = rig.matrix_world @ rig.pose.bones['head'].matrix
    P0 = np.array([list(p) for p in pts])
    hands = {s: rig.matrix_world @ base['wrist_' + s] for s in ('l', 'r')}
    grips = {s: from_unity(vehicle(MOTO_ID)['anchors']['HAND_' + s.upper()]) for s in ('l', 'r')}
    near_grip = {s: np.linalg.norm(P0 - np.array(list(grips[s])), axis=1) < GRIP_RADIUS for s in ('l', 'r')}

    def replay(V):
        a, e1, e2, nn = tri_frames(V, T, idx)
        return a + coords[:, 0:1] * e1 + coords[:, 1:2] * e2 + coords[:, 2:3] * nn, e1, nn

    # the left foot on the ground (lower left leg / shoe = LOD vertices left of the bike centre, below the knee)
    left_leg = (P0[:, 0] > 0.03) & (P0[:, 2] < 0.45)
    right_leg = (P0[:, 0] < -0.03) & (P0[:, 2] < 0.45)
    foot, foot_info = solve_foot(rig, pivot, axis, base, lambda V: replay(V)[0], left_leg)
    bike = bike_tree()
    foot_info['rest_left_leg_in_bike'] = inside_bike(bike, P0[left_leg])   # reference: the static pose
    up = np.array(ground_up())

    angles = np.linspace(-lock, lock, FRAMES)
    rows = SETS * FRAMES                                                # row = set * FRAMES + steering frame
    deltas = np.zeros((rows, n, 3))
    quats = np.zeros((rows, n, 4))
    quats[..., 3] = 1.0
    frames = []
    posed = {}
    for s_i in range(SETS):
        t = s_i / (SETS - 1) if SETS > 1 else 0.0
        for f, ang in enumerate(angles):
            r = s_i * FRAMES + f
            pose(rig, float(ang), t, pivot, axis, base, foot)
            V, _ = surface()
            P, e1, nn = replay(V)
            R = orthonormal(e1, nn) @ np.transpose(F0, (0, 2, 1))          # base triangle frame -> posed one
            Hm = (rig.matrix_world @ rig.pose.bones['head'].matrix) @ head0.inverted()
            Hn = np.array(Hm)
            P[on_head] = P0[on_head] @ Hn[:3, :3].T + Hn[:3, 3]
            R[on_head] = Hn[:3, :3]
            deltas[r] = (P - P0) @ C.T
            Ru = C @ R @ C.T                                               # same rotation in Unity axes
            for i in range(n):
                q = Matrix(Ru[i].tolist()).to_quaternion()
                quats[r, i] = (q.x, q.y, q.z, q.w)
            # checks: wrist on the turned grip, LOD vertices around the grip moved with it
            S = steer_matrix(float(ang), pivot, axis)
            pb = rig.pose.bones
            row = dict(foot=round(t, 3), angle=round(float(ang), 2))
            for s in ('l', 'r'):
                want = S @ hands[s]
                got = rig.matrix_world @ pb[f'hand_{s}'].head
                row[f'wrist_err_{s}'] = round((got - want).length, 4)
                sel = near_grip[s]
                Sn = np.array(S)
                moved = P0[sel] @ Sn[:3, :3].T + Sn[:3, 3]
                row[f'grip_err_{s}'] = round(float(np.max(np.linalg.norm(P[sel] - moved, axis=1))), 4) if sel.any() else None
            row['max_move'] = round(float(np.max(np.linalg.norm(P - P0, axis=1))), 4)
            if t > 0.0:
                # lowest point of the left shoe above the (leaned) ground, right foot still on the floorboard, legs in the bike
                row['foot_l_above_ground'] = round(float(np.min(P[left_leg] @ up)), 4)
                row['foot_r_moved'] = round(float(np.max(np.linalg.norm(P[right_leg] - P0[right_leg], axis=1))), 4)
                row['left_leg_in_bike'] = inside_bike(bike, P[left_leg])
            frames.append(row)
            if preview and f in (0, FRAMES // 4, FRAMES // 2, FRAMES - 1 - FRAMES // 4, FRAMES - 1):
                posed[(s_i, f)] = P.copy()
            print(f"[vat] set {s_i} frame {f} angle {ang:+.1f}: {row}")
    load_base_pose(rig)

    # middle frame must be the static mesh
    mid = FRAMES // 2
    assert np.max(np.abs(deltas[mid])) < 1e-4, f"straight frame moved {np.max(np.abs(deltas[mid]))}"

    if dry:
        print('[vat] dry run: foot', foot_info)
        for row in frames:
            if row['foot'] > 0 and row['angle'] in (-lock, 0.0, lock):
                print('[vat]', row)
        if preview:
            render_foot_preview(posed, angles, pivot, axis)
        return None
    os.makedirs(VAT_DIR, exist_ok=True)
    base_u = P0 @ C.T
    payload = np.zeros((rows, n, 8), dtype=np.float16)
    payload[..., 0:3] = deltas
    payload[..., 4:8] = quats
    with open(VAT_BIN, 'wb') as fh:
        fh.write(base_u.astype('<f4').tobytes())
        fh.write(payload.astype('<f2').tobytes())

    # FBX with the vertex ids
    off = 0
    for o, cnt in zip(lod_meshes(), counts):
        me = o.data
        if "VatId" in me.uv_layers:
            me.uv_layers.remove(me.uv_layers["VatId"])
        uv = me.uv_layers.new(name="VatId")
        ids = np.empty(len(me.loops), dtype=np.int64)
        me.loops.foreach_get('vertex_index', ids)
        ids += off
        co = np.stack([ids % 1024, ids // 1024], axis=1).astype(np.float32)
        uv.data.foreach_set('uv', co.ravel())
        me.uv_layers.active_index = 0
        for k, layer in enumerate(me.uv_layers):
            layer.active_render = k == 0
        off += cnt
    root = bpy.data.objects[NAME]
    hanoi_common.export_fbx(os.path.join(EXPORT_DIR, "FBX", f"{NAME}.fbx"), [root], zero_roots=True)

    info = dict(file="VAT/SM_Rider_M_vat.bin", frames=FRAMES, sets=SETS, lock=lock, n=n, lod_offsets=[0, counts[0]],
                id_uv="uv channel 1 (2nd UV, 'VatId'): id = u + 1024 * v",
                layout="float32 base positions [n][3] (Unity axes, check), then float16 [sets][frames][n][8] = "
                       "position delta xyz, 0, rotation quaternion xyzw; frame f = steering "
                       "-lock + 2 * lock * f / (frames - 1), deg, + = right; set s = left foot down "
                       "s / (sets - 1) (0 = feet on the floorboard, 1 = left foot on the ground, bike leaned "
                       "foot.lean deg to the left)",
                twist=TWIST, head=HEAD,
                foot=dict(lean=FOOT_LEAN, side="left", pelvis_shift=list(PELVIS_SHIFT), **foot_info))
    data = json.load(open(os.path.join(EXPORT_DIR, "vehicles.json"), encoding="utf-8"))
    for v in data['vehicles']:
        if v['name'] == NAME:
            v['vat'] = info
    with open(os.path.join(EXPORT_DIR, "vehicles.json"), 'w', encoding='utf-8') as fh:
        json.dump(data, fh, indent=1)
    report = dict(vat=info, bind_dist=dict(mean=round(float(dist.mean()), 4), p95=round(float(np.percentile(dist, 95)), 4),
                                           max=round(float(dist.max()), 4)),
                  head_vertices=int(on_head.sum()), grip_vertices={s: int(m.sum()) for s, m in near_grip.items()},
                  frames=frames)
    with open(os.path.join(RIDER_DIR, "rider_vat.json"), 'w', encoding='utf-8') as fh:
        json.dump(report, fh, indent=1)
    print('[vat] report', json.dumps({k: v for k, v in report.items() if k != 'frames'}))
    if preview:
        render_preview({f: P for (si, f), P in posed.items() if si == 0}, angles, pivot, axis)
        render_foot_preview(posed, angles, pivot, axis)
    return report


# ---------------------------------------------------------------- preview (nothing saved)
def render_preview(posed, angles, pivot, axis):
    scn = bpy.context.scene
    for e in ('BLENDER_EEVEE_NEXT', 'BLENDER_EEVEE'):
        try:
            scn.render.engine = e
            break
        except TypeError:
            pass
    if scn.world is None:
        scn.world = bpy.data.worlds.new('W')
    scn.world.color = (0.75, 0.75, 0.75)
    for o in scn.objects:
        o.hide_render = True
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=MOTO_RIG_FBX)
    new = [o for o in bpy.data.objects if o not in before]
    for o in new:
        o.hide_render = True
    bike = [o for o in new if o.type == 'MESH' and o.name.endswith('_LOD0')]
    for o in bike:
        mw = o.matrix_world.copy()
        o.parent = None
        o.matrix_world = mw
        o.hide_render = False
    turning = [o for o in bike if o.name.startswith(('Steer', 'WheelF'))]
    rest = {o.name: o.matrix_world.copy() for o in turning}
    lod0 = bpy.data.objects[f"{NAME}_LOD0"]
    n0 = len(lod0.data.vertices)
    show = bpy.data.objects.new("VatShow", lod0.data.copy())
    scn.collection.objects.link(show)
    show.matrix_world = lod0.matrix_world.copy()
    sun = bpy.data.objects.new('VatSun', bpy.data.lights.new('VatSun', 'SUN'))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(40), 0, math.radians(-35))
    scn.collection.objects.link(sun)
    cam = bpy.data.objects.new('VatCam', bpy.data.cameras.new('VatCam'))
    scn.collection.objects.link(cam)
    scn.camera = cam
    scn.render.resolution_x, scn.render.resolution_y = 420, 520
    views = [((-1.9, -2.6, 1.9), (0, -0.2, 0.75)),      # front-right 3/4, like the reference photo
             ((0.0, -0.25, 3.6), (0, -0.25, 0.6))]       # from above
    tiles = []
    tmp = os.path.join(os.path.dirname(PREVIEW), '_vat_tiles')
    os.makedirs(tmp, exist_ok=True)
    inv = lod0.matrix_world.inverted()
    for vi, (loc, tgt) in enumerate(views):
        cam.location = loc
        cam.rotation_euler = (Vector(tgt) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler()
        cam.data.lens = 55
        for f in sorted(posed):
            ang = float(angles[f])
            P = posed[f][:n0]
            show.data.vertices.foreach_set('co', np.array([list(inv @ Vector(p)) for p in P]).ravel())
            show.data.update()
            S = steer_matrix(ang, pivot, axis)
            for o in turning:
                o.matrix_world = S @ rest[o.name]
            p = os.path.join(tmp, f'v{vi}_{f:02d}.png')
            scn.render.filepath = p
            bpy.ops.render.render(write_still=True)
            tiles.append((vi, f, p))
    cols = sorted(posed)
    imgs = {(vi, f): bpy.data.images.load(p) for vi, f, p in tiles}
    w, h = scn.render.resolution_x, scn.render.resolution_y
    sheet = np.zeros((2 * h, len(cols) * w, 4), dtype=np.float32)
    for (vi, f), im in imgs.items():
        px = np.array(im.pixels[:], dtype=np.float32).reshape(h, w, 4)
        c = cols.index(f)
        sheet[(1 - vi) * h:(2 - vi) * h, c * w:(c + 1) * w] = px
    out = bpy.data.images.new('vat_sheet', len(cols) * w, 2 * h, alpha=True)
    out.pixels = sheet.ravel()
    out.filepath_raw = PREVIEW
    out.file_format = 'PNG'
    out.save()
    print('[vat] preview', PREVIEW, 'columns (deg):', [round(float(angles[f]), 1) for f in cols])


def render_foot_preview(posed, angles, pivot, axis):
    """Sheet of the foot sets: columns foot 0 / 0.5 / 1 straight, foot 1 at -lock/2 and +lock; rows front-left 3/4,
    rear-left low, left side. Bike + rider leaned FOOT_LEAN * t onto the foot over a ground plane (z = 0)."""
    scn = bpy.context.scene
    for o in scn.objects:
        o.hide_render = True
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=MOTO_RIG_FBX)
    new = [o for o in bpy.data.objects if o not in before]
    for o in new:
        o.hide_render = True
    bike = [o for o in new if o.type == 'MESH' and o.name.split('.')[0].endswith('_LOD0')]
    for o in bike:
        mw = o.matrix_world.copy()
        o.parent = None
        o.matrix_world = mw
        o.hide_render = False
    rest = {o.name: o.matrix_world.copy() for o in bike}
    turning = [o for o in bike if o.name.startswith(('Steer', 'WheelF'))]
    lod0 = bpy.data.objects[f"{NAME}_LOD0"]
    n0 = len(lod0.data.vertices)
    show = bpy.data.objects.new("FootShow", lod0.data.copy())
    scn.collection.objects.link(show)
    me = bpy.data.meshes.new("FootGround")
    me.from_pydata([(-4, -4, 0), (4, -4, 0), (4, 4, 0), (-4, 4, 0)], [], [(0, 1, 2, 3)])
    ground = bpy.data.objects.new("FootGround", me)
    gm = bpy.data.materials.new("FootGround")
    gm.use_nodes = True
    bsdf = next(nd for nd in gm.node_tree.nodes if nd.type == 'BSDF_PRINCIPLED')
    bsdf.inputs[0].default_value = (0.35, 0.36, 0.38, 1.0)
    me.materials.append(gm)
    scn.collection.objects.link(ground)
    sun = bpy.data.objects.new('FootSun', bpy.data.lights.new('FootSun', 'SUN'))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(35), 0, math.radians(30))
    scn.collection.objects.link(sun)
    cam = bpy.data.objects.new('FootCam', bpy.data.cameras.new('FootCam'))
    scn.collection.objects.link(cam)
    scn.camera = cam
    scn.render.resolution_x, scn.render.resolution_y = 380, 460
    views = [((2.3, -2.5, 1.5), (0.1, -0.1, 0.55)),      # front-left 3/4 (left = +x in Blender)
             ((0.9, 2.9, 0.55), (0.15, 0.0, 0.35)),       # rear-left, low: the foot on the ground
             ((3.4, -0.1, 0.55), (0.0, -0.1, 0.5))]       # left side
    cols = [(0, FRAMES // 2), (1, FRAMES // 2), (SETS - 1, FRAMES // 2), (SETS - 1, FRAMES // 4), (SETS - 1, FRAMES - 1)]
    cols = [c for c in cols if c in posed]
    tmp = os.path.join(os.path.dirname(PREVIEW), '_vat_tiles')
    os.makedirs(tmp, exist_ok=True)
    inv = lod0.matrix_world.inverted()
    w, h = scn.render.resolution_x, scn.render.resolution_y
    sheet = np.zeros((len(views) * h, len(cols) * w, 4), dtype=np.float32)
    for vi, (loc, tgt) in enumerate(views):
        cam.location = loc
        cam.rotation_euler = (Vector(tgt) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler()
        cam.data.lens = 50
        for c, (si, f) in enumerate(cols):
            t = si / (SETS - 1) if SETS > 1 else 0.0
            L = Matrix.Rotation(math.radians(FOOT_LEAN * t), 4, 'Y')   # top of the bike to +x = left
            show.data.vertices.foreach_set('co', np.array([list(inv @ Vector(p)) for p in posed[(si, f)][:n0]]).ravel())
            show.data.update()
            show.matrix_world = L @ lod0.matrix_world
            S = steer_matrix(float(angles[f]), pivot, axis)
            for o in bike:
                o.matrix_world = L @ (S if o in turning else Matrix.Identity(4)) @ rest[o.name]
            p = os.path.join(tmp, f'foot_v{vi}_{c}.png')
            scn.render.filepath = p
            bpy.ops.render.render(write_still=True)
            im = bpy.data.images.load(p)
            px = np.array(im.pixels[:], dtype=np.float32).reshape(h, w, 4)
            r0 = (len(views) - 1 - vi) * h
            sheet[r0:r0 + h, c * w:(c + 1) * w] = px
    out = bpy.data.images.new('vat_foot_sheet', len(cols) * w, len(views) * h, alpha=True)
    out.pixels = sheet.ravel()
    out.filepath_raw = PREVIEW_FOOT
    out.file_format = 'PNG'
    out.save()
    print('[vat] foot preview', PREVIEW_FOOT, 'columns (foot set, deg):',
          [(si, round(float(angles[f]), 1)) for si, f in cols])


if __name__ == "__main__":
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if "--bake" in argv:
        bake(preview="--preview" in argv, dry="--dry" in argv)
