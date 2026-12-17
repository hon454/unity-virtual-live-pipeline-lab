"""웹캠 추적기가 쓰는 MediaPipe 모델 묶음(.task)을 Tools/webcam/models/에 내려받는다.

모델 묶음 전체에 어떤 재배포 조건이 걸리는지 분명하지 않아 저장소에 넣지 않고 이 스크립트로만 받는다
(Docs/Assets.md "웹캠 추적기 모델"). 공식 배포 주소의 버전 붙은 경로(…/float16/1/…)에서 받고, 크기와
MD5(배포 서버가 x-goog-hash로 알리는 값), SHA-256을 확인한다. 받은 폴더는 .gitignore에 있다.
이미 받은 파일은 확인값이 맞으면 건너뛴다. 표준 라이브러리만 쓴다.

    python3 Tools/fetch_webcam_models.py

SHA-256이 아직 고정되지 않은 모델(SHA256이 None)은 크기와 MD5가 맞으면 두고, 계산한 SHA-256을 찍는다.
그 값을 아래 MODELS에 적어 고정한다(이슈 #167에서 사람이 처음 받을 때).
"""

import base64
import hashlib
import sys
import urllib.request
from dataclasses import dataclass
from pathlib import Path
from typing import Optional

DEST = Path(__file__).resolve().parent / "webcam" / "models"
BASE = "https://storage.googleapis.com/mediapipe-models"


@dataclass(frozen=True)
class Model:
    name: str  # DEST 안의 파일 이름
    url: str
    size: int  # 바이트
    md5: str  # 배포 서버의 x-goog-hash md5(base64). 2026-12-17에 HEAD 요청으로 확인
    sha256: Optional[str]  # 받은 파일의 SHA-256(hex). None이면 아직 고정하지 않았다


FACE = Model(
    "face_landmarker.task",
    f"{BASE}/face_landmarker/face_landmarker/float16/1/face_landmarker.task",
    3_758_596,
    "sOcnSQehZEQE/vZrKN1thQ==",
    None,
)
POSE = Model(
    "pose_landmarker_full.task",
    f"{BASE}/pose_landmarker/pose_landmarker_full/float16/1/pose_landmarker_full.task",
    9_398_198,
    "g4eWidNz0UO+CUyXI1Xkjg==",
    None,
)
MODELS = [FACE, POSE]


def digests(path: Path):
    """(크기, MD5 base64, SHA-256 hex)."""
    md5, sha = hashlib.md5(), hashlib.sha256()
    size = 0
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            md5.update(chunk)
            sha.update(chunk)
            size += len(chunk)
    return size, base64.b64encode(md5.digest()).decode("ascii"), sha.hexdigest()


def check(model: Model, path: Path):
    """맞으면 (True, sha256), 틀리면 (False, 이유)."""
    size, md5, sha = digests(path)
    if size != model.size:
        return False, f"size {size} != {model.size}"
    if md5 != model.md5:
        return False, f"md5 {md5} != {model.md5}"
    if model.sha256 is not None and sha != model.sha256:
        return False, f"sha256 {sha} != {model.sha256}"
    return True, sha


def report_unpinned(model: Model, sha: str):
    if model.sha256 is None:
        print(f"note  {model.name}: sha256 {sha} (아직 고정하지 않음. MODELS에 적는다)")


def fetch(model: Model, dest: Path, retrieve=urllib.request.urlretrieve) -> bool:
    path = dest / model.name
    if path.exists():
        ok, detail = check(model, path)
        if ok:
            print(f"skip  {model.name} (already downloaded)")
            report_unpinned(model, detail)
            return True
        print(f"stale {model.name}: {detail}. 다시 받는다")
    tmp = path.with_suffix(path.suffix + ".part")
    print(f"fetch {model.name}")
    retrieve(model.url, tmp)
    ok, detail = check(model, tmp)
    if not ok:
        tmp.unlink()
        print(f"error {model.name}: {detail}", file=sys.stderr)
        return False
    tmp.replace(path)
    report_unpinned(model, detail)
    return True


def main() -> int:
    DEST.mkdir(parents=True, exist_ok=True)
    results = [fetch(m, DEST) for m in MODELS]
    return 0 if all(results) else 1


if __name__ == "__main__":
    sys.exit(main())
