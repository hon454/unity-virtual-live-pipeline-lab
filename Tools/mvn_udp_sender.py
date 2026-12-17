"""녹화된 BVH를 MVN 실시간 스트림 형식(메시지 02, 쿼터니언)으로 UDP에 보낸다.

장비 없이 MVN 형식 어댑터를 붙이고 같은 결함을 넣어 보기 위한 송신기다. 일정, 클립 잇기, 결함 단계,
--control-port 제어는 BVH 송신기(bvh_udp_sender.py)의 Sender를 그대로 쓰고, 결함 단계를 지난 프레임을
바이트로 바꾸는 인코더만 MvnEncoder로 바꾼다(이슈 #20 결정 1 "가"). 그래서 같은 클립, 시드, 결함 옵션이면
결함 구간과 결함 로그가 BVH 송신기와 같다. 형식은 mvn_stream.py에 있다.

    python3 Tools/mvn_udp_sender.py                       # 기본 두 클립, 127.0.0.1:9763
    python3 Tools/mvn_udp_sender.py --seed 24 --control-port 39601 --fault-log Logs/mvn-faults.jsonl

데이터그램: 표본마다 하나. 헤더의 표본 번호는 송신기 시퀀스(끊김으로 빠진 프레임은 빈칸), 시각은 이
송신기가 처음 보낸 프레임부터 지난 ms(벽시계), 캐릭터 ID 0, 몸 분절 23, 소품 0, 손가락 0이다. 뼈대
패킷은 없다.

**분절 매핑(BVH 관절 → MVN 분절, 13쪽 표 1):** Hips → Pelvis, Spine → L3, Chest → T8, Neck → Neck,
Head → Head, Shoulder/UpperArm/LowerArm/Hand_R → RightShoulder/RightUpperArm/RightForeArm/RightHand,
UpperLeg/LowerLeg/Foot/Toes_R → RightUpperLeg/RightLowerLeg/RightFoot/RightToe, 왼쪽(_L)도 같다. 클립에 없는
L5와 T12는 가장 가까운 이은 조상(L5 ← Pelvis, T12 ← L3)의 방향을 그대로 쓰고, 위치는 위아래 분절 원점의
가운데(L5: Pelvis와 L3, T12: L3와 T8)다. 원점에 고정된 joint_Root는 잇지 않는다.

**방향:** 분절 방향은 전역 값이고, 명세대로 T자세에서 모든 분절이 identity다(10쪽 메시지 13). 각 관절의
T자세 세계 회전(T)은 로컬 X, Y축이 T자세에서 향하는 방향으로 정한다. 이 표는 Unity BVH 어댑터의 매핑표
(BvhUdpMotionSource.BoneMap, ARCHITECTURE.md "BVH 어댑터" 정규화)와 같은 값이다. 분절 방향은 BVH 좌표계에서
`세계 회전 × T⁻¹`을 구한 뒤 축을 바꾼 것이다.

**축 가정:** BVH는 오른손, Y 위, cm이고 연기자가 +Z를 보며 왼쪽이 +X다. MVN 메시지 02는 오른손, Z 위,
cm다(4쪽, 9쪽). 명세에 identity 자세의 정면이 없어서 관례대로 정면 +X, 왼쪽 +Y, 위 +Z로 가정한다. 그러면
MVN (x, y, z) = BVH (z, x, y)이고 회전 없이 축만 돌린 것이다(행렬식 +1). 위치와 쿼터니언 벡터부에 같은
치환을 쓴다. 쿼터니언은 (re, i, j, k) 순서로 쓴다.

**위치:** 각 분절 원점은 그 관절의 세계 위치(cm)다. 프레임의 루트 위치(이동 관절, 이 클립에서는 Hips)에서
관절 기준 오프셋과 프레임 회전으로 내려가 구한다. Unity BVH 어댑터가 쓰는 값과 같은 정보만 쓴다.

**가림:** 가림 결함은 관절 신뢰도를 0으로 만든다. MVN 형식에는 신뢰도 칸이 없어서, 방향을 가져오는 관절의
신뢰도가 0(바이트로 0)인 분절을 데이터그램에서 뺀다. 항목 수와 페이로드 크기가 그만큼 준다(명세는 없는
항목을 건너뛴다, 7쪽 2.5.1). 다른 분절의 값은 그대로다. 떨림은 BVH 관절 회전에 들어가므로 분절 방향에도
그대로 나타난다.
"""

import math

import bvh_reader
import bvh_udp_sender
import joint_stream
import mvn_stream

# MVN 분절 번호 순서(mvn_stream.SEGMENT_NAMES)마다 방향을 가져오는 BVH 관절. None은 클립에 없는 분절이다.
SEGMENT_JOINTS = (
    "Hips", None, "Spine", None, "Chest", "Neck", "Head",
    "Shoulder_R", "UpperArm_R", "LowerArm_R", "Hand_R",
    "Shoulder_L", "UpperArm_L", "LowerArm_L", "Hand_L",
    "UpperLeg_R", "LowerLeg_R", "Foot_R", "Toes_R",
    "UpperLeg_L", "LowerLeg_L", "Foot_L", "Toes_L",
)
# 클립에 없는 분절: (방향을 그대로 쓰는 조상 분절, 위치의 가운데를 잡는 위아래 분절)
UNMAPPED = {
    1: (0, (0, 2)),  # L5: Pelvis 방향, Pelvis와 L3의 가운데
    3: (2, (2, 4)),  # T12: L3 방향, L3와 T8의 가운데
}

# T자세의 관절 로컬 X, Y축이 향하는 세계 방향(BVH 좌표계: 위 +Y, 연기자의 왼쪽 +X, 정면 +Z).
# Unity BvhUdpMotionSource.BoneMap과 같은 값이다.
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


def _conjugate(q):
    return (-q[0], -q[1], -q[2], q[3])


def to_mvn_position(p):
    """BVH 위치(cm) → MVN 위치(cm). 정면 +X, 왼쪽 +Y, 위 +Z."""
    return (p[2], p[0], p[1])


def to_mvn_orientation(q):
    """BVH 회전 (x, y, z, w) → MVN 메시지 02 방향 (re, i, j, k)."""
    return (q[3], q[2], q[0], q[1])


class SkeletonMap:
    """한 뼈대(ClipStream)의 관절을 MVN 분절에 잇는 표."""

    def __init__(self, joints, motion_root):
        """joints: joint_stream.Joint 목록(이름, 부모, 기준 오프셋). motion_root: 루트 위치가 가리키는 관절."""
        self.joints = joints
        self.motion_root = motion_root
        by_name = {j.name: i for i, j in enumerate(joints)}
        missing = [n for n in SEGMENT_JOINTS if n is not None and n not in by_name]
        if missing:
            raise ValueError(f"skeleton has no joint for MVN segments: {missing}")
        self.segment_joints = [by_name[n] if n else None for n in SEGMENT_JOINTS]
        self.t_pose_inverse = {
            by_name[n]: _conjugate(t_pose_rotation(n)) for n in SEGMENT_JOINTS if n
        }
        # 루트 위치에서 기준 오프셋으로 내려가 위치를 구하므로, 이은 관절은 이동 관절 아래에 있어야 한다
        below = {motion_root}
        for i, joint in enumerate(joints):
            if joint.parent in below:
                below.add(i)
        outside = [joints[i].name for i in self.t_pose_inverse if i not in below]
        if outside:
            raise ValueError(f"mapped joints not under motion root {joints[motion_root].name}: {outside}")
        self._below = below

    @classmethod
    def for_stream(cls, stream):
        return cls(stream.skeleton.joints, stream.motion_root)

    def segments(self, frame):
        """프레임 하나 → 보낼 mvn_stream.Segment 목록(분절 번호 순서). 신뢰도 0인 분절은 뺀다."""
        n = len(self.joints)
        world = [bvh_reader.IDENTITY] * n
        position = [None] * n
        for i, joint in enumerate(self.joints):
            parent = world[joint.parent] if joint.parent >= 0 else bvh_reader.IDENTITY
            world[i] = bvh_reader.quat_mul(parent, frame.rotations[i])
            if i == self.motion_root:
                position[i] = tuple(frame.root_position)
            elif i in self._below:
                p = position[joint.parent]
                d = bvh_reader.quat_rotate(world[joint.parent], joint.offset)
                position[i] = (p[0] + d[0], p[1] + d[1], p[2] + d[2])
        confidences = frame.confidences or [1.0] * n

        orientations = [None] * mvn_stream.BODY_SEGMENTS
        positions = [None] * mvn_stream.BODY_SEGMENTS
        visible = [True] * mvn_stream.BODY_SEGMENTS
        for k, j in enumerate(self.segment_joints):
            if j is None:
                continue
            q = bvh_reader.quat_mul(world[j], self.t_pose_inverse[j])
            orientations[k] = to_mvn_orientation(_normalized(q))
            positions[k] = to_mvn_position(position[j])
            visible[k] = joint_stream.encode_confidence(confidences[j]) > 0
        for k, (source, (a, b)) in UNMAPPED.items():
            orientations[k] = orientations[source]
            positions[k] = tuple((positions[a][c] + positions[b][c]) * 0.5 for c in range(3))
            visible[k] = visible[source]
        return [
            mvn_stream.Segment(k + 1, positions[k], orientations[k])
            for k in range(mvn_stream.BODY_SEGMENTS)
            if visible[k]
        ]


def _normalized(q):
    s = math.sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3])
    return (q[0] / s, q[1] / s, q[2] / s, q[3] / s)


class MvnEncoder:
    """Sender의 encode_frame 자리에 넣는 인코더. joint_stream.Frame → 메시지 02 데이터그램."""

    def __init__(self, streams, character_id=0):
        self.maps = {s.skeleton.skeleton_id: SkeletonMap.for_stream(s) for s in streams}
        self.character_id = character_id
        self._first_t0 = None

    def encode(self, frame, time_ms):
        segments = self.maps[frame.skeleton_id].segments(frame)
        return mvn_stream.encode(frame.sequence, time_ms, segments, self.character_id)

    def __call__(self, frame):
        # 시각: 처음 보낸 프레임부터 지난 ms. Sender가 보내기 직전에 찍은 t0(벽시계 µs)를 쓴다
        if self._first_t0 is None:
            self._first_t0 = frame.t0_micros
        return self.encode(frame, max(0, frame.t0_micros - self._first_t0) // 1000)


def mvn_encoders(playlist):
    return {"encode_frame": MvnEncoder(playlist.streams), "encode_skeleton": None}


def main(argv=None):
    bvh_udp_sender.run_cli(argv, __doc__, mvn_stream.DEFAULT_PORT, mvn_encoders, source_id_option=False)


if __name__ == "__main__":
    main()
