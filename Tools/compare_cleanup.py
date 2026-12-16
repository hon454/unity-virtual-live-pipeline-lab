"""클린업 설정 비교 표를 만든다(measurement.md "결함 비교", #78). 명령 하나로 끝난다.

1. make_fault_recordings.py로 결함 종류(없음, 끊김, 가림, 떨림, 섞음)마다 같은 시드의 녹화를 쓴다.
2. batch 모드 Unity에서 PlayMode 테스트 CleanupComparison_SeededFaults_WritesTable을 돌린다.
   녹화마다 클린업 설정(끔, 메우기만, 메우기+필터 세 벌)을 바꿔 프레임 단위로 재생하고 무대의 두
   아바타에서 지표를 잰다.
3. 테스트가 쓴 표(results.md)를 출력한다. results.csv는 같은 값의 소수 넷째 자리까지다.

같은 프로젝트를 연 에디터가 있으면 batch 모드가 실패한다(unity.md "에디터와 batch 모드").
지연 같은 시간 지표는 이 표에 없다. 표의 지표는 부하와 상관없으므로 워크트리에서 돌려도 된다.

    python3 Tools/compare_cleanup.py --label m2-cleanup-compare-1
"""

import argparse
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

import make_fault_recordings
import run_demo

ROOT = Path(__file__).resolve().parent.parent
OUT_DIR = ROOT / "Logs" / "cleanup-compare"
TEST_FILTER = "CleanupComparison_SeededFaults_WritesTable"


def unity_command(cli, results_xml, root=ROOT):
    return [cli, "test", "--mode", "PlayMode", "--filter", TEST_FILTER, "-o", str(results_xml), str(root)]


def test_outcome(results_xml):
    """NUnit 결과 파일 → (통과 수, 실패 수, 건너뜀 수). 파일이 없으면 None."""
    path = Path(results_xml)
    if not path.is_file():
        return None
    run = ET.parse(path).getroot()
    return (int(run.get("passed", 0)), int(run.get("failed", 0)), int(run.get("skipped", 0)))


def main(argv=None, run=subprocess.run, out=print):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--label", required=True, help="실행 라벨. 같은 조건을 다시 잴 때는 새 라벨을 쓴다")
    parser.add_argument("--seed", type=int, default=make_fault_recordings.DEFAULT_SEED)
    args = parser.parse_args(argv)

    out_dir = OUT_DIR  # 테스트(CleanupComparisonTests.OutputDir)가 읽는 곳
    make_fault_recordings.main(["--out-dir", str(out_dir), "--seed", str(args.seed), "--label", args.label])

    results_xml = out_dir / "results.xml"
    for name in ("results.xml", "results.md", "results.csv"):
        (out_dir / name).unlink(missing_ok=True)  # 컴파일이 실패하면 결과를 새로 쓰지 않는다
    cli = run_demo.find_unity_cli()
    if cli is None:
        out("unity CLI를 찾지 못했다(Docs/Environment.md)")
        return 2
    command = unity_command(cli, results_xml)
    out("$ " + " ".join(command))
    run(command, cwd=ROOT, check=False)

    outcome = test_outcome(results_xml)
    table = out_dir / "results.md"
    if outcome is None or outcome[0] != 1 or outcome[1] != 0 or not table.is_file():
        out(f"비교 테스트가 끝나지 않았다(결과: {outcome}). Logs/의 batch 로그에서 'error CS'나 실패 메시지를 본다")
        return 1
    out(table.read_text(encoding="utf-8"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
