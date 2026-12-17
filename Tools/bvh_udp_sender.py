"""녹화된 BVH를 실시간 스트림처럼 UDP(joint stream)로 보낸다.

BVH 원본 뼈대를 파일의 좌표계와 단위 그대로 보낸다. 오일러 각은 쿼터니언으로만 바꾸고,
휴머노이드 매핑과 좌표계 변환은 Unity 어댑터가 한다(ADR-0001). 뼈대 패킷은 시작할 때,
클립의 뼈대가 바뀔 때, 그 뒤 1초마다 보낸다. 프레임 패킷은 원본 프레임 레이트(재생 속도를
곱한 값)에 맞춰 매 프레임 보내고, 보내기 직전에 송신 시각 t0(이 기기 벽시계, 마이크로초)을
싣는다. 클립 목록 끝에 닿으면 처음부터 다시 재생한다.

바퀴가 돌거나 다음 클립으로 넘어갈 때 루트 위치는 잇지 않는다. 새 클립의 첫 프레임은 클립 본래 자리에서
시작해, 받는 무대가 그 한 프레임의 엉덩이 점프를 보고 카메라를 컷한다(#205). 몸의 수평 방향(Hips yaw)은
잇는다: 새 클립의 첫 프레임은 직전 프레임 방향에서 시작하고, 그 차이는 짧은 시간에 걸쳐 0으로 줄어 클립
본래 방향으로 돌아간다(Playlist 참고). --root-blend를 주면 #205 전처럼 루트 수평 위치(x, z)도 직전 자리에서
이어 천천히 클립 자리로 되돌린다. 높이(y)는 늘 클립 값 그대로다. 관절 회전(자세)도 같은 방식으로
잇는다: 새 클립 첫 프레임은 직전에 보낸 자세 그대로이고, 관절마다의 차이가 짧은 시간에 걸쳐 0으로 줄어
클립 자세로 돌아간다.

    python3 Tools/bvh_udp_sender.py                                   # 기본 두 클립, 127.0.0.1:39600
    python3 Tools/bvh_udp_sender.py --clip MotionData/BandaiNamco/dataset-1_dance-short_normal_001.bvh \\
        --host 127.0.0.1 --port 39600 --speed 1.0 --duration 10

결함 주입(M2)은 Sender(stages=[...])에 결함 단계를 끼워 넣는다. 단계는 프레임 하나를 받아
보낼 프레임 목록(0개 이상)을 돌려주는 호출 가능 객체다(PassThrough, sender_faults 참고).
기본은 결함 없음이다. 결함을 넣으면 구간마다 JSON 한 줄을 표준 출력(앞에 "fault ")과
--fault-log 파일에 쓴다.

    python3 Tools/bvh_udp_sender.py --seed 7 --fault-dropout 0.05:0.5 \\
        --fault-occlusion left-arm:0.1:1.0 --fault-jitter all:2 --fault-log Logs/faults.jsonl

--start N은 시퀀스 0..N-1을 보내지 않고 바로 만들어 버린 뒤(결함 단계도 그대로 돈다) N부터 실시간으로
보낸다. 그래서 같은 시드와 결함 옵션이면 시퀀스마다 프레임과 결함 위치가 처음부터 보낸 것과 같다
(make_fault_recordings.py의 녹화 구간과 같은 구간을 실시간으로 보낼 때 쓴다). 건너뛴 구간의 결함도
결함 로그에 남는다. --frames N은 프레임 N개를 보내고 끝낸다(끊김으로 빠진 시퀀스도 하나로 센다).

--control-port P를 주면 실행 중에 127.0.0.1:P(UDP)로 결함 종류별 켜기·끄기를 받는다(sender_control.py,
운영자 콘솔이 쓴다). 그때는 명령줄에서 주지 않은 종류도 기본 세기로 만들어 꺼 둔 채 시작한다.

    python3 Tools/bvh_udp_sender.py --seed 24 --control-port 39601 --fault-log Logs/faults.jsonl
"""

import argparse
import math
import socket
import sys
import time
from pathlib import Path

import bvh_reader
import joint_stream
import sender_control
import sender_faults

ROOT = Path(__file__).resolve().parent.parent
DEFAULT_CLIPS = [
    ROOT / "MotionData" / "BandaiNamco" / "dataset-1_dance-short_normal_001.bvh",
    ROOT / "MotionData" / "BandaiNamco" / "dataset-1_dance-long_normal_001.bvh",
]
DEFAULT_SOURCE_ID = "bvh-recorded"
SKELETON_INTERVAL = 1.0  # 초
SKELETON_SLACK = 0.001  # 30 fps에서 30 x 0.0333333 = 0.999999초도 1초로 친다
EPSILON = 1e-6  # 시각을 float로 더해 생기는 오차를 덮는다
MAX_LAG = 0.25  # 이만큼 넘게 밀리면 몰아 보내지 않고 일정을 다시 잡는다
# macOS의 sleep은 타이머 합치기 때문에 수 ms 늦게 깬다. 예정 시각 직전 margin만큼은 sleep 대신
# 시계를 돌며 기다린다. margin은 최근에 잰 sleep 지연을 따라가고 SPIN~MAX_SPIN 안에 있다.
SPIN = 0.001
MAX_SPIN = 0.012  # 시계를 돌며 기다리는 margin의 상한
# 바퀴 경계에서 이어 붙인 수평 위치 차이를 클립 본래 자리로 되돌리는 보간. root_blend(--root-blend)를 켤 때만
# 쓴다. 기본은 잇지 않는다(#205): 긴 클립 끝에서 짧은 클립 처음으로 넘어갈 때 2.7 m를 6.8초 동안 미끄러졌다.
# smoothstep의 가장 빠른 속도는 평균의 1.5배다. 이 속도가 ROOT_BLEND_SPEED를 넘지 않게 길이를 잡는다.
ROOT_BLEND_SPEED = 60.0  # 클립 단위/초. 반다이남코 클립은 센티미터라 0.6 m/s
ROOT_BLEND_MIN = 1.0  # 초
# 바퀴 경계에서 이어 붙인 Hips 수평 방향(yaw) 차이를 클립 방향으로 되돌리는 보간. 위와 같은 smoothstep이고
# 가장 빠른 각속도가 YAW_BLEND_SPEED를 넘지 않는다. 기본 클립에서 Hips가 스스로 도는 각속도의 중앙값
# (17~37 °/s)보다 느리게 잡아, 되돌림이 춤 안의 작은 몸 돌림에 묻히게 한다. 180°를 되돌려도 9초다.
YAW_BLEND_SPEED = 30.0  # 도/초
YAW_BLEND_MIN = 1.0  # 초
# 바퀴 경계에서 이어 붙인 관절 회전(자세) 차이를 클립 자세로 되돌리는 보간. 위와 같은 smoothstep이고, 가장
# 많이 다른 관절의 되돌림 각속도가 POSE_BLEND_SPEED를 넘지 않는다. 기본 클립 경계의 차이는 관절당 최대
# 110~126°이고, 클립 안에서 가장 많이 움직인 관절의 한 프레임 회전은 중앙값 7~13°, 최대 33~49°다. 그런데
# 기본 클립은 끝과 처음에 거의 멈춰 있어(한 프레임 1° 아래) 경계 앞뒤에서는 되돌림이 그대로 보인다.
# 180 °/s면 1초 남짓에 걸쳐 한 프레임에 많아야 6° 남짓 돌아, 춤 안의 보통 동작보다 느리게 넘어간다.
POSE_BLEND_SPEED = 180.0  # 도/초
POSE_BLEND_MIN = 0.5  # 초
UP = (0.0, 1.0, 0.0)  # BVH 좌표계의 위(Y)


class ClipStream:
    """BVH 클립 하나를 joint stream 뼈대와 프레임 내용으로 바꾼다."""

    def __init__(self, clip, source_id):
        self.clip = clip
        self.source_id = source_id
        joints = [joint_stream.Joint(j.name, j.parent, j.offset) for j in clip.joints]
        self.skeleton = joint_stream.Skeleton(
            source_id, joint_stream.skeleton_id_for(joints), joints
        )
        # 몸의 이동을 싣는 관절. 프레임의 루트 위치는 이 관절의 세계 위치다.
        self.motion_root = bvh_reader.motion_root_index(clip)
        # 위치 채널이 움직이지 않는 클립은 이어 붙이지 않는다. 받는 쪽이 원점 고정 루트로 알아보는
        # 값(ARCHITECTURE.md "루트 위치")을 바꾸지 않기 위해서다.
        self.moves = _position_moves(clip, self.motion_root)

    @property
    def frame_count(self):
        return self.clip.frame_count

    @property
    def frame_time(self):
        return self.clip.frame_time

    def pose(self, index):
        """프레임 index의 (루트 위치, 관절별 로컬 회전)을 BVH 좌표계 그대로 돌려준다."""
        frame = self.clip.frames[index]
        rotations = [bvh_reader.joint_local(j, frame)[1] for j in self.clip.joints]
        root = bvh_reader.world_position(self.clip, frame, self.motion_root)
        return root, rotations

    def parent_rotation(self, rotations):
        """이동 관절의 부모까지 쌓인 세계 회전. rotations는 pose()가 돌려준 로컬 회전이다."""
        chain = []
        i = self.clip.joints[self.motion_root].parent
        while i >= 0:
            chain.append(i)
            i = self.clip.joints[i].parent
        rotation = bvh_reader.IDENTITY
        for i in reversed(chain):
            rotation = bvh_reader.quat_mul(rotation, rotations[i])
        return rotation

    def root_rotation(self, rotations):
        """이동 관절(Hips)의 세계 회전."""
        return bvh_reader.quat_mul(self.parent_rotation(rotations), rotations[self.motion_root])


def _position_moves(clip, index):
    joint = clip.joints[index]
    cols = [joint.channel_start + k for k, c in enumerate(joint.channels)
            if c in bvh_reader.POSITION_CHANNELS]
    first = clip.frames[0]
    return any(abs(frame[col] - first[col]) > 1e-3 for frame in clip.frames for col in cols)


def _inverse(q):
    return (-q[0], -q[1], -q[2], q[3])


def yaw_degrees(q):
    """회전 q의 수평 방향 성분(위 축 둘레 비틀림 각, 도). -180~180으로 감는다.

    swing-twist 분해의 twist다. 거의 똑바로 선 두 자세 사이의 회전(a · b⁻¹)에 쓰면 몸이 수평으로
    얼마나 돌았는지가 된다.
    """
    return _wrap(math.degrees(2.0 * math.atan2(q[1], q[3])))


def angle_degrees(q):
    """회전 q의 회전각(도, 0~180)."""
    return math.degrees(2.0 * math.acos(min(1.0, abs(q[3]))))


def _scale(q, w):
    """회전 q를 같은 축으로 w배만 돈 회전. w=1이면 q, 0이면 항등(짧은 쪽으로 돈다)."""
    if q[3] < 0.0:
        q = (-q[0], -q[1], -q[2], -q[3])
    s = math.sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2])
    if s < 1e-12:
        return bvh_reader.IDENTITY
    half = math.atan2(s, q[3]) * w
    k = math.sin(half) / s
    return (q[0] * k, q[1] * k, q[2] * k, math.cos(half))


def _wrap(degrees):
    return (degrees + 180.0) % 360.0 - 180.0


def _smoothstep(t):
    t = min(1.0, max(0.0, t))
    return t * t * (3.0 - 2.0 * t)


class Playlist:
    """클립을 순서대로 잇고 끝에 닿으면 처음으로 돌아간다.

    경계(한 바퀴가 끝나거나 다음 클립으로 넘어갈 때)에서 Hips의 수평 방향과 자세를 잇는다. 루트 위치는 기본으로
    잇지 않아, 새 클립의 첫 프레임 루트는 클립 값 그대로다(#205, 받는 무대가 그 점프에서 카메라를 컷한다).

    - 위치(root_blend=True일 때만, #205 전 동작): 새 클립의 첫 프레임에 "직전에 보낸 루트 - 새 클립 첫 루트"만큼의
      수평 오프셋을 더하고, 이 오프셋을 smoothstep으로 0까지 줄인다.
    - 방향: "직전에 보낸 Hips 세계 회전 · 새 클립 첫 Hips 세계 회전⁻¹"의 yaw(ψ)만큼 Hips를 세계 위 축
      둘레로 돌리고, ψ를 smoothstep으로 0까지 줄인다. 세계 쪽에서 yaw만 곱하므로 기울기는 클립 값이다.
      되돌아가는 동안 루트 경로도 새 클립 첫 루트를 중심으로 같은 ψ만큼 돌려, 발 아래 경로가 몸 방향과
      맞게 한다.
    - 자세: 관절마다 "직전에 보낸 로컬 회전 · 새 클립 첫 로컬 회전⁻¹"(D)을 클립 로컬 회전 앞에 곱하고,
      D를 smoothstep으로 항등까지 줄인다(같은 축으로 덜 돈다). 새 클립의 움직임은 처음부터 그대로 흐르고
      그 위에 얹힌 차이만 줄어든다. Hips는 세계 회전에서 같은 일을 하되, 차이에서 위 축 둘레 비틀림(ψ)을
      뺀 기울기 성분(swing)만 줄인다. 비틀림은 위의 방향 잇기가 맡으므로 Hips yaw는 방향 잇기 결과 그대로다.
      이동 관절의 조상(맨 위 고정 관절)은 루트 위치를 정하므로 건드리지 않는다. 관절은 이름으로 맞춘다.

    보간이 끝나면 클립 위치와 방향과 자세 그대로다. 그래서 루트는 늘 클립 본래 경로 근처에만 있어서, 오래
    돌려도 무대 밖으로 나가지 않는다. 결함 단계는 pose() 뒤에서 프레임을 바꾸므로 이 상태에 닿지 않는다.
    """

    def __init__(self, streams, blend_speed=ROOT_BLEND_SPEED, blend_min=ROOT_BLEND_MIN,
                 yaw_speed=YAW_BLEND_SPEED, yaw_min=YAW_BLEND_MIN,
                 pose_speed=POSE_BLEND_SPEED, pose_min=POSE_BLEND_MIN, pose_blend=True, root_blend=False):
        if not streams:
            raise ValueError("at least one clip")
        if blend_speed <= 0:
            raise ValueError("blend_speed must be positive")
        if yaw_speed <= 0:
            raise ValueError("yaw_speed must be positive")
        if pose_speed <= 0:
            raise ValueError("pose_speed must be positive")
        self.streams = streams
        self.clip_index = 0
        self.frame_index = 0
        self.blend_speed = blend_speed
        self.blend_min = blend_min
        self.root_blend = root_blend  # True면 루트 수평 위치를 잇는다(#205 전 동작, 비교용)
        self.yaw_speed = yaw_speed
        self.yaw_min = yaw_min
        self._offset = (0.0, 0.0)  # 보간을 시작할 때의 수평 오프셋(x, z)
        self._blend_frames = 0  # 보간 길이(프레임). 0이면 보간하지 않는다
        self._blend_index = 0
        self._yaw = 0.0  # 보간을 시작할 때의 yaw 차이(도)
        self._yaw_frames = 0
        self._yaw_index = 0
        self._pivot = (0.0, 0.0, 0.0)  # 루트 경로를 돌리는 중심(새 클립 첫 루트)
        self._last_root = None  # 직전에 pose()가 돌려준 루트 위치
        self._last_rotation = None  # 직전에 pose()가 돌려준 Hips 세계 회전
        self.pose_speed = pose_speed
        self.pose_min = pose_min
        self.pose_blend = pose_blend  # False면 자세는 잇지 않는다(#75 이전 동작, 비교용)
        self._pose_deltas = {}  # 관절 번호 -> 보간을 시작할 때의 차이 D. 이동 관절은 세계 쪽 기울기 차이
        self._pose_frames = 0
        self._pose_index = 0
        self._last_pose = None  # 직전에 pose()가 돌려준 {관절 이름: 로컬 회전}

    @property
    def current(self):
        return self.streams[self.clip_index]

    def root_offset(self):
        """지금 프레임에 더하는 수평 오프셋(x, z)."""
        if self._blend_index >= self._blend_frames:
            return 0.0, 0.0
        w = 1.0 - _smoothstep(self._blend_index / self._blend_frames)
        return self._offset[0] * w, self._offset[1] * w

    def yaw_offset(self):
        """지금 프레임에 Hips에 더하는 수평 회전(도, 위 축 둘레)."""
        if self._yaw_index >= self._yaw_frames:
            return 0.0
        return self._yaw * (1.0 - _smoothstep(self._yaw_index / self._yaw_frames))

    def pose_weight(self):
        """지금 프레임에 남기는 자세 차이의 비율(1이면 직전에 보낸 자세, 0이면 클립 자세)."""
        if self._pose_index >= self._pose_frames:
            return 0.0
        return 1.0 - _smoothstep(self._pose_index / self._pose_frames)

    def pose(self):
        """지금 프레임의 (루트 위치, 관절별 로컬 회전). 이어 붙인 오프셋, yaw, 자세 차이가 들어 있다."""
        stream = self.current
        root, rotations = stream.pose(self.frame_index)
        yaw = self.yaw_offset()
        weight = self.pose_weight()
        m = stream.motion_root
        swing = None
        if weight > 0.0:
            for i, delta in self._pose_deltas.items():
                if i == m:
                    swing = _scale(delta, weight)
                else:
                    rotations[i] = bvh_reader.quat_mul(_scale(delta, weight), rotations[i])
        if yaw != 0.0 or swing is not None:
            turn = bvh_reader.quat_axis_angle(UP, yaw)
            parent = stream.parent_rotation(rotations)
            # 세계 회전 P·L 앞에 turn을, 그 앞에 Hips 기울기 차이를 곱한다: 로컬은 P⁻¹·S·turn·P·L.
            # S는 위 축 성분이 없는 회전이라 turn이 정한 yaw를 바꾸지 않는다
            world = bvh_reader.quat_mul(turn, bvh_reader.quat_mul(parent, rotations[m]))
            if swing is not None:
                world = bvh_reader.quat_mul(swing, world)
            rotations[m] = bvh_reader.quat_mul(_inverse(parent), world)
            if yaw != 0.0 and stream.moves:
                p = self._pivot
                d = bvh_reader.quat_rotate(turn, (root[0] - p[0], 0.0, root[2] - p[2]))
                root = (p[0] + d[0], root[1], p[2] + d[2])
        dx, dz = self.root_offset()
        root = (root[0] + dx, root[1], root[2] + dz)
        self._last_root = root
        self._last_rotation = stream.root_rotation(rotations)
        self._last_pose = {j.name: r for j, r in zip(stream.clip.joints, rotations)}
        return root, rotations

    def advance(self):
        self.frame_index += 1
        self._blend_index += 1
        self._yaw_index += 1
        self._pose_index += 1
        if self.frame_index >= self.current.frame_count:
            self.frame_index = 0
            self.clip_index = (self.clip_index + 1) % len(self.streams)
            self._start_blend()
            self._start_yaw()
            self._start_pose()

    def _start_blend(self):
        self._blend_frames = 0
        self._blend_index = 0
        stream = self.current
        if not self.root_blend or self._last_root is None or not stream.moves:
            return
        first = stream.pose(0)[0]
        dx = self._last_root[0] - first[0]
        dz = self._last_root[2] - first[2]
        distance = (dx * dx + dz * dz) ** 0.5
        if distance < 1e-6:
            return
        seconds = max(self.blend_min, 1.5 * distance / self.blend_speed)
        self._offset = (dx, dz)
        # 한 바퀴 안에 끝나게 자른다. 그래야 다음 경계의 오프셋이 쌓이지 않는다
        self._blend_frames = min(stream.frame_count, max(1, round(seconds / stream.frame_time)))

    def _start_yaw(self):
        self._yaw_frames = 0
        self._yaw_index = 0
        stream = self.current
        if self._last_rotation is None:
            return
        first_root, first_rotations = stream.pose(0)
        first = stream.root_rotation(first_rotations)
        yaw = yaw_degrees(bvh_reader.quat_mul(self._last_rotation, _inverse(first)))
        if abs(yaw) < 1e-6:
            return
        self._yaw = yaw
        self._pivot = first_root
        # 바퀴보다 길어도 자르지 않는다. 다음 경계는 그때 보낸 방향에서 다시 재므로 차이는 쌓이지 않고
        # 늘 -180~180도 안이다. 자르면 각속도 상한을 넘는다.
        seconds = max(self.yaw_min, 1.5 * abs(yaw) / self.yaw_speed)
        # 올림해야 각속도 상한을 넘지 않는다
        self._yaw_frames = max(1, math.ceil(seconds / stream.frame_time - EPSILON))

    def _start_pose(self):
        self._pose_deltas = {}
        self._pose_frames = 0
        self._pose_index = 0
        stream = self.current
        if not self.pose_blend or self._last_pose is None:
            return
        _, first = stream.pose(0)
        joints = stream.clip.joints
        m = stream.motion_root
        fixed = set()  # 이동 관절의 조상
        i = joints[m].parent
        while i >= 0:
            fixed.add(i)
            i = joints[i].parent
        deltas = {}
        for i, joint in enumerate(joints):
            last = self._last_pose.get(joint.name)
            if i in fixed or i == m or last is None:
                continue
            deltas[i] = bvh_reader.quat_mul(last, _inverse(first[i]))
        # Hips: 직전 세계 회전 · 첫 세계 회전⁻¹ = S·turn(ψ). 방향 잇기가 쓰는 turn(ψ)을 떼어 기울기 S만 남긴다
        world = bvh_reader.quat_mul(self._last_rotation, _inverse(stream.root_rotation(first)))
        turn = bvh_reader.quat_axis_angle(UP, self._yaw if self._yaw_frames else 0.0)
        deltas[m] = bvh_reader.quat_mul(world, _inverse(turn))
        largest = max(angle_degrees(d) for d in deltas.values())
        if largest < 1e-6:
            return
        self._pose_deltas = deltas
        # 바퀴보다 길어도 자르지 않는다(방향과 같은 이유). 올림해야 각속도 상한을 넘지 않는다
        seconds = max(self.pose_min, 1.5 * largest / self.pose_speed)
        self._pose_frames = max(1, math.ceil(seconds / stream.frame_time - EPSILON))


class PassThrough:
    """결함 단계의 모양. 프레임 하나를 받아 보낼 프레임 목록(0개 이상)을 돌려준다.

    M2의 결함 단계(sender_faults의 떨림·가림·끊김)는 같은 모양으로 Sender(stages=[...])에 넣는다.
    시퀀스는 단계 앞에서 매기므로, 프레임을 버리면 받는 쪽에서 시퀀스 빈칸으로 보인다.
    """

    def __call__(self, frame):
        return [frame]


def wall_clock_micros():
    return time.time_ns() // 1000


class Sender:
    def __init__(
        self,
        playlist,
        transport,
        speed=1.0,
        stages=None,
        clock=time.monotonic,
        sleep=time.sleep,
        t0_clock=wall_clock_micros,
        skeleton_interval=SKELETON_INTERVAL,
        spin=SPIN,
        control=None,
        encode_frame=joint_stream.encode_frame,
        encode_skeleton=joint_stream.encode_skeleton,
    ):
        """encode_frame은 결함 단계를 지난 joint_stream.Frame을 보낼 바이트로 바꾼다. 데이터그램 하나면 bytes를,
        한 프레임이 여러 데이터그램이면 bytes 목록을 돌려준다(목록은 그 순서로 보낸다). encode_skeleton은
        ClipStream의 joint_stream.Skeleton을 바이트로 바꾸고, None이면 뼈대 패킷을 보내지 않는다. 기본은 둘 다
        joint stream이다. 다른 형식의 송신기(mvn_udp_sender.py, vmc_udp_sender.py)는 결함 단계 뒤의 인코더만
        바꾼다."""
        if speed <= 0:
            raise ValueError("speed must be positive")
        self.playlist = playlist
        self.transport = transport  # bytes -> None, 데이터그램 하나마다 부른다
        self.speed = speed
        self.stages = list(stages) if stages else [PassThrough()]
        self.clock = clock
        self.sleep = sleep
        self.t0_clock = t0_clock
        self.skeleton_interval = skeleton_interval
        self.spin = spin
        self.margin = spin
        # poll(다음 시퀀스)를 가진 제어 입력(sender_control.ControlServer). run이 프레임을 만들기 직전에만
        # 부르므로 켜고 끄기는 프레임 경계에서 일어나고, skip은 제어 입력을 읽지 않는다.
        self.control = control
        self.encode_frame = encode_frame
        self.encode_skeleton = encode_skeleton
        self.sequence = 0
        self.frames_sent = 0
        self.skeletons_sent = 0
        self._last_skeleton_id = None
        self._last_skeleton_time = None

    def _send_skeleton(self, now):
        stream = self.playlist.current
        if self.encode_skeleton is not None:
            self.transport(self.encode_skeleton(stream.skeleton))
            self.skeletons_sent += 1
        self._last_skeleton_id = stream.skeleton.skeleton_id
        self._last_skeleton_time = now

    def _make_frame(self):
        stream = self.playlist.current
        root, rotations = self.playlist.pose()
        frame = joint_stream.Frame(
            source_id=stream.source_id,
            skeleton_id=stream.skeleton.skeleton_id,
            sequence=self.sequence,
            t0_micros=0,
            root_position=root,
            rotations=rotations,
            confidences=[1.0] * len(rotations),  # 녹화 데이터라 모두 1
        )
        self.sequence = (self.sequence + 1) & 0xFFFFFFFF
        return frame

    def _run_stages(self, frame):
        frames = [frame]
        for stage in self.stages:
            frames = [out for f in frames for out in stage(f)]
        return frames

    def step(self, scheduled):
        """프레임 하나를 만들어 보낸다. scheduled는 이 프레임의 예정 시각(clock 기준)이다.

        다음 프레임까지의 간격(초)을 돌려준다.
        """
        stream = self.playlist.current
        if (
            self._last_skeleton_id != stream.skeleton.skeleton_id
            or scheduled - self._last_skeleton_time >= self.skeleton_interval - SKELETON_SLACK
        ):
            self._send_skeleton(scheduled)
        for frame in self._run_stages(self._make_frame()):
            frame.t0_micros = self.t0_clock()
            encoded = self.encode_frame(frame)
            if isinstance(encoded, (bytes, bytearray)):
                self.transport(encoded)
            else:
                for datagram in encoded:
                    self.transport(datagram)
            self.frames_sent += 1
        interval = stream.frame_time / self.speed
        self.playlist.advance()
        return interval

    def skip(self, count):
        """프레임 count개를 보내지 않고 만든다(결함 단계도 돈다). 다음 step은 시퀀스 count부터 보내고
        뼈대 패킷부터 다시 보낸다."""
        transport = self.transport
        self.transport = lambda data: None
        try:
            for i in range(count):
                self.step(i * self.playlist.current.frame_time)
        finally:
            self.transport = transport
        self.frames_sent = 0
        self.skeletons_sent = 0
        self._last_skeleton_id = None
        self._last_skeleton_time = None

    def run(self, duration=None, max_frames=None):
        """duration초 동안, 또는 max_frames개를 보낼 때까지 보낸다. 둘 다 없으면 계속."""
        start = self.clock()
        due = start
        produced = 0
        while True:
            # 예정 시각이 [start, start + duration) 안인 프레임만 보낸다
            if duration is not None and due - start >= duration - EPSILON:
                return
            now = self.clock()
            if now < due:
                if self.spin <= 0:  # 시계를 흉내 내는 테스트용
                    self.sleep(due - now)
                    continue
                wait = due - now - self.margin
                if wait > 0:
                    self.sleep(wait)
                    late = self.clock() - (now + wait)
                    # 늦게 깬 만큼은 바로 따라가고, 덜 늦으면 천천히 줄인다
                    self.margin = min(MAX_SPIN, max(self.spin, self.margin * 0.98, late + 0.0005))
                continue
            if now - due > MAX_LAG:
                due = now
            if self.control is not None:
                self.control.poll(self.sequence)
            due += self.step(due)
            produced += 1
            if max_frames is not None and produced >= max_frames:
                return


class UdpTransport:
    """패킷을 한 주소로 보낸다. 받는 쪽이 없어도(ECONNREFUSED 등) 멈추지 않는다."""

    def __init__(self, host, port):
        family = socket.AF_INET6 if ":" in host else socket.AF_INET
        self.sock = socket.socket(family, socket.SOCK_DGRAM)
        self.address = (host, port)

    def __call__(self, data):
        try:
            self.sock.sendto(data, self.address)
        except OSError as e:
            print(f"send failed: {e}", file=sys.stderr)

    def close(self):
        self.sock.close()


def build_playlist(paths, source_id, root_blend=False):
    return Playlist([ClipStream(bvh_reader.load(p), source_id) for p in paths], root_blend=root_blend)


def joint_stream_encoders(playlist):
    """BVH 송신기의 인코더: joint stream 프레임과 뼈대 패킷."""
    return {"encode_frame": joint_stream.encode_frame, "encode_skeleton": joint_stream.encode_skeleton}


def main(argv=None):
    run_cli(argv, __doc__, joint_stream.DEFAULT_PORT, joint_stream_encoders)


def run_cli(argv, doc, default_port, make_encoders, source_id_option=True):
    """명령줄을 읽어 클립을 보낸다. 형식마다 다른 것은 기본 포트와 인코더뿐이다.

    make_encoders(playlist)는 Sender에 넘길 encode_frame, encode_skeleton을 담은 dict를 돌려준다. 결함 옵션,
    시드, 결함 로그, --control-port는 형식과 상관없이 같다. source_id_option이 False면 --source-id를 받지
    않는다(소스 ID 칸이 없는 형식).
    """
    parser = argparse.ArgumentParser(description=doc.split("\n\n")[0])
    parser.add_argument("--host", default="127.0.0.1", help="받는 주소 (기본 127.0.0.1)")
    parser.add_argument("--port", type=int, default=default_port, help=f"받는 포트 (기본 {default_port})")
    parser.add_argument(
        "--clip",
        action="append",
        dest="clips",
        metavar="BVH",
        help="보낼 BVH. 여러 번 주면 그 순서로 잇는다 (기본: MotionData/BandaiNamco의 두 클립)",
    )
    parser.add_argument("--speed", type=float, default=1.0, help="재생 속도 배율 (기본 1.0)")
    if source_id_option:
        parser.add_argument("--source-id", default=DEFAULT_SOURCE_ID, help="소스 ID")
    parser.add_argument("--root-blend", action="store_true",
                        help="클립 경계에서 루트 수평 위치를 직전 자리에서 이어 클립 자리로 천천히 되돌린다(#205 전 동작). "
                             "기본은 새 클립 자기 자리에서 바로 시작한다")
    parser.add_argument("--duration", type=float, help="이 초만큼 보내고 끝낸다 (기본: 계속)")
    parser.add_argument("--start", type=int, default=0, metavar="N",
                        help="시퀀스 0..N-1을 보내지 않고 건너뛴 뒤 N부터 보낸다(결함 위치는 처음부터 보낸 것과 같다)")
    parser.add_argument("--frames", type=int, metavar="N", help="프레임 N개를 보내고 끝낸다 (기본: 계속)")
    parser.add_argument("--seed", type=int, default=0, help="결함 난수의 시드 (기본 0)")
    parser.add_argument("--fault-dropout", metavar="RATE:SECONDS",
                        help="끊김: 프레임의 RATE 비율이 SECONDS초 구간으로 빠진다 (예: 0.05:0.5)")
    parser.add_argument("--fault-occlusion", action="append", default=[], metavar="GROUP:RATE:SECONDS",
                        help="가림: GROUP 관절의 신뢰도가 RATE 비율의 프레임에서 SECONDS초 구간으로 0이다. "
                             f"GROUP은 {', '.join(sender_faults.JOINT_GROUPS)} 또는 관절 이름을 +로 이은 것. "
                             "여러 번 줄 수 있다 (예: left-arm:0.1:1.0)")
    parser.add_argument("--fault-jitter", action="append", default=[], metavar="GROUP:DEGREES[:RATE:SECONDS]",
                        help="떨림: GROUP 관절의 로컬 회전에 회전각 RMS가 DEGREES도인 무작위 회전을 프레임마다 "
                             "곱한다. GROUP은 all, 가림과 같은 묶음, 또는 관절 이름을 +로 이은 것. "
                             "RATE:SECONDS를 주면 그 구간 동안만 떨린다. 여러 번 줄 수 있다 (예: all:2)")
    parser.add_argument("--fault-log", metavar="PATH", help="결함 구간 로그(JSON Lines)를 이 파일에도 쓴다")
    parser.add_argument("--control-port", type=int, metavar="PORT",
                        help="실행 중에 결함 종류별 켜기·끄기를 127.0.0.1:PORT(UDP)로 받는다 "
                             f"(운영자 콘솔의 기본은 {sender_control.DEFAULT_PORT}). 주지 않은 종류는 기본 세기로 꺼 둔 채 시작한다")
    args = parser.parse_args(argv)
    if args.speed <= 0:
        parser.error("--speed must be positive")
    if args.start < 0:
        parser.error("--start must be >= 0")
    if args.frames is not None and args.frames <= 0:
        parser.error("--frames must be positive")
    if args.control_port is not None and not 0 < args.control_port < 65536:
        parser.error("--control-port must be in 1..65535")
    try:
        dropout = sender_faults.parse_dropout(args.fault_dropout) if args.fault_dropout else None
        occlusions = [sender_faults.parse_occlusion(t) for t in args.fault_occlusion]
        jitters = [sender_faults.parse_jitter(t) for t in args.fault_jitter]
    except ValueError as e:
        parser.error(str(e))
    initially_on = None
    if args.control_port is not None:
        dropout, occlusions, jitters, initially_on = sender_control.with_defaults(dropout, occlusions, jitters)

    paths = [Path(p) for p in args.clips] if args.clips else DEFAULT_CLIPS
    playlist = build_playlist(paths, getattr(args, "source_id", DEFAULT_SOURCE_ID), root_blend=args.root_blend)
    for stream in playlist.streams:
        clip = stream.clip
        print(
            f"{Path(clip.path).name}: {len(clip.joints)} joints, {clip.frame_count} frames, "
            f"{1.0 / clip.frame_time:.3f} fps, skeleton {stream.skeleton.skeleton_id:08x}, "
            f"motion root {clip.joints[stream.motion_root].name}"
        )
    log_file = None
    fault_log = None
    stages = None
    switch = None
    if dropout or occlusions or jitters:
        if args.fault_log:
            Path(args.fault_log).parent.mkdir(parents=True, exist_ok=True)
            log_file = open(args.fault_log, "w", encoding="utf-8")

        def write(line):
            print(f"fault {line}")
            if log_file:
                log_file.write(line + "\n")
                log_file.flush()

        fault_log = sender_faults.FaultLog(write, wall_clock_micros)
        skeletons = {s.skeleton.skeleton_id: [j.name for j in s.skeleton.joints]
                     for s in playlist.streams}
        frame_interval = playlist.streams[0].frame_time / args.speed
        try:
            stages = sender_faults.build_stages(dropout, occlusions, args.seed, frame_interval,
                                                skeletons, log=fault_log, jitters=jitters)
        except ValueError as e:
            if log_file:
                log_file.close()
            parser.error(str(e))
        control_info = None
        if initially_on is not None:
            switch = sender_control.FaultSwitch(stages, log=fault_log)
            for kind in sender_control.KINDS:
                if switch.available(kind) and kind not in initially_on:
                    for stage in switch.stages[kind]:
                        stage.enabled = False  # 시작 상태라 로그에 control 줄을 쓰지 않는다
            control_info = {"port": args.control_port, "enabled": switch.state()}
        fault_log.config(args.seed, stages, control=control_info)
    control = None
    if switch is not None:
        try:
            control = sender_control.ControlServer(switch, args.control_port)
        except OSError as e:
            fault_log.close()
            if log_file:
                log_file.close()
            parser.error(f"--control-port {args.control_port}: {e}")
        on = ", ".join(k for k, v in switch.state().items() if v) or "none"
        print(f"fault control on 127.0.0.1:{args.control_port} (on: {on})")
    transport = UdpTransport(args.host, args.port)
    sender = Sender(playlist, transport, speed=args.speed, stages=stages, control=control,
                    **make_encoders(playlist))
    if args.start:
        sender.skip(args.start)
        print(f"skipped sequences 0..{args.start - 1}")
    print(f"sending to {args.host}:{args.port} at {args.speed}x (Ctrl+C to stop)")
    try:
        sender.run(duration=args.duration, max_frames=args.frames)
    except KeyboardInterrupt:
        pass
    finally:
        transport.close()
        if control:
            control.close()
        if fault_log:
            fault_log.close()
        if log_file:
            log_file.close()
    print(f"sent {sender.frames_sent} frames"
          + (f", {sender.skeletons_sent} skeleton packets" if sender.encode_skeleton else "")
          + (f", {fault_log.segments} fault segments" if fault_log else ""))


if __name__ == "__main__":
    main()
