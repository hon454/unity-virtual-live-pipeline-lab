"""Python 송신기가 만든 joint stream 패킷을 C# 테스트 고정값으로 쓴다.

Assets/Tests/EditMode/Fixtures/의 .bytes 두 개를 C# EditMode 테스트(JointStreamFixtureTests)가
읽어 C# 코덱으로 풀고, 다시 써서 바이트가 같은지 확인한다. Python 단위 테스트는 이 스크립트가
지금 만드는 바이트가 커밋된 파일과 같은지 확인한다. 패킷 형식이나 송신기를 바꿨으면 다시 만든다.

    python3 Tools/make_joint_stream_fixture.py
"""

from pathlib import Path

import bvh_reader
import joint_stream
from bvh_udp_sender import DEFAULT_CLIPS, DEFAULT_SOURCE_ID, ClipStream

ROOT = Path(__file__).resolve().parent.parent
FIXTURE_DIR = ROOT / "Assets" / "Tests" / "EditMode" / "Fixtures"
SKELETON_FILE = "joint_stream_v1_skeleton.bytes"
FRAME_FILE = "joint_stream_v1_frame.bytes"

CLIP = DEFAULT_CLIPS[0]  # dataset-1_dance-short_normal_001.bvh
FRAME_INDEX = 120
SEQUENCE = 0x01020304
T0_MICROS = 1_765_000_000_123_456


def build():
    stream = ClipStream(bvh_reader.load(CLIP), DEFAULT_SOURCE_ID)
    root, rotations = stream.pose(FRAME_INDEX)
    count = len(rotations)
    frame = joint_stream.Frame(
        source_id=DEFAULT_SOURCE_ID,
        skeleton_id=stream.skeleton.skeleton_id,
        sequence=SEQUENCE,
        t0_micros=T0_MICROS,
        root_position=root,
        rotations=rotations,
        # 신뢰도 필드도 확인하도록 관절마다 다른 값을 넣는다(송신기는 1을 보낸다)
        confidences=[i / (count - 1) for i in range(count)],
    )
    return {
        SKELETON_FILE: joint_stream.encode_skeleton(stream.skeleton),
        FRAME_FILE: joint_stream.encode_frame(frame),
    }


def main():
    FIXTURE_DIR.mkdir(parents=True, exist_ok=True)
    for name, data in build().items():
        (FIXTURE_DIR / name).write_bytes(data)
        print(f"wrote {FIXTURE_DIR / name} ({len(data)} bytes)")


if __name__ == "__main__":
    main()
