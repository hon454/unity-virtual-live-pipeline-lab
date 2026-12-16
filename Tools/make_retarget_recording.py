"""녹화 클립의 일부를 송신기와 같은 joint stream 패킷으로 묶어 파일 하나에 쓴다.

리타기팅 PlayMode 테스트(RetargetTests)와 Evidence GIF 촬영이 이 파일을 루프백 UDP로
"재생"한다. 실시간 송신기와 달리 프레임을 고를 수 있어 결과가 매번 같다.

파일 형식: [uint16 길이, 리틀 엔디언][패킷]의 반복. 첫 패킷은 뼈대 패킷이고 나머지는 프레임
패킷이다. 프레임의 시퀀스는 클립의 프레임 번호다.

--directions를 주면 같은 프레임마다 BVH 원본 관절 위치로 계산한 주요 뼈의 세계 방향을 쓴다.
C# 어댑터를 거치지 않은 값이라 테스트의 "원본"이다. 좌표는 Unity 좌표계(X를 뒤집는다)다.
한 줄이 "프레임 시작뼈 끝뼈 x y z"다.

    python3 Tools/make_retarget_recording.py                # 커밋하는 테스트 고정값(짧은 클립, 30프레임마다)
    python3 Tools/make_retarget_recording.py --start 360 --count 90 --step 2 \\
        --out Logs/retarget-evidence/recording.bytes        # Evidence GIF용(커밋 안 함)
"""

import argparse
import math
import struct
from pathlib import Path

import bvh_reader
import joint_stream
from bvh_udp_sender import DEFAULT_CLIPS, DEFAULT_SOURCE_ID, ClipStream

ROOT = Path(__file__).resolve().parent.parent
FIXTURE_DIR = ROOT / "Assets" / "Tests" / "PlayMode" / "Fixtures"
RECORDING_FILE = "retarget_short_clip.bytes"
DIRECTIONS_FILE = "retarget_short_clip_directions.txt"

CLIP = DEFAULT_CLIPS[0]  # dataset-1_dance-short_normal_001.bvh. 팔꿈치와 무릎이 한 축으로만 굽는다
FIXTURE_STEP = 30  # 1초마다. 1901프레임에서 64프레임
FRAME_TIME_MICROS = 33_333

# (BVH 시작 관절, BVH 끝 관절, 시작 HumanBodyBones, 끝 HumanBodyBones)
SEGMENTS = [
    ("Hips", "Neck", "Hips", "Neck"),
    ("UpperArm_L", "LowerArm_L", "LeftUpperArm", "LeftLowerArm"),
    ("LowerArm_L", "Hand_L", "LeftLowerArm", "LeftHand"),
    ("UpperArm_R", "LowerArm_R", "RightUpperArm", "RightLowerArm"),
    ("LowerArm_R", "Hand_R", "RightLowerArm", "RightHand"),
    ("UpperLeg_L", "LowerLeg_L", "LeftUpperLeg", "LeftLowerLeg"),
    ("LowerLeg_L", "Foot_L", "LeftLowerLeg", "LeftFoot"),
    ("UpperLeg_R", "LowerLeg_R", "RightUpperLeg", "RightLowerLeg"),
    ("LowerLeg_R", "Foot_R", "RightLowerLeg", "RightFoot"),
]


def frame_indices(stream, start, count, step):
    last = stream.frame_count if count is None else min(stream.frame_count, start + count * step)
    return list(range(start, last, step))


def build_recording(stream, indices):
    packets = [joint_stream.encode_skeleton(stream.skeleton)]
    for index in indices:
        root, rotations = stream.pose(index)
        frame = joint_stream.Frame(
            source_id=stream.source_id,
            skeleton_id=stream.skeleton.skeleton_id,
            sequence=index,
            t0_micros=index * FRAME_TIME_MICROS,
            root_position=root,
            rotations=rotations,
            confidences=[1.0] * len(rotations),
        )
        packets.append(joint_stream.encode_frame(frame))
    return b"".join(struct.pack("<H", len(p)) + p for p in packets)


def build_directions(stream, indices):
    clip = stream.clip
    lines = []
    for index in indices:
        frame = clip.frames[index]
        for start, end, start_bone, end_bone in SEGMENTS:
            a = bvh_reader.world_position(clip, frame, clip.joint_index(start))
            b = bvh_reader.world_position(clip, frame, clip.joint_index(end))
            d = (-(b[0] - a[0]), b[1] - a[1], b[2] - a[2])  # BVH → Unity: X를 뒤집는다
            n = math.sqrt(sum(c * c for c in d))
            lines.append(f"{index} {start_bone} {end_bone} {d[0] / n:.6f} {d[1] / n:.6f} {d[2] / n:.6f}")
    return "\n".join(lines) + "\n"


def build_fixture():
    stream = ClipStream(bvh_reader.load(CLIP), DEFAULT_SOURCE_ID)
    indices = frame_indices(stream, 0, None, FIXTURE_STEP)
    return {
        RECORDING_FILE: build_recording(stream, indices),
        DIRECTIONS_FILE: build_directions(stream, indices).encode("ascii"),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--clip", type=Path, default=CLIP)
    parser.add_argument("--start", type=int, default=0, help="첫 프레임 번호")
    parser.add_argument("--count", type=int, help="프레임 수(기본: 클립 끝까지)")
    parser.add_argument("--step", type=int, default=FIXTURE_STEP, help="몇 프레임마다 담을지")
    parser.add_argument("--out", type=Path, help="녹화 파일 경로. 없으면 테스트 고정값을 다시 만든다")
    args = parser.parse_args()

    if args.out is None:
        FIXTURE_DIR.mkdir(parents=True, exist_ok=True)
        for name, data in build_fixture().items():
            (FIXTURE_DIR / name).write_bytes(data)
            print(f"wrote {FIXTURE_DIR / name} ({len(data)} bytes)")
        return

    stream = ClipStream(bvh_reader.load(args.clip), DEFAULT_SOURCE_ID)
    indices = frame_indices(stream, args.start, args.count, args.step)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_bytes(build_recording(stream, indices))
    print(f"wrote {args.out} ({len(indices)} frames, {indices[0]}..{indices[-1]} step {args.step})")


if __name__ == "__main__":
    main()
