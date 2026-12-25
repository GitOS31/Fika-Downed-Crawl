import bpy
import bmesh
import math
import json
import os
import sys
from mathutils import Vector, Euler, Quaternion, Matrix

OUT_DIR = r"c:\tarkov seks\FikaDownedCrawl\Blender"
ARTIFACT_DIR = r"C:\Users\ioguz\.gemini\antigravity\brain\633686bb-cb8d-423f-95d3-96f6223adf56"
os.makedirs(OUT_DIR, exist_ok=True)
os.makedirs(ARTIFACT_DIR, exist_ok=True)
RENDER_MP4 = "--mp4" in sys.argv
SKIP_RENDER = "--export-only" in sys.argv

# ---------------------------------------------------------------------------
# 1. CLEAN SCENE
# ---------------------------------------------------------------------------
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.render.fps = 30
scene.render.fps_base = 1.0

# ---------------------------------------------------------------------------
# 2. TARKOV-MATCHED 20-BONE HUMANOID ARMATURE
#    Character faces +Y, +Z is Up, +X is Character Right.
#    Standing height ~1.78m, Pelvis at Z=0.96m, Feet soles at Z=0.0m.
# ---------------------------------------------------------------------------
BONE_DEFS = [
    ("Pelvis",     None,         ( 0.00,  0.00, 0.96), ( 0.00,  0.00, 1.08)),
    ("Spine1",     "Pelvis",     ( 0.00,  0.00, 1.08), ( 0.00,  0.00, 1.22)),
    ("Spine2",     "Spine1",     ( 0.00,  0.00, 1.22), ( 0.00,  0.00, 1.36)),
    ("Spine3",     "Spine2",     ( 0.00,  0.00, 1.36), ( 0.00,  0.00, 1.49)),
    ("Neck",       "Spine3",     ( 0.00,  0.00, 1.49), ( 0.00,  0.01, 1.59)),
    ("Head",       "Neck",       ( 0.00,  0.01, 1.59), ( 0.00,  0.01, 1.78)),

    # Left Arm (-X)
    ("L_Clavicle", "Spine3",     (-0.04,  0.00, 1.45), (-0.19,  0.00, 1.45)),
    ("L_UpperArm", "L_Clavicle", (-0.19,  0.00, 1.45), (-0.20,  0.00, 1.15)),
    ("L_Forearm",  "L_UpperArm", (-0.20,  0.00, 1.15), (-0.20,  0.02, 0.87)),
    ("L_Hand",     "L_Forearm",  (-0.20,  0.02, 0.87), (-0.20,  0.04, 0.76)),

    # Right Arm (+X)
    ("R_Clavicle", "Spine3",     ( 0.04,  0.00, 1.45), ( 0.19,  0.00, 1.45)),
    ("R_UpperArm", "R_Clavicle", ( 0.19,  0.00, 1.45), ( 0.20,  0.00, 1.15)),
    ("R_Forearm",  "R_UpperArm", ( 0.20,  0.00, 1.15), ( 0.20,  0.02, 0.87)),
    ("R_Hand",     "R_Forearm",  ( 0.20,  0.02, 0.87), ( 0.20,  0.04, 0.76)),

    # Left Leg (-X)
    ("L_Thigh",    "Pelvis",     (-0.10,  0.00, 0.94), (-0.11,  0.01, 0.50)),
    ("L_Calf",     "L_Thigh",    (-0.11,  0.01, 0.50), (-0.11, -0.01, 0.09)),
    ("L_Foot",     "L_Calf",     (-0.11, -0.01, 0.09), (-0.11,  0.17, 0.03)),

    # Right Leg (+X)
    ("R_Thigh",    "Pelvis",     ( 0.10,  0.00, 0.94), ( 0.11,  0.01, 0.50)),
    ("R_Calf",     "R_Thigh",    ( 0.11,  0.01, 0.50), ( 0.11, -0.01, 0.09)),
    ("R_Foot",     "R_Calf",     ( 0.11, -0.01, 0.09), ( 0.11,  0.17, 0.03)),
]

BONE_PARENT = {b[0]: b[1] for b in BONE_DEFS}
BONE_HEAD   = {b[0]: Vector(b[2]) for b in BONE_DEFS}
BONE_TAIL   = {b[0]: Vector(b[3]) for b in BONE_DEFS}
BONE_LEN    = {b[0]: (Vector(b[3]) - Vector(b[2])).length for b in BONE_DEFS}
BONE_DIR    = {b[0]: (Vector(b[3]) - Vector(b[2])).normalized() for b in BONE_DEFS}

arm_data = bpy.data.armatures.new("TarkovPMCRig")
arm_obj = bpy.data.objects.new("TarkovPMCRig", arm_data)
scene.collection.objects.link(arm_obj)
bpy.context.view_layer.objects.active = arm_obj
bpy.ops.object.mode_set(mode='EDIT')

ebones = {}
for name, parent, head, tail in BONE_DEFS:
    eb = arm_data.edit_bones.new(name)
    eb.head = Vector(head)
    eb.tail = Vector(tail)
    eb.roll = 0.0
    if parent:
        eb.parent = ebones[parent]
        eb.use_connect = (eb.head - ebones[parent].tail).length < 0.001
    ebones[name] = eb

bpy.ops.object.mode_set(mode='OBJECT')

REST_Q = {b.name: b.matrix_local.to_3x3().to_quaternion() for b in arm_data.bones}
REST_PELVIS_POS = Vector((0.0, 0.0, 0.96))

# ---------------------------------------------------------------------------
# 3. SMOOTH-SHADED TACTICAL PMC MANNEQUIN
# ---------------------------------------------------------------------------
def make_mat(name, rgba, rough=0.65, metal=0.05):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    bsdf = m.node_tree.nodes.get("Principled BSDF")
    if bsdf:
        bsdf.inputs["Base Color"].default_value = rgba
        bsdf.inputs["Roughness"].default_value = rough
        bsdf.inputs["Metallic"].default_value = metal
    m.diffuse_color = rgba
    return m

mat_uniform = make_mat("UniformOlive",   (0.24, 0.28, 0.21, 1.0), 0.78)
mat_vest    = make_mat("PlateCarrier",   (0.34, 0.31, 0.23, 1.0), 0.68)
mat_helmet  = make_mat("HelmetDark",     (0.17, 0.19, 0.16, 1.0), 0.42, 0.18)
mat_visor   = make_mat("Goggles",        (0.05, 0.10, 0.15, 1.0), 0.15, 0.45)
mat_skin    = make_mat("Skin",           (0.70, 0.52, 0.42, 1.0), 0.58)
mat_gloves  = make_mat("GlovesBoots",    (0.11, 0.11, 0.10, 1.0), 0.55)
mat_wound   = make_mat("WoundBlood",     (0.62, 0.04, 0.04, 1.0), 0.30)
mat_pants   = make_mat("CombatPants",    (0.27, 0.25, 0.20, 1.0), 0.80)
mat_kneepad = make_mat("KneePad",        (0.14, 0.14, 0.13, 1.0), 0.48)

def attach_part(part_name, bone_name, mesh_fn, mat, local_offset=(0,0,0), local_scale=(1,1,1), local_rot=(0,0,0)):
    mesh = bpy.data.meshes.new(part_name)
    obj = bpy.data.objects.new(part_name, mesh)
    scene.collection.objects.link(obj)
    bm = bmesh.new()
    mesh_fn(bm)
    for f in bm.faces:
        f.smooth = True
    bm.to_mesh(mesh)
    bm.free()
    obj.data.materials.append(mat)
    bone = arm_data.bones[bone_name]
    obj.parent = arm_obj
    obj.parent_type = 'BONE'
    obj.parent_bone = bone_name
    obj.location = Vector((local_offset[0], local_offset[1] - bone.length, local_offset[2]))
    obj.rotation_euler = Euler(tuple(math.radians(a) for a in local_rot), 'XYZ')
    obj.scale = Vector(local_scale)
    return obj

def mk_box(sx, sy, sz):
    def _fn(bm):
        bmesh.ops.create_cube(bm, size=1.0)
        bmesh.ops.scale(bm, vec=(sx, sy, sz), verts=bm.verts)
        bmesh.ops.bevel(bm, geom=list(bm.edges), offset=min(sx, sy, sz)*0.22, segments=3, affect='EDGES')
    return _fn

def mk_capsule(r1, r2, length, segs=18):
    def _fn(bm):
        bmesh.ops.create_cone(bm, cap_ends=True, cap_tris=False, segments=segs, radius1=r1, radius2=r2, depth=length)
        bmesh.ops.rotate(bm, verts=bm.verts, matrix=Matrix.Rotation(math.radians(-90), 3, 'X'))
        bmesh.ops.translate(bm, verts=bm.verts, vec=(0, length*0.5, 0))
    return _fn

def mk_sphere(r, segs=20):
    def _fn(bm):
        bmesh.ops.create_uvsphere(bm, u_segments=segs, v_segments=segs//2, radius=r)
    return _fn

# Note on bone-local axes for vertical upward bones (+Y = World +Z, +X = World +X, -Z = World +Y Forward!):
attach_part("PelvisMesh", "Pelvis", mk_box(0.30, 0.14, 0.21), mat_pants, (0, 0.05, 0))
attach_part("Spine1Mesh", "Spine1", mk_box(0.28, 0.16, 0.20), mat_uniform, (0, 0.07, 0))
attach_part("WoundPatch", "Spine1", mk_sphere(0.06), mat_wound, (-0.06, 0.09, -0.102), (1.3, 1.0, 0.30))
attach_part("ChestMesh",  "Spine2", mk_box(0.35, 0.27, 0.24), mat_vest, (0, 0.14, 0.0))
attach_part("MagPouch",   "Spine2", mk_box(0.22, 0.10, 0.055), mat_kneepad, (0, 0.09, -0.142))
attach_part("BackPack",   "Spine2", mk_box(0.27, 0.28, 0.11), mat_vest, (0, 0.15, 0.165))
attach_part("NeckMesh",   "Neck",   mk_capsule(0.054, 0.050, 0.10), mat_skin)
attach_part("HeadMesh",   "Head",   mk_sphere(0.102), mat_skin, (0, 0.09, 0.0), (0.90, 1.06, 0.96))
attach_part("HelmetMesh", "Head",   mk_sphere(0.116), mat_helmet, (0, 0.125, 0.015), (0.98, 0.84, 1.05))
attach_part("VisorMesh",  "Head",   mk_box(0.145, 0.044, 0.052), mat_visor, (0, 0.105, -0.096))

for side in ("L", "R"):
    attach_part(f"{side}_Shoulder", f"{side}_UpperArm", mk_sphere(0.072), mat_vest, (0, 0.02, 0))
    attach_part(f"{side}_UpperArm", f"{side}_UpperArm", mk_capsule(0.056, 0.046, 0.30), mat_uniform)
    attach_part(f"{side}_Elbow",    f"{side}_Forearm",  mk_sphere(0.046), mat_kneepad, (0, 0.0, 0))
    attach_part(f"{side}_Forearm",  f"{side}_Forearm",  mk_capsule(0.046, 0.036, 0.28), mat_uniform)
    attach_part(f"{side}_Hand",     f"{side}_Hand",     mk_box(0.068, 0.105, 0.034), mat_gloves, (0, 0.05, 0))

    attach_part(f"{side}_HipJoint", f"{side}_Thigh",    mk_sphere(0.082), mat_pants, (0, 0.02, 0))
    attach_part(f"{side}_Thigh",    f"{side}_Thigh",    mk_capsule(0.084, 0.064, 0.44), mat_pants)
    attach_part(f"{side}_KneePad",  f"{side}_Calf",     mk_sphere(0.060), mat_kneepad, (0, 0.0, 0.02))
    attach_part(f"{side}_Calf",     f"{side}_Calf",     mk_capsule(0.060, 0.045, 0.41), mat_pants)
    attach_part(f"{side}_Boot",     f"{side}_Foot",     mk_box(0.095, 0.21, 0.082), mat_gloves, (0, 0.08, 0.0))

# ---------------------------------------------------------------------------
# 4. STUDIO FLOOR + LIGHTING + CAMERA
# ---------------------------------------------------------------------------
bpy.ops.mesh.primitive_plane_add(size=12.0, location=(0, 0, 0))
floor = bpy.context.active_object
floor.name = "StudioFloor"
fmat = bpy.data.materials.new("CheckerFloor")
fmat.use_nodes = True
nt = fmat.node_tree
bsdf = nt.nodes["Principled BSDF"]
tex = nt.nodes.new("ShaderNodeTexChecker")
tex.inputs["Scale"].default_value = 24.0
tex.inputs["Color1"].default_value = (0.17, 0.18, 0.20, 1.0)
tex.inputs["Color2"].default_value = (0.23, 0.24, 0.27, 1.0)
nt.links.new(tex.outputs["Color"], bsdf.inputs["Base Color"])
bsdf.inputs["Roughness"].default_value = 0.85
floor.data.materials.append(fmat)

# Forward arrow (+Y)
bpy.ops.mesh.primitive_cone_add(vertices=3, radius1=0.12, depth=0.30, location=(0, 1.15, 0.005), rotation=(math.radians(-90), 0, 0))
arrow = bpy.context.active_object
arrow.scale = (1.0, 1.0, 0.05)
arrow.data.materials.append(make_mat("ArrowAmber", (0.95, 0.60, 0.12, 1.0), 0.35))

world = bpy.data.worlds.new("StudioWorld")
scene.world = world
world.use_nodes = True
world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.08, 0.09, 0.11, 1.0)
world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.85

def add_light(name, loc, rot_deg, energy, size=2.2, color=(1,1,1)):
    ld = bpy.data.lights.new(name, type='AREA')
    ld.energy = energy
    ld.color = color
    ld.size = size
    lo = bpy.data.objects.new(name, ld)
    lo.location = Vector(loc)
    lo.rotation_euler = Euler(tuple(math.radians(a) for a in rot_deg), 'XYZ')
    scene.collection.objects.link(lo)

add_light("KeyLight",  ( 2.4,  2.6, 3.1), (48, 0,  135), 290, 2.2, (1.00, 0.96, 0.90))
add_light("FillLight", (-2.7,  1.9, 2.0), (62, 0, -125), 130, 2.8, (0.78, 0.88, 1.00))
add_light("RimLight",  ( 0.0, -2.7, 2.3), (58, 0,    0), 175, 2.0, (1.00, 0.85, 0.72))

cam_data = bpy.data.cameras.new("MainCamera")
cam_data.lens = 42.0
cam_obj = bpy.data.objects.new("MainCamera", cam_data)
scene.collection.objects.link(cam_obj)
scene.camera = cam_obj

def aim_camera(loc, target):
    cam_obj.location = Vector(loc)
    cam_obj.rotation_euler = (Vector(target) - Vector(loc)).to_track_quat('-Z', 'Y').to_euler()

# ---------------------------------------------------------------------------
# 5. ANALYTIC 2-BONE IK + EXACT WORLD-SPACE POSE ENGINE!
#    Every limb reaches its exact 3D target (hand on wound, palm flat on floor,
#    boot flat on floor) with anatomically exact elbow/knee pole directions!
# ---------------------------------------------------------------------------
bpy.context.view_layer.objects.active = arm_obj
bpy.ops.object.mode_set(mode='POSE')
for pb in arm_obj.pose.bones:
    pb.rotation_mode = 'QUATERNION'

def aim_bone_quat(rest_bone_name, target_dir, pole_dir):
    """
    Returns world-space quaternion Q_pose for bone `rest_bone_name` such that:
    - bone's +Y axis (head->tail) aligns with `target_dir`
    - bone's +Z axis aligns as closely as possible with `pole_dir` (projected perp to target_dir)
    """
    y = target_dir.normalized()
    p = pole_dir - y * pole_dir.dot(y)
    if p.length < 1e-5:
        p = Vector((0, 1, 0)) - y * y.y
        if p.length < 1e-5:
            p = Vector((1, 0, 0))
    z = p.normalized()
    x = y.cross(z).normalized()
    z = x.cross(y).normalized()
    m = Matrix((x, y, z)).transposed()  # columns = (x, y, z)
    return m.to_quaternion()

def solve_2bone_ik(root_pos, target_pos, L1, L2, pole_hint_world):
    """
    Exact analytic 2-bone IK solver returning (mid_joint_pos, clamped_end_pos).
    `pole_hint_world` is the direction from root->mid where the elbow/knee should bend!
    """
    to_tgt = target_pos - root_pos
    dist = to_tgt.length
    max_reach = (L1 + L2) * 0.992
    min_reach = abs(L1 - L2) + 0.04
    dist_c = max(min_reach, min(max_reach, dist))
    fwd = to_tgt.normalized() if dist > 1e-5 else Vector((0, 0, -1))
    end_pos = root_pos + fwd * dist_c

    # Law of cosines for angle at root
    cos_a = max(-1.0, min(1.0, (L1 * L1 + dist_c * dist_c - L2 * L2) / (2.0 * L1 * dist_c)))
    sin_a = math.sqrt(max(0.0, 1.0 - cos_a * cos_a))

    # Pole perpendicular to fwd
    bend_dir = pole_hint_world - fwd * pole_hint_world.dot(fwd)
    if bend_dir.length < 1e-5:
        bend_dir = Vector((0, 1, 0)) - fwd * fwd.y
    bend_dir.normalize()

    mid_pos = root_pos + fwd * (L1 * cos_a) + bend_dir * (L1 * sin_a)
    # Never let knees/elbows sink below the studio floor!
    if mid_pos.z < 0.065:
        mid_pos.z = 0.065
    return mid_pos, end_pos

def write_world_quats_to_pose(frame, pelvis_pos, world_q, set_keys=True):
    """Writes solved world-space bone orientations + Pelvis world pos to Blender pose bones & inserts keyframes."""
    p_pb = arm_obj.pose.bones["Pelvis"]
    pelvis_rest_inv = arm_data.bones["Pelvis"].matrix_local.to_3x3().inverted()
    p_pb.location = pelvis_rest_inv @ (Vector(pelvis_pos) - REST_PELVIS_POS)
    if set_keys:
        p_pb.keyframe_insert(data_path="location", frame=frame)

    for name, parent, _, _ in BONE_DEFS:
        pb = arm_obj.pose.bones[name]
        q_w = world_q[name]
        if parent is None:
            pb.rotation_quaternion = REST_Q[name].inverted() @ q_w
        else:
            rest_rel = REST_Q[parent].inverted() @ REST_Q[name]
            pose_rel = world_q[parent].inverted() @ q_w
            pb.rotation_quaternion = rest_rel.inverted() @ pose_rel
        if set_keys:
            pb.keyframe_insert(data_path="rotation_quaternion", frame=frame)

def build_full_body_ik_pose(
    frame,
    pelvis_pos,
    torso_eulers_deg,   # dict for Pelvis, Spine1, Spine2, Spine3, Neck, Head, L_Clavicle, R_Clavicle
                        # convention: pitch_fwd (+ = lean FORWARD!), roll_right (+ = tilt RIGHT!), yaw_left (+ = turn LEFT!)
    l_hand_target, l_elbow_pole, l_hand_dir,
    r_hand_target, r_elbow_pole, r_hand_dir,
    l_foot_target, l_knee_pole,  l_foot_dir,
    r_foot_target, r_knee_pole,  r_foot_dir,
    l_hand_on_wound=False,
    set_keys=True,
):
    pelvis_pos = Vector(pelvis_pos)
    world_q = {}
    world_head = {"Pelvis": pelvis_pos}

    def anatomical_quat(pitch_fwd_deg, roll_right_deg, yaw_left_deg):
        # Right-hand rule on (+X=Right, +Y=Forward, +Z=Up):
        # Lean FORWARD (+Y) for a +Z spine = rotation by -pitch_fwd around +X!
        # Tilt RIGHT (+X) for a +Z spine   = rotation by -roll_right around +Y!
        # Turn LEFT (-X) for a +Y face     = rotation by +yaw_left around +Z!
        return Euler((
            math.radians(-pitch_fwd_deg),
            math.radians(-roll_right_deg),
            math.radians( yaw_left_deg),
        ), 'XYZ').to_quaternion()

    # 1. Solve axial chain + clavicles top-down (FK) so we get exact shoulder & hip world positions!
    fk_chain = ["Pelvis", "Spine1", "Spine2", "Spine3", "Neck", "Head", "L_Clavicle", "R_Clavicle"]
    for name in fk_chain:
        parent = BONE_PARENT[name]
        pf, rr, yl = torso_eulers_deg.get(name, (0.0, 0.0, 0.0))
        dq = anatomical_quat(pf, rr, yl)
        if parent is None:
            world_q[name] = dq @ REST_Q[name]
            world_head[name] = pelvis_pos
        else:
            p_delta = world_q[parent] @ REST_Q[parent].inverted()
            world_q[name] = (p_delta @ dq) @ REST_Q[name]
            rel_offset = BONE_HEAD[name] - BONE_HEAD[parent]
            world_head[name] = world_head[parent] + (p_delta @ rel_offset)

    # Helper to compute world tail of any FK bone
    def fk_tail(name):
        delta = world_q[name] @ REST_Q[name].inverted()
        return world_head[name] + (delta @ (BONE_TAIL[name] - BONE_HEAD[name]))

    # If left hand should clutch the wound, compute exact world position right on the front-left abdomen!
    if l_hand_on_wound:
        s1_delta = world_q["Spine1"] @ REST_Q["Spine1"].inverted()
        wound_world = world_head["Spine1"] + (s1_delta @ Vector((-0.05, 0.135, 0.09)))
        l_hand_target = wound_world
        # Hand flat across chest pointing right-up
        l_hand_dir = s1_delta @ Vector((0.85, 0.10, 0.35))

    # 2. Solve 2-bone IK for both arms and both legs!
    def solve_limb(upper_name, lower_name, end_name, root_pos, target_pos, pole_dir, end_dir, end_up_hint):
        target_pos = Vector(target_pos)
        pole_dir = Vector(pole_dir).normalized()
        L1 = BONE_LEN[upper_name]
        L2 = BONE_LEN[lower_name]
        mid_pos, end_pos = solve_2bone_ik(root_pos, target_pos, L1, L2, pole_dir)

        d1 = (mid_pos - root_pos).normalized()
        d2 = (end_pos - mid_pos).normalized()

        # Upper bone +Z should align toward bend pole (outward/back for elbows, forward for knees)
        world_q[upper_name] = aim_bone_quat(upper_name, d1, pole_dir)
        world_q[lower_name] = aim_bone_quat(lower_name, d2, pole_dir)
        world_q[end_name]   = aim_bone_quat(end_name, Vector(end_dir).normalized(), Vector(end_up_hint).normalized())

    # Exact socket origins from solved FK skeleton
    l_sh = fk_tail("L_Clavicle")
    r_sh = fk_tail("R_Clavicle")
    pelvis_delta = world_q["Pelvis"] @ REST_Q["Pelvis"].inverted()
    l_hip = world_head["Pelvis"] + (pelvis_delta @ (BONE_HEAD["L_Thigh"] - BONE_HEAD["Pelvis"]))
    r_hip = world_head["Pelvis"] + (pelvis_delta @ (BONE_HEAD["R_Thigh"] - BONE_HEAD["Pelvis"]))

    solve_limb("L_UpperArm", "L_Forearm", "L_Hand", l_sh,  l_hand_target, l_elbow_pole, l_hand_dir, (0, 0, 1))
    solve_limb("R_UpperArm", "R_Forearm", "R_Hand", r_sh,  r_hand_target, r_elbow_pole, r_hand_dir, (0, 0, 1))
    solve_limb("L_Thigh",    "L_Calf",    "L_Foot", l_hip, l_foot_target, l_knee_pole,  l_foot_dir, (0, 0, 1))
    solve_limb("R_Thigh",    "R_Calf",    "R_Foot", r_hip, r_foot_target, r_knee_pole,  r_foot_dir, (0, 0, 1))

    write_world_quats_to_pose(frame, pelvis_pos, world_q, set_keys=set_keys)

def smooth_action_fcurves(action):
    for fc in action.fcurves:
        for kp in fc.keyframe_points:
            kp.interpolation = 'BEZIER'
            kp.handle_left_type = 'AUTO_CLAMPED'
            kp.handle_right_type = 'AUTO_CLAMPED'

def make_action(name):
    act = bpy.data.actions.new(name)
    arm_obj.animation_data_create()
    arm_obj.animation_data.action = act
    return act

# ---------------------------------------------------------------------------
# 6. AUTHORING THE 3 AUTHENTIC WARZONE DBNO ANIMATIONS WITH 2-BONE IK!
# ---------------------------------------------------------------------------

def pose_standing(frame):
    build_full_body_ik_pose(
        frame,
        pelvis_pos=(0.0, 0.0, 0.96),
        torso_eulers_deg={
            "Pelvis": (2, 0, 0), "Spine1": (3, 0, 0), "Spine2": (3, 0, 0), "Spine3": (2, 0, 0),
            "Neck": (-4, 0, 0), "Head": (-2, 0, 0),
        },
        l_hand_target=(-0.22, 0.14, 0.92), l_elbow_pole=(-0.5, -1.0, -0.2), l_hand_dir=(0.1, 0.5, -0.85),
        r_hand_target=( 0.22, 0.14, 0.92), r_elbow_pole=( 0.5, -1.0, -0.2), r_hand_dir=(-0.1, 0.5, -0.85),
        l_foot_target=(-0.12, 0.00, 0.08), l_knee_pole=(-0.1, 1.0, 0.1), l_foot_dir=(0, 1, -0.15),
        r_foot_target=( 0.12, 0.00, 0.08), r_knee_pole=( 0.1, 1.0, 0.1), r_foot_dir=(0, 1, -0.15),
    )

# WARZONE DBNO IDLE:
# Seated low on left hip/glute (Z=0.14), torso leaning slightly back & hunched over gut wound,
# LEFT HAND tightly clutching the red abdomen wound,
# RIGHT HAND planted firmly on the floor beside/behind right hip propping up the body,
# RIGHT KNEE bent up defensively with right boot flat on floor,
# LEFT LEG folded forward-outward resting along the floor!
def pose_warzone_idle(frame, breath=0.0, look_yaw=0.0, pain_hunch=0.0):
    build_full_body_ik_pose(
        frame,
        pelvis_pos=(0.0, 0.0, 0.15 + breath * 0.006),
        torso_eulers_deg={
            # Negative pitch = lean slightly back (-20), negative roll = slump onto left hip (-16)
            "Pelvis":     (-22.0, -16.0,  10.0),
            "Spine1":     ( 16.0 + pain_hunch * 5.0 + breath * 2.5,  8.0, -6.0),
            "Spine2":     ( 18.0 + pain_hunch * 4.0 + breath * 3.0,  6.0, -4.0),
            "Spine3":     ( 14.0 + breath * 2.0,                     4.0,  0.0),
            "Neck":       ( -8.0 - breath * 1.5,                     2.0, look_yaw * 0.45),
            "Head":       ( -6.0 + pain_hunch * 4.0,                -4.0, look_yaw * 0.55),
            "L_Clavicle": (  8.0,  4.0, -10.0),
            "R_Clavicle": ( -4.0, -6.0,   6.0),
        },
        l_hand_target=(0, 0, 0),           # overridden automatically by l_hand_on_wound=True!
        l_elbow_pole=(-0.9, -0.3, -0.4),
        l_hand_dir=(1, 0, 0),
        r_hand_target=( 0.34, -0.18, 0.04), # Right palm firmly braced on ground!
        r_elbow_pole=( 0.85, -0.65, 0.20),
        r_hand_dir=( 0.55, 0.80, -0.05),
        l_foot_target=(-0.18,  0.76, 0.07), # Left leg extended/bent loosely along floor
        l_knee_pole=(-0.95,  0.15, 0.35),
        l_foot_dir=(-0.35,  0.70, 0.55),
        r_foot_target=( 0.24,  0.54, 0.07), # Right boot planted on floor, knee bent UP (iconic Warzone silhouette!)
        r_knee_pole=( 0.40,  0.30, 1.00),
        r_foot_dir=( 0.25,  0.95, -0.15),
        l_hand_on_wound=True,
    )

# WARZONE DBNO SEATED SCOOT / CRAWL (2.0s seamless loop = 60 frames):
# Stays in the EXACT SAME seated-on-hip wounded posture as Downed_Idle!
# - Left arm stays gripping the gut/rib wound tightly
# - Right hand planted beside/behind right hip steps & pushes off the floor to lift the pelvis slightly
# - BOTH legs (knees bent up/out, boots on floor) alternately reach/plant/pull-push to scoot the seated soldier!
def pose_warzone_crawl(frame, phase):
    ang = phase * 2.0 * math.pi
    s = math.sin(ang)
    c = math.cos(ang)

    # Right leg & right hand cycle (phase 0..0.5 = pull/scoot, 0.5..1.0 = step/reposition)
    r_pull = 0.5 - 0.5 * c            # 0 at reach, 1 at peak pull
    r_step_lift = max(0.0, -s)        # lifts slightly while stepping forward (0.5..1.0)

    # Left leg works half a cycle out of phase for realistic alternating foot scoot!
    l_pull = 0.5 + 0.5 * c            # 1 when right reaches, 0 when right pulls
    l_step_lift = max(0.0, s)         # lifts slightly while stepping forward (0.0..0.5)

    # Right hand repositions during left-leg push (0.0..0.5 -> lifts slightly & steps forward)
    # and plants firmly to hoist the hips during right-leg pull (0.5..1.0)!
    rh_lift = max(0.0, -s)            # lifts briefly during phase 0.5..1.0 to reposition
    rh_y = -0.22 + 0.22 * (0.5 + 0.5 * c)  # steps between -0.22 and 0.00 beside right hip
    rh_x = 0.34 + 0.04 * rh_lift
    rh_z = 0.04 + 0.08 * rh_lift

    # Pelvis lifts slightly (~4cm) & rocks side-to-side during each scoot heave!
    hip_hoist = max(0.0, math.sin(ang * 2.0))  # 2 small hip hoists per 2-second cycle (one per foot drive)
    px = -0.04 * s
    py = 0.04 * s
    pz = 0.15 + 0.042 * hip_hoist

    # Feet trajectories (knees bent UP/OUT, boots stepping & dragging cleanly on Z=0.065!)
    rf_x = 0.23
    rf_y = 0.44 + 0.24 * (1.0 - r_pull)        # reaches to 0.68, pulls back to 0.44
    rf_z = 0.065 + 0.055 * r_step_lift

    lf_x = -0.21
    lf_y = 0.48 + 0.24 * (1.0 - l_pull)        # reaches to 0.72, pulls back to 0.48
    lf_z = 0.065 + 0.050 * l_step_lift

    build_full_body_ik_pose(
        frame,
        pelvis_pos=(px, py, pz),
        torso_eulers_deg={
            # Same seated-on-hip wounded posture as Downed_Idle, with rhythmic scoot rock & heave!
            "Pelvis":     (-22.0 + 5.0 * hip_hoist,  -15.0 + 7.0 * s,   10.0 - 8.0 * c),
            "Spine1":     ( 18.0 + 4.0 * r_pull,       7.0 - 4.0 * s,   -5.0 + 5.0 * c),
            "Spine2":     ( 18.0 + 3.0 * l_pull,       5.0 - 3.0 * s,   -4.0 + 4.0 * c),
            "Spine3":     ( 14.0,                      3.0,              0.0),
            "Neck":       ( -8.0 - 3.0 * hip_hoist,    1.0,             -4.0 * s),
            "Head":       ( -6.0 + 4.0 * hip_hoist,   -4.0 + 3.0 * s,    5.0 * s),
            "L_Clavicle": (  8.0,  4.0, -10.0),
            "R_Clavicle": ( -4.0 + 4.0 * rh_lift, -6.0,   6.0 + 6.0 * c),
        },
        l_hand_target=(0, 0, 0),               # clutched tightly on wound the whole time!
        l_elbow_pole=(-0.90, -0.30, -0.40),
        l_hand_dir=(1, 0, 0),
        r_hand_target=(rh_x, rh_y, rh_z),      # right hand braced on ground stepping with the hip!
        r_elbow_pole=( 0.85, -0.65, 0.25),
        r_hand_dir=( 0.45,  0.85, -0.05),
        l_foot_target=(lf_x, lf_y, lf_z),      # left foot stepping & pushing/pulling!
        l_knee_pole=(-0.65,  0.25,  0.85),
        l_foot_dir=(-0.22,  0.90,  0.20),
        r_foot_target=(rf_x, rf_y, rf_z),      # right foot stepping & pushing/pulling!
        r_knee_pole=( 0.45,  0.30,  1.00),
        r_foot_dir=( 0.22,  0.92, -0.10),
        l_hand_on_wound=True,
    )

# --- Action 1: Downed_Collapse (Frames 0..36) ---
act_collapse = make_action("Downed_Collapse")
pose_standing(0)
# Frame 9: Hit stagger — jolts back, left hand grabs gut wound, knees buckle!
build_full_body_ik_pose(
    9,
    pelvis_pos=(0.0, -0.05, 0.86),
    torso_eulers_deg={
        "Pelvis": (-8, -5, 6), "Spine1": (12, 4, -4), "Spine2": (12, 4, -4), "Spine3": (8, 0, 0),
        "Neck": (-8, -4, 4), "Head": (-8, -6, 6),
    },
    l_hand_target=(0, 0, 0), l_elbow_pole=(-0.8, -0.5, -0.2), l_hand_dir=(1, 0, 0),
    r_hand_target=( 0.36, 0.08, 0.98), r_elbow_pole=(0.7, -0.7, -0.2), r_hand_dir=(0.4, 0.8, -0.3),
    l_foot_target=(-0.14, 0.04, 0.08), l_knee_pole=(-0.2, 1.0, 0.1), l_foot_dir=(0, 1, -0.15),
    r_foot_target=( 0.16, -0.04, 0.08), r_knee_pole=( 0.2, 1.0, 0.1), r_foot_dir=(0, 1, -0.15),
    l_hand_on_wound=True,
)
# Frame 20: Dropping hard onto knees / low crouch, right arm reaching down to break the fall!
build_full_body_ik_pose(
    20,
    pelvis_pos=(-0.02, 0.02, 0.44),
    torso_eulers_deg={
        "Pelvis": (14, -10, 8), "Spine1": (16, 4, -4), "Spine2": (14, 4, -4), "Spine3": (10, 2, -2),
        "Neck": (-10, 0, 0), "Head": (4, -4, 0),
    },
    l_hand_target=(0, 0, 0), l_elbow_pole=(-0.9, -0.3, -0.2), l_hand_dir=(1, 0, 0),
    r_hand_target=( 0.36, 0.12, 0.12), r_elbow_pole=(0.8, -0.6, 0.2), r_hand_dir=(0.4, 0.9, -0.1),
    l_foot_target=(-0.16, 0.36, 0.08), l_knee_pole=(-0.6, 0.8, 0.3), l_foot_dir=(-0.2, 0.9, -0.2),
    r_foot_target=( 0.22, 0.36, 0.08), r_knee_pole=( 0.4, 0.7, 0.7), r_foot_dir=( 0.2, 0.9, -0.2),
    l_hand_on_wound=True,
)
# Frame 36: Settles cleanly into Downed_Idle frame 0!
pose_warzone_idle(36, breath=0.0, look_yaw=0.0, pain_hunch=0.0)
smooth_action_fcurves(act_collapse)

# --- Action 2: Downed_Idle (Frames 0..90, seamless 3.0s loop) ---
act_idle = make_action("Downed_Idle")
for fr, br, ly, ph in [
    ( 0,  0.0,   0.0, 0.0),
    (15,  1.0,  18.0, 0.3),
    (30, -0.5,  26.0, 0.1),
    (45,  0.9,   4.0, 0.7),
    (60, -0.6, -24.0, 0.2),
    (75,  0.8, -14.0, 0.5),
    (90,  0.0,   0.0, 0.0),
]:
    pose_warzone_idle(fr, breath=br, look_yaw=ly, pain_hunch=ph)
smooth_action_fcurves(act_idle)

# --- Action 3: Downed_Crawl (Frames 0..60, seamless 2.0s loop) ---
act_crawl = make_action("Downed_Crawl")
for step in range(13):
    fr = step * 5
    phase = (step % 12) / 12.0
    pose_warzone_crawl(fr, phase)
smooth_action_fcurves(act_crawl)

bpy.ops.object.mode_set(mode='OBJECT')

# ---------------------------------------------------------------------------
# 7. EXPORT BAKED 30 FPS UNITY CLIPS + SAVE .BLEND
# ---------------------------------------------------------------------------
def blender_quat_to_unity(q):
    return [round(-q.x, 5), round(-q.z, 5), round(-q.y, 5), round(q.w, 5)]

def blender_vec_to_unity(v):
    return [round(v.x, 4), round(v.z, 4), round(v.y, 4)]

def bake_action(action, frame_start, frame_end, loop):
    arm_obj.animation_data.action = action
    frames = []
    # Bones whose exact 3D head->tail direction we align directly on Tarkov's skeleton
    dir_bones = [
        "Pelvis", "Spine1", "Spine2", "Spine3", "Neck", "Head",
        "L_UpperArm", "L_Forearm", "L_Hand",
        "R_UpperArm", "R_Forearm", "R_Hand",
        "L_Thigh", "L_Calf", "L_Foot",
        "R_Thigh", "R_Calf", "R_Foot",
    ]
    for f in range(frame_start, frame_end + 1):
        scene.frame_set(f)
        bpy.context.view_layer.update()

        def wb_head(bn):
            return arm_obj.matrix_world @ arm_obj.pose.bones[bn].head

        def wb_tail(bn):
            return arm_obj.matrix_world @ arm_obj.pose.bones[bn].tail

        pelvis_world = wb_head("Pelvis")

        # Exact Pelvis basis: Up = Pelvis->Spine1, Right = L_Thigh -> R_Thigh
        p_up = (wb_head("Spine1") - pelvis_world).normalized()
        p_right = (wb_head("R_Thigh") - wb_head("L_Thigh")).normalized()
        # Exact Chest basis: Up = Spine3->Neck, Right = L_UpperArm -> R_UpperArm
        c_up = (wb_head("Neck") - wb_head("Spine3")).normalized()
        c_right = (wb_head("R_UpperArm") - wb_head("L_UpperArm")).normalized()

        dirs = {}
        for bn in dir_bones:
            v = (wb_tail(bn) - wb_head(bn)).normalized()
            dirs[bn] = blender_vec_to_unity(v)

        frames.append({
            "pelvisPos":   blender_vec_to_unity(pelvis_world),
            "pelvisUp":    blender_vec_to_unity(p_up),
            "pelvisRight": blender_vec_to_unity(p_right),
            "chestUp":     blender_vec_to_unity(c_up),
            "chestRight":  blender_vec_to_unity(c_right),
            "dirs":        dirs,
        })
    return {"fps": 30, "loop": loop, "frameCount": len(frames), "frames": frames}

export_data = {
    "version": 3,
    "rig": "TarkovPMC_GeometricVectors_WarzoneDBNO",
    "clips": {
        "collapse": bake_action(act_collapse, 0, 36, False),
        "idle":     bake_action(act_idle,     0, 90, True),
        "crawl":    bake_action(act_crawl,    0, 60, True),
    }
}

json_path = os.path.join(OUT_DIR, "warzone_downed_clips.json")
with open(json_path, "w", encoding="utf-8") as fp:
    json.dump(export_data, fp, separators=(",", ":"))
print(f"EXPORTED_JSON={json_path} ({os.path.getsize(json_path)} bytes)")

blend_path = os.path.join(OUT_DIR, "warzone_downed.blend")
bpy.ops.wm.save_as_mainfile(filepath=blend_path)
print(f"SAVED_BLEND={blend_path}")

if SKIP_RENDER:
    print("EXPORT_ONLY_DONE")
    sys.exit(0)

# ---------------------------------------------------------------------------
# 8. RENDER STORYBOARDS (+ OPTIONAL MP4 WITH --mp4)
# ---------------------------------------------------------------------------
scene.render.engine = 'BLENDER_EEVEE_NEXT'
scene.eevee.taa_render_samples = 16
scene.render.image_settings.file_format = 'PNG'
scene.render.resolution_x = 640
scene.render.resolution_y = 480
scene.render.resolution_percentage = 100

tmp_dir = os.path.join(OUT_DIR, "_render_tmp")
os.makedirs(tmp_dir, exist_ok=True)

def render_frame(action, frame, cam_loc, cam_target, out_png):
    arm_obj.animation_data.action = action
    scene.frame_set(frame)
    aim_camera(cam_loc, cam_target)
    scene.render.filepath = out_png
    bpy.ops.render.render(write_still=True)

idle_imgs = []
for tag, cloc, ctgt, fr in [
    ("front34",  ( 1.55,  1.60, 0.92), (0.0, 0.12, 0.32), 15),
    ("side_r",   ( 2.05,  0.15, 0.72), (0.0, 0.12, 0.30), 45),
    ("side_l",   (-1.95,  0.45, 0.78), (0.0, 0.12, 0.30), 60),
    ("teammate", ( 0.95,  1.50, 1.55), (0.0, 0.12, 0.28), 30),
]:
    p = os.path.join(tmp_dir, f"idle_{tag}.png")
    render_frame(act_idle, fr, cloc, ctgt, p)
    idle_imgs.append(p)

crawl_imgs = []
for fr in [0, 10, 20, 30, 40, 50]:
    p = os.path.join(tmp_dir, f"crawl_{fr:02d}.png")
    render_frame(act_crawl, fr, (1.65, 1.55, 0.92), (0.0, 0.15, 0.30), p)
    crawl_imgs.append(p)

collapse_imgs = []
for fr in [0, 9, 20, 36]:
    p = os.path.join(tmp_dir, f"collapse_{fr:02d}.png")
    render_frame(act_collapse, fr, (2.25, 2.35, 1.35), (0.0, 0.05, 0.85), p)
    collapse_imgs.append(p)

def stitch_grid(img_paths, cols, rows, out_path):
    loaded = [bpy.data.images.load(p) for p in img_paths]
    w, h = loaded[0].size[0], loaded[0].size[1]
    pad = 8
    total_w = cols * w + (cols + 1) * pad
    total_h = rows * h + (rows + 1) * pad
    out_img = bpy.data.images.new("Grid", width=total_w, height=total_h, alpha=False)
    buf = [0.07, 0.08, 0.10, 1.0] * (total_w * total_h)
    for idx, im in enumerate(loaded):
        r, c = idx // cols, idx % cols
        x0 = pad + c * (w + pad)
        y0 = pad + (rows - 1 - r) * (h + pad)
        src = list(im.pixels)
        for row_y in range(h):
            dst_s = ((y0 + row_y) * total_w + x0) * 4
            src_s = (row_y * w) * 4
            buf[dst_s:dst_s + w * 4] = src[src_s:src_s + w * 4]
    out_img.pixels[:] = buf
    out_img.filepath_raw = out_path
    out_img.file_format = 'PNG'
    out_img.save()
    for im in loaded:
        bpy.data.images.remove(im)
    bpy.data.images.remove(out_img)
    print(f"SAVED_GRID={out_path}")

stitch_grid(idle_imgs,     2, 2, os.path.join(ARTIFACT_DIR, "warzone_idle_4views.png"))
stitch_grid(crawl_imgs,    3, 2, os.path.join(ARTIFACT_DIR, "warzone_crawl_6frames.png"))
stitch_grid(collapse_imgs, 2, 2, os.path.join(ARTIFACT_DIR, "warzone_collapse_4frames.png"))

if RENDER_MP4:
    scene.render.resolution_x = 854
    scene.render.resolution_y = 480
    seq_dir = os.path.join(tmp_dir, "mp4_frames")
    if os.path.exists(seq_dir):
        for fn in os.listdir(seq_dir):
            os.remove(os.path.join(seq_dir, fn))
    os.makedirs(seq_dir, exist_ok=True)

    frame_idx = 1
    def render_clip_seq(action, start_f, end_f, cam_fn):
        global frame_idx
        arm_obj.animation_data.action = action
        total = max(1, end_f - start_f)
        for f in range(start_f, end_f + 1):
            t = (f - start_f) / total
            scene.frame_set(f)
            loc, tgt = cam_fn(t)
            aim_camera(loc, tgt)
            scene.render.filepath = os.path.join(seq_dir, f"f_{frame_idx:04d}.png")
            bpy.ops.render.render(write_still=True)
            frame_idx += 1

    render_clip_seq(act_collapse, 0, 36, lambda t: ((2.25 - 0.40*t, 2.35 - 0.50*t, 1.35 - 0.45*t), (0.0, 0.08, 0.85 - 0.55*t)))
    render_clip_seq(act_idle, 0, 90, lambda t: (
        (1.85 * math.sin(0.6 + t * 2.2), 1.85 * math.cos(0.6 + t * 2.2), 0.90),
        (0.0, 0.12, 0.30)
    ))
    render_clip_seq(act_crawl, 0, 60, lambda t: ((1.65, 1.55, 0.92), (0.0, 0.15, 0.30)))
    render_clip_seq(act_crawl, 1, 60, lambda t: ((2.05, 0.25, 0.78), (0.0, 0.15, 0.30)))

    total_video_frames = frame_idx - 1
    scene.sequence_editor_create()
    seq_files = sorted(os.listdir(seq_dir))
    strip = scene.sequence_editor.sequences.new_image(
        name="PreviewSeq",
        filepath=os.path.join(seq_dir, seq_files[0]),
        channel=1,
        frame_start=1,
    )
    for fn in seq_files[1:]:
        strip.elements.append(fn)

    scene.frame_start = 1
    scene.frame_end = total_video_frames
    scene.render.image_settings.file_format = 'FFMPEG'
    scene.render.ffmpeg.format = 'MPEG4'
    scene.render.ffmpeg.codec = 'H264'
    scene.render.ffmpeg.constant_rate_factor = 'MEDIUM'
    scene.render.ffmpeg.ffmpeg_preset = 'GOOD'
    scene.render.use_sequencer = True
    mp4_path = os.path.join(ARTIFACT_DIR, "warzone_downed_preview.mp4")
    scene.render.filepath = mp4_path
    bpy.ops.render.render(animation=True)
    print(f"SAVED_MP4={mp4_path} ({os.path.getsize(mp4_path)} bytes)")

print("ALL_DONE")
