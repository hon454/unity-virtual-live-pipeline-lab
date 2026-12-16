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

SPEC = "https://raw.githubusercontent.com/vrm-c/vrm-specification/94e82dd346fa6cf0337c4421728640e5252dd38e/samples"
POLY = "https://raw.githubusercontent.com/PolygonalMind/100Avatars/ff07c2ad0017819c4e5366656ee1e5bcc4029bd4"

# (파일 이름, URL, SHA-256). 출처와 이용 조건은 Docs/Assets.md "아바타"에 있다.
# VRoid AvatarSample A·B·C와 니코니코 입체짱은 배포처 로그인이 필요해 여기서 받지 않는다(#35).
AVATARS = [
    (
        "Seed-san.vrm",
        f"{SPEC}/Seed-san/vrm/Seed-san.vrm",
        "624d0d554bc205bbdc33e22a68a2c3c20edebb3e573011ead8878a65e5329b23",
    ),
    (
        "VRM1_Constraint_Twist_Sample.vrm",
        f"{SPEC}/VRM1_Constraint_Twist_Sample/vrm/VRM1_Constraint_Twist_Sample.vrm",
        "12c2b97e95e700783a6a550dc0eee2d7880aeedccef9ae67bc4c5a2f0f2631a2",
    ),
    # 100Avatars는 극단적인 비율의 시험용이다. VRM 0.x라서 1.0 변환 확인에도 쓴다.
    (
        "100Avatars_003_Jimmy.vrm",
        f"{POLY}/100Avatars_003/100Avatars_003_Jimmy.vrm",
        "312131992e561cb37be8d816520715ab997ceb2aa2b43de9feb5523409db22be",
    ),
    (
        "100Avatars_038_Kate.vrm",
        f"{POLY}/100Avatars_038/100Avatars_038_Kate.vrm",
        "d857bca56a26730b4f78872ffa322d11b6f427580e3224d1b1cd43368b50f9de",
    ),
    (
        "100Avatars_050_Samuela.vrm",
        f"{POLY}/100Avatars_050/100Avatars_050_Samuela.vrm",
        "4239cf278f8c8add791c84106cce0b50e20f525bc34f9d28d50a7cdb0ebb5e40",
    ),
    (
        "100Avatars_071_LilBro.vrm",
        f"{POLY}/100Avatars_071/100Avatars_071_LilBro.vrm",
        "dfbd0d7dcf55f69e51902967684fe080d096fa6ae9d554c0c4c9439209ed7623",
    ),
    (
        "100Avatars_091_BigBro.vrm",
        f"{POLY}/100Avatars_091/100Avatars_091_BigBro.vrm",
        "a2d3d7c604a1c1dc6ea4e66346d69e045379ac1896cbde1fa3392ff710c876c7",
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
