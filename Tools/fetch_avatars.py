"""받는 아바타 샘플을 Assets/Avatars/Downloaded/에 내려받는다.

재배포 조건이 분명하지 않은 샘플은 저장소에 넣지 않고 이 스크립트로만 받는다(Docs/Assets.md).
커밋과 SHA-256을 고정해 같은 파일을 받는다. 이미 받은 파일은 해시가 맞으면 건너뛴다.

    python3 Tools/fetch_avatars.py
"""

import hashlib
import sys
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DEST = ROOT / "Assets" / "Avatars" / "Downloaded"

# (파일 이름, URL, SHA-256)
AVATARS = [
    (
        "Seed-san.vrm",
        "https://raw.githubusercontent.com/vrm-c/vrm-specification/"
        "94e82dd346fa6cf0337c4421728640e5252dd38e/samples/Seed-san/vrm/Seed-san.vrm",
        "624d0d554bc205bbdc33e22a68a2c3c20edebb3e573011ead8878a65e5329b23",
    ),
]


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main() -> int:
    DEST.mkdir(parents=True, exist_ok=True)
    failed = False
    for name, url, expected in AVATARS:
        path = DEST / name
        if path.exists() and sha256(path) == expected:
            print(f"skip  {name} (already downloaded)")
            continue
        tmp = path.with_suffix(path.suffix + ".part")
        print(f"fetch {name}")
        urllib.request.urlretrieve(url, tmp)
        actual = sha256(tmp)
        if actual != expected:
            tmp.unlink()
            print(f"error {name}: sha256 {actual} != {expected}", file=sys.stderr)
            failed = True
            continue
        tmp.replace(path)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
