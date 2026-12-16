"""반다이남코 연구소 모션 데이터셋의 춤 클립을 MotionData/BandaiNamco/에 다시 받는다.

클립은 저장소에 커밋되어 있다(Docs/Assets.md). 이 스크립트는 받은 방법을 남기고,
커밋된 파일이 원본과 같은지 확인하는 데 쓴다. 데이터셋 저장소(약 300 MB)를 통째로
받지 않고 고정한 커밋에서 필요한 파일만 받는다. 해시가 맞는 파일은 건너뛴다.

    python3 Tools/fetch_bandai_clips.py          # 없거나 다른 파일만 받는다
    python3 Tools/fetch_bandai_clips.py --check  # 받지 않고 해시만 확인한다
"""

import hashlib
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEST = ROOT / "MotionData" / "BandaiNamco"

REPO = "BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset"
COMMIT = "74ead3ba1ae4696404e6086233779f60de8bf9ef"
BASE = (
    f"https://raw.githubusercontent.com/{REPO}/{COMMIT}"
    "/dataset/Bandai-Namco-Research-Motiondataset-1"
)

# (저장할 이름, 데이터셋 폴더 안의 경로, SHA-256)
FILES = [
    (
        "LICENSE",
        "LICENSE",
        "3711f963c05d0be80d53e5923308a6dee31b203da23435c9cfb7c7b6e4dd5e19",
    ),
    (
        "dataset-1_dance-long_normal_001.bvh",
        "data/dataset-1_dance-long_normal_001.bvh",
        "991763028b881f3a40fd603a26a2524cd14712524f6287a298920ccf3248c990",
    ),
    (
        "dataset-1_dance-short_normal_001.bvh",
        "data/dataset-1_dance-short_normal_001.bvh",
        "a9bef1cd697e4274bc1e773c2eb30f9b2c525f1fd57deaf788a6f63ce87fa63f",
    ),
]


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main(argv: list[str]) -> int:
    check_only = "--check" in argv
    DEST.mkdir(parents=True, exist_ok=True)
    failed = False
    for name, rel, expected in FILES:
        path = DEST / name
        if path.exists() and sha256(path) == expected:
            print(f"ok    {name}")
            continue
        if check_only:
            print(f"error {name}: missing or sha256 mismatch", file=sys.stderr)
            failed = True
            continue
        tmp = path.with_name(path.name + ".part")
        print(f"fetch {name}")
        urllib.request.urlretrieve(f"{BASE}/{rel}", tmp)
        actual = sha256(tmp)
        if actual != expected:
            tmp.unlink()
            print(f"error {name}: sha256 {actual} != {expected}", file=sys.stderr)
            failed = True
            continue
        tmp.replace(path)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
