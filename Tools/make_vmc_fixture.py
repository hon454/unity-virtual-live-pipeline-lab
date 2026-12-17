"""같은 클립 프레임 하나를 joint stream 패킷과 VMC 데이터그램(OSC 번들)으로 함께 쓴 고정값을 만든다.

VMC 어댑터(이슈 #158)의 EditMode 테스트가 같은 프레임을 BVH 어댑터와 VMC 어댑터로 바꿔 뼈마다 결과를
비교하는 데 쓴다. 네 파일이 Assets/Tests/EditMode/Fixtures/에 생긴다.

- vmc_cross_skeleton.bytes: joint stream 뼈대 패킷(BVH 어댑터가 먼저 받는다)
- vmc_cross_frame.bytes: joint stream 프레임 패킷. 모든 관절 신뢰도 1
- vmc_cross_bundle_0.bytes, vmc_cross_bundle_1.bytes: 같은 프레임의 VMC 데이터그램 두 개(이 순서로 보낸다).
  0번에 OK, T, Root/Pos와 앞쪽 뼈, 1번에 나머지 뼈가 있고 둘을 합쳐 뼈 21개다. T는 TIME_SECONDS다

Python 단위 테스트는 이 스크립트가 지금 만드는 바이트가 커밋된 파일과 같은지 확인한다. 송신기나 매핑을
바꿨으면 다시 만든다.

    python3 Tools/make_vmc_fixture.py
"""

import bvh_reader
import joint_stream
import vmc_udp_sender
from bvh_udp_sender import DEFAULT_CLIPS, DEFAULT_SOURCE_ID, ClipStream
from make_joint_stream_fixture import FIXTURE_DIR

SKELETON_FILE = "vmc_cross_skeleton.bytes"
FRAME_FILE = "vmc_cross_frame.bytes"
BUNDLE_FILES = ("vmc_cross_bundle_0.bytes", "vmc_cross_bundle_1.bytes")

CLIP = DEFAULT_CLIPS[0]  # dataset-1_dance-short_normal_001.bvh
FRAME_INDEX = 120
SEQUENCE = 0x01020304
T0_MICROS = 1_765_000_000_123_456
TIME_SECONDS = 4.0  # 30 fps의 120번 프레임


def build():
    stream = ClipStream(bvh_reader.load(CLIP), DEFAULT_SOURCE_ID)
    root, rotations = stream.pose(FRAME_INDEX)
    frame = joint_stream.Frame(
        source_id=DEFAULT_SOURCE_ID,
        skeleton_id=stream.skeleton.skeleton_id,
        sequence=SEQUENCE,
        t0_micros=T0_MICROS,
        root_position=root,
        rotations=rotations,
        confidences=[1.0] * len(rotations),
    )
    bundles = vmc_udp_sender.VmcEncoder([stream]).encode(frame, TIME_SECONDS)
    if len(bundles) != len(BUNDLE_FILES):
        raise RuntimeError(f"expected {len(BUNDLE_FILES)} bundles, got {len(bundles)}")
    files = {
        SKELETON_FILE: joint_stream.encode_skeleton(stream.skeleton),
        FRAME_FILE: joint_stream.encode_frame(frame),
    }
    files.update(zip(BUNDLE_FILES, bundles))
    return files


def main():
    FIXTURE_DIR.mkdir(parents=True, exist_ok=True)
    for name, data in build().items():
        (FIXTURE_DIR / name).write_bytes(data)
        print(f"wrote {FIXTURE_DIR / name} ({len(data)} bytes)")


if __name__ == "__main__":
    main()
