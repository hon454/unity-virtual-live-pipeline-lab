"""녹화된 BVH를 VMC Performer처럼 OSC(UDP)로 보낸다.

장비와 도구 없이 VMC 입력 어댑터를 붙이고 같은 결함을 넣어 보기 위한 송신기다. 일정, 클립 잇기, 결함 단계,
--control-port 제어는 BVH 송신기(bvh_udp_sender.py)의 Sender를 그대로 쓰고, 결함 단계를 지난 프레임을
데이터그램 목록으로 바꾸는 인코더만 VmcEncoder로 바꾼다(이슈 #20 결정 1 "가"). 그래서 같은 클립, 시드, 결함
옵션이면 결함 구간과 결함 로그가 BVH 송신기와 같다. OSC 쓰기는 vmc_osc.py에 있다.

    python3 Tools/vmc_udp_sender.py                       # 기본 두 클립, 127.0.0.1:39539
    python3 Tools/vmc_udp_sender.py --seed 24 --control-port 39602 --fault-log Logs/vmc-faults.jsonl

**프레임마다 보내는 메시지(이 순서):** `/VMC/Ext/OK 1`, `/VMC/Ext/T`(이 송신기가 처음 보낸 프레임부터 지난 초,
벽시계), `/VMC/Ext/Root/Pos "root"`(원점, identity, 인자 8개), 이은 뼈마다 `/VMC/Ext/Bone/Pos`(이름, 위치 3,
쿼터니언 x y z w). 이 메시지들을 OSC 번들(시각 태그 1 = 바로)에 순서대로 담고, 번들 하나가 1500바이트를 넘지
않게 나눈다. 이 클립(뼈 21개)은 번들 2개다. 프레임 번호와 프레임 끝 표시는 VMC에 없다. 뼈대 패킷도 없다.

**뼈 매핑(BVH 관절 → `HumanBodyBones` 이름):** Hips, Spine, Chest, Neck, Head는 같은 이름이고,
Shoulder/UpperArm/LowerArm/Hand_L → LeftShoulder/LeftUpperArm/LeftLowerArm/LeftHand,
UpperLeg/LowerLeg/Foot/Toes_L → LeftUpperLeg/LeftLowerLeg/LeftFoot/LeftToes, 오른쪽(_R → Right…)도 같다.
Unity BVH 어댑터의 매핑표와 같다. 원점에 고정된 joint_Root는 잇지 않는다. 뼈는 `HumanBodyBones` 번호 순서로 보낸다.

**회전:** Unity 좌표계의 정규화 로컬 회전이다. 정규화 세계 회전은 BVH 좌표계에서 `세계 회전 × T자세 회전⁻¹`
(T자세 표는 humanoid_pose.py, MVN 송신기와 같은 값)이고 T자세에서 모든 뼈가 identity다. 로컬 회전은 휴머노이드
부모(가장 가까운 이은 조상, Hips는 루트) 정규화 세계 회전에 대한 상대값이다. Unity BVH 어댑터의 정규화와 같다.

**축 가정:** VMC 명세에는 좌표계가 없다. 값이 Unity `Transform`의 로컬 값이라 Unity 좌표계(왼손, Y 위, 미터,
정면 +Z, 왼쪽 -X)로 본다. BVH는 오른손, Y 위, cm이고 연기자가 +Z를 보며 왼쪽이 +X라서 X만 뒤집는다.
위치 (x, y, z)는 (-x, y, z) / 100, 회전 (x, y, z, w)는 (x, -y, -z, w)다(Unity BVH 어댑터와 같다).

**위치:** Hips의 `Bone/Pos`는 Hips의 세계 위치(미터)다(루트가 원점, identity라 로컬과 같다). 다른 뼈는 휴머노이드
부모의 정규화 세계 회전 기준 로컬 위치(미터)다. 위치는 프레임의 루트 위치(이동 관절)에서 기준 오프셋과 프레임
회전으로 내려가 구한다.

**가림:** VMC에는 신뢰도가 없어서, 신뢰도가 0(바이트로 0)인 관절의 `Bone/Pos`를 빼서 나타낸다. 다른 뼈의 값과
`Root/Pos`는 그대로다. 떨림은 BVH 관절 회전에 들어가므로 뼈 회전에도 그대로 나타난다.
"""

import bvh_reader
import bvh_udp_sender
import humanoid_pose
import joint_stream
import vmc_osc

DEFAULT_PORT = 39539  # VMC Marionette가 받는 기본 포트

# HumanBodyBones 번호 순서로 (VMC 뼈 이름, BVH 관절)
BONES = (
    ("Hips", "Hips"),
    ("LeftUpperLeg", "UpperLeg_L"), ("RightUpperLeg", "UpperLeg_R"),
    ("LeftLowerLeg", "LowerLeg_L"), ("RightLowerLeg", "LowerLeg_R"),
    ("LeftFoot", "Foot_L"), ("RightFoot", "Foot_R"),
    ("Spine", "Spine"), ("Chest", "Chest"), ("Neck", "Neck"), ("Head", "Head"),
    ("LeftShoulder", "Shoulder_L"), ("RightShoulder", "Shoulder_R"),
    ("LeftUpperArm", "UpperArm_L"), ("RightUpperArm", "UpperArm_R"),
    ("LeftLowerArm", "LowerArm_L"), ("RightLowerArm", "LowerArm_R"),
    ("LeftHand", "Hand_L"), ("RightHand", "Hand_R"),
    ("LeftToes", "Toes_L"), ("RightToes", "Toes_R"),
)

ADDRESS_OK = "/VMC/Ext/OK"
ADDRESS_TIME = "/VMC/Ext/T"
ADDRESS_ROOT = "/VMC/Ext/Root/Pos"
ADDRESS_BONE = "/VMC/Ext/Bone/Pos"
ROOT_NAME = "root"


def to_unity_position(p):
    """BVH 위치(cm) → Unity 위치(m)."""
    return (-p[0] / 100.0, p[1] / 100.0, p[2] / 100.0)


def to_unity_rotation(q):
    """BVH 회전 (x, y, z, w) → Unity 회전 (x, y, z, w). X 뒤집기."""
    return (q[0], -q[1], -q[2], q[3])


class Bone:
    __slots__ = ("name", "position", "rotation")

    def __init__(self, name, position, rotation):
        self.name = name
        self.position = position  # Unity, m
        self.rotation = rotation  # Unity (x, y, z, w)

    def __repr__(self):
        return f"Bone({self.name!r}, {self.position}, {self.rotation})"


class SkeletonMap:
    """한 뼈대(ClipStream)의 관절을 VMC 뼈에 잇는 표."""

    def __init__(self, joints, motion_root):
        by_name = {j.name: i for i, j in enumerate(joints)}
        missing = [bvh for _, bvh in BONES if bvh not in by_name]
        if missing:
            raise ValueError(f"skeleton has no joint for VMC bones: {missing}")
        self.joints = joints
        self.bone_joints = [by_name[bvh] for _, bvh in BONES]
        mapped = set(self.bone_joints)
        # 휴머노이드 부모: 가장 가까운 이은 조상 관절(없으면 None = 루트)
        self.parents = []
        for j in self.bone_joints:
            p = joints[j].parent
            while p >= 0 and p not in mapped:
                p = joints[p].parent
            self.parents.append(p if p >= 0 else None)
        self.t_pose_inverse = {
            by_name[bvh]: humanoid_pose.conjugate(humanoid_pose.t_pose_rotation(bvh)) for _, bvh in BONES
        }
        self._pose = humanoid_pose.WorldPose(joints, motion_root, self.bone_joints)

    @classmethod
    def for_stream(cls, stream):
        return cls(stream.skeleton.joints, stream.motion_root)

    def bones(self, frame):
        """프레임 하나 → 보낼 Bone 목록(HumanBodyBones 순서). 신뢰도 0인 관절의 뼈는 뺀다."""
        world, position = self._pose.compute(frame)
        confidences = frame.confidences or [1.0] * len(self.joints)
        normalized = {}
        unity_position = {}
        for j in self.bone_joints:
            q = bvh_reader.quat_mul(world[j], self.t_pose_inverse[j])
            normalized[j] = to_unity_rotation(humanoid_pose.normalized(q))
            unity_position[j] = to_unity_position(position[j])
        out = []
        for (name, _), j, parent in zip(BONES, self.bone_joints, self.parents):
            if joint_stream.encode_confidence(confidences[j]) == 0:
                continue
            if parent is None:
                rotation = normalized[j]
                local_position = unity_position[j]
            else:
                inverse = humanoid_pose.conjugate(normalized[parent])
                rotation = humanoid_pose.normalized(bvh_reader.quat_mul(inverse, normalized[j]))
                d = tuple(unity_position[j][c] - unity_position[parent][c] for c in range(3))
                local_position = bvh_reader.quat_rotate(inverse, d)
            out.append(Bone(name, local_position, rotation))
        return out


def frame_messages(bones, seconds):
    """한 프레임의 OSC 메시지 목록(보내는 순서)."""
    messages = [
        vmc_osc.encode_message(ADDRESS_OK, 1),
        vmc_osc.encode_message(ADDRESS_TIME, float(seconds)),
        vmc_osc.encode_message(ADDRESS_ROOT, ROOT_NAME, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 1.0),
    ]
    for b in bones:
        messages.append(vmc_osc.encode_message(
            ADDRESS_BONE, b.name, *(float(v) for v in b.position), *(float(v) for v in b.rotation)))
    return messages


class VmcEncoder:
    """Sender의 encode_frame 자리에 넣는 인코더. joint_stream.Frame → OSC 번들 데이터그램 목록."""

    def __init__(self, streams, limit=vmc_osc.MAX_DATAGRAM):
        self.maps = {s.skeleton.skeleton_id: SkeletonMap.for_stream(s) for s in streams}
        self.limit = limit
        self._first_t0 = None

    def encode(self, frame, seconds):
        bones = self.maps[frame.skeleton_id].bones(frame)
        return vmc_osc.pack_bundles(frame_messages(bones, seconds), self.limit)

    def __call__(self, frame):
        # 시각: 처음 보낸 프레임부터 지난 초. Sender가 보내기 직전에 찍은 t0(벽시계 µs)를 쓴다
        if self._first_t0 is None:
            self._first_t0 = frame.t0_micros
        return self.encode(frame, max(0, frame.t0_micros - self._first_t0) / 1e6)


def vmc_encoders(playlist):
    return {"encode_frame": VmcEncoder(playlist.streams), "encode_skeleton": None}


def main(argv=None):
    bvh_udp_sender.run_cli(argv, __doc__, DEFAULT_PORT, vmc_encoders, source_id_option=False)


if __name__ == "__main__":
    main()
