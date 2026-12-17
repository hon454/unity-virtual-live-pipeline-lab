"""BVH 클립 관절의 T자세 표와 프레임의 세계 자세. MVN 송신기와 VMC 송신기가 같이 쓴다.

T자세 표는 관절마다 T자세에서 로컬 X, Y축이 향하는 세계 방향이다(BVH 좌표계: 위 +Y, 연기자의 왼쪽 +X,
정면 +Z). Unity BVH 어댑터의 매핑표(BvhUdpMotionSource.BoneMap, ARCHITECTURE.md "BVH 어댑터" 정규화)와 같은
값이다. 정규화 세계 회전은 `세계 회전 × T자세 회전⁻¹`이고, T자세에서 모든 관절이 identity다.
"""

import math

import bvh_reader

_UP, _DOWN = (0.0, 1.0, 0.0), (0.0, -1.0, 0.0)
_LEFT, _RIGHT = (1.0, 0.0, 0.0), (-1.0, 0.0, 0.0)
_FORWARD, _BACK = (0.0, 0.0, 1.0), (0.0, 0.0, -1.0)
FOOT_PITCH_DEGREES = 40.0  # 발은 정면에서 아래로 40°(발바닥이 바닥에 닿을 때의 기울기)
_FOOT_FORWARD = bvh_reader.quat_rotate(
    bvh_reader.quat_axis_angle((1.0, 0.0, 0.0), FOOT_PITCH_DEGREES), _FORWARD)
_FOOT_BACK = tuple(-v for v in _FOOT_FORWARD)
T_POSE_AXES = {
    "Hips": (_UP, _RIGHT),
    "Spine": (_UP, _FORWARD),
    "Chest": (_UP, _FORWARD),
    "Neck": (_UP, _FORWARD),
    "Head": (_UP, _FORWARD),
    "Shoulder_L": (_LEFT, _UP),
    "UpperArm_L": (_LEFT, _UP),
    "LowerArm_L": (_LEFT, _UP),
    "Hand_L": (_LEFT, _UP),
    "Shoulder_R": (_LEFT, _DOWN),
    "UpperArm_R": (_LEFT, _DOWN),
    "LowerArm_R": (_LEFT, _DOWN),
    "Hand_R": (_LEFT, _DOWN),
    "UpperLeg_L": (_DOWN, _LEFT),
    "LowerLeg_L": (_DOWN, _LEFT),
    "Foot_L": (_FOOT_FORWARD, _LEFT),
    "Toes_L": (_FORWARD, _LEFT),
    "UpperLeg_R": (_UP, _LEFT),
    "LowerLeg_R": (_UP, _LEFT),
    "Foot_R": (_FOOT_BACK, _LEFT),
    "Toes_R": (_BACK, _LEFT),
}


def _cross(a, b):
    return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])


def basis_quat(x, y):
    """로컬 X축을 x로, Y축을 y로 보내는 회전 (x, y, z, w). x와 y는 직교 단위 벡터다."""
    z = _cross(x, y)
    # 열이 x, y, z인 회전 행렬 m[행][열]
    m00, m01, m02 = x[0], y[0], z[0]
    m10, m11, m12 = x[1], y[1], z[1]
    m20, m21, m22 = x[2], y[2], z[2]
    trace = m00 + m11 + m22
    if trace > 0.0:
        s = 0.5 / math.sqrt(trace + 1.0)
        return ((m21 - m12) * s, (m02 - m20) * s, (m10 - m01) * s, 0.25 / s)
    if m00 > m11 and m00 > m22:
        s = 2.0 * math.sqrt(1.0 + m00 - m11 - m22)
        return (0.25 * s, (m01 + m10) / s, (m02 + m20) / s, (m21 - m12) / s)
    if m11 > m22:
        s = 2.0 * math.sqrt(1.0 + m11 - m00 - m22)
        return ((m01 + m10) / s, 0.25 * s, (m12 + m21) / s, (m02 - m20) / s)
    s = 2.0 * math.sqrt(1.0 + m22 - m00 - m11)
    return ((m02 + m20) / s, (m12 + m21) / s, 0.25 * s, (m10 - m01) / s)


def t_pose_rotation(joint_name):
    """관절의 T자세 세계 회전(BVH 좌표계)."""
    return basis_quat(*T_POSE_AXES[joint_name])


def conjugate(q):
    return (-q[0], -q[1], -q[2], q[3])


def normalized(q):
    s = math.sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3])
    return (q[0] / s, q[1] / s, q[2] / s, q[3] / s)


class WorldPose:
    """한 뼈대의 프레임에서 관절의 세계 회전과 세계 위치(BVH 좌표계, cm)를 구한다.

    위치는 프레임의 루트 위치(이동 관절)에서 관절 기준 오프셋과 프레임 회전으로 내려가 구하므로, 위치가 필요한
    관절(needed)은 이동 관절 아래에 있어야 한다. Unity BVH 어댑터가 쓰는 값과 같은 정보만 쓴다.
    """

    def __init__(self, joints, motion_root, needed):
        self.joints = joints
        self.motion_root = motion_root
        below = {motion_root}
        for i, joint in enumerate(joints):
            if joint.parent in below:
                below.add(i)
        outside = [joints[i].name for i in needed if i not in below]
        if outside:
            raise ValueError(f"mapped joints not under motion root {joints[motion_root].name}: {outside}")
        self.below = below

    def compute(self, frame):
        """(세계 회전 목록, 세계 위치 목록). 이동 관절 밖의 위치는 None이다."""
        n = len(self.joints)
        world = [bvh_reader.IDENTITY] * n
        position = [None] * n
        for i, joint in enumerate(self.joints):
            parent = world[joint.parent] if joint.parent >= 0 else bvh_reader.IDENTITY
            world[i] = bvh_reader.quat_mul(parent, frame.rotations[i])
            if i == self.motion_root:
                position[i] = tuple(frame.root_position)
            elif i in self.below:
                p = position[joint.parent]
                d = bvh_reader.quat_rotate(world[joint.parent], joint.offset)
                position[i] = (p[0] + d[0], p[1] + d[1], p[2] + d[2])
        return world, position
