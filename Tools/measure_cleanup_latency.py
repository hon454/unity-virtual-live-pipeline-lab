"""클린업 지연(t1 → t2)을 결함 5종 × 클린업 설정 3가지, 15조합으로 잰다(measurement.md "결함 비교"의 지연, #97).
명령 하나로 끝난다.

1. 조합 목록(plan.json)을 Logs/cleanup-latency/에 쓴다. 결함 옵션, 시드, 구간은 compare_cleanup.py의 비교표와
   같다(make_fault_recordings.py의 기본값). 클린업 설정은 끔, 메우기만, 메우기+필터(기본 1 Hz, β 0.01)다.
2. batch 모드 Unity에서 PlayMode 테스트 CleanupLatency_LiveSender_RecordsSamples를 돌린다. 테스트는 무대(두
   아바타)를 만들고 조합마다 --port에서 UDP 입력을 연 뒤 실시간 송신기(bvh_udp_sender.py)를 띄운다. 송신기는
   구간 앞 --warmup초부터 보내고, 테스트는 구간 안의 받은 프레임마다 t2 − t1을 표본으로 남긴다. 메운 프레임은
   뺀다(measurement.md "지연 표시"의 표본 규칙).
3. 조합마다 평균, 95번째 백분위, 최대, 표본 수를 results.csv와 results.md에 쓰고 표를 출력한다. 조건(기기,
   batch 모드, 입력과 구간, 실행 시간)과 실행 라벨을 표 머리에 붙인다.

시간 값이라 부하가 섞인다. 기록할 수치는 main 체크아웃에서 다른 세션이 Unity를 돌리지 않을 때 잰다
(unity.md "에디터와 batch 모드"). 같은 프로젝트를 연 에디터가 있으면 batch 모드가 실패한다.

    python3 Tools/measure_cleanup_latency.py --label m2-cleanup-latency-1
    python3 Tools/measure_cleanup_latency.py --label smoke --port 39651 --count 90 --kinds none dropout --settings off fill
"""

import argparse
import csv
import json
import math
import platform
import subprocess
import sys
import time
from datetime import datetime
from pathlib import Path

import compare_cleanup
import make_fault_recordings
import run_demo

ROOT = Path(__file__).resolve().parent.parent
OUT_DIR = ROOT / "Logs" / "cleanup-latency"  # 테스트(CleanupLatencyTests.OutputDir)가 읽는 곳
SENDER = ROOT / "Tools" / "bvh_udp_sender.py"
TEST_FILTER = "CleanupLatency_LiveSender_RecordsSamples"
FPS = 30  # 클립의 프레임 레이트. 구간(시퀀스 수)을 초로 바꿀 때 쓴다
DEFAULT_PORT = 39600
DEFAULT_WARMUP = 2.0
DEFAULT_TARGET_FPS = 60

FAULT_NAMES = {"none": "없음", "dropout": "끊김", "occlusion": "가림", "jitter": "떨림", "mixed": "섞음"}

# (키, 표에 쓰는 이름, 클린업, 필터). 필터는 기본값(OneEuroSettings.Default)이다.
SETTINGS = (
    ("off", "끔", False, False),
    ("fill", "메우기만", True, False),
    ("filter", "메우기+필터(기본 1 Hz, β 0.01)", True, True),
)
SETTING_KEYS = tuple(s[0] for s in SETTINGS)


def fault_sender_args(kind, seed, dropout, occlusion, jitter):
    """결함 종류 → 송신기의 결함 인자. make_fault_recordings.fault_options와 같은 조합이다."""
    if kind not in make_fault_recordings.KINDS:
        raise ValueError(f"unknown fault kind {kind!r}")
    args = []
    if kind in ("dropout", "mixed"):
        args += ["--fault-dropout", dropout]
    if kind in ("occlusion", "mixed"):
        args += ["--fault-occlusion", occlusion]
    if kind in ("jitter", "mixed"):
        args += ["--fault-jitter", jitter]
    return ["--seed", str(seed)] + args if args else []


def dotnet_arguments(args):
    """인자 목록 → .NET ProcessStartInfo.Arguments 문자열. 모두 큰따옴표로 감싼다."""
    out = []
    for arg in args:
        escaped, backslashes = [], 0
        for ch in str(arg):
            if ch == "\\":
                backslashes += 1
                continue
            if ch == '"':
                escaped.append("\\" * (backslashes * 2 + 1) + '"')
            else:
                escaped.append("\\" * backslashes + ch)
            backslashes = 0
        escaped.append("\\" * (backslashes * 2))
        out.append('"' + "".join(escaped) + '"')
    return " ".join(out)


def build_plan(label, port, seed, start, count, warmup, target_fps, kinds, settings, clip, out_dir,
               python=sys.executable, dropout=make_fault_recordings.DEFAULT_DROPOUT,
               occlusion=make_fault_recordings.DEFAULT_OCCLUSION, jitter=make_fault_recordings.DEFAULT_JITTER):
    """테스트가 읽는 plan(dict). 조합은 결함 종류마다 설정 순서로 둔다."""
    warmup_frames = min(start, int(round(warmup * FPS)))
    runs = []
    for kind in kinds:
        for key in settings:
            _, name, cleanup, smoothing = next(s for s in SETTINGS if s[0] == key)
            stem = f"{kind}-{key}"
            argv = [str(SENDER), "--clip", str(clip), "--port", str(port),
                    "--start", str(start - warmup_frames), "--frames", str(warmup_frames + count)]
            faults = fault_sender_args(kind, seed, dropout, occlusion, jitter)
            if faults:
                argv += faults + ["--fault-log", str(Path(out_dir) / f"{stem}.faults.jsonl")]
            runs.append({
                "fault": kind, "setting": key, "cleanup": cleanup, "smoothing": smoothing,
                "executable": str(python), "arguments": dotnet_arguments(argv),
                "samples": f"{stem}.csv", "senderLog": f"{stem}.sender.log",
            })
    return {
        "label": label, "port": port, "seed": seed, "start": start, "count": count,
        "warmupFrames": warmup_frames, "targetFrameRate": target_fps, "clip": Path(clip).name,
        "dropout": dropout, "occlusion": occlusion, "jitter": jitter,
        # 송신이 끝나지 않을 때 멈추는 시간. 실시간 길이의 두 배와 여유
        "runTimeoutSeconds": 2.0 * (warmup_frames + count) / FPS + 30.0,
        "runs": runs,
    }


def percentile(values, q):
    """선형 보간 백분위(numpy의 기본 'linear'와 같다). values는 비어 있지 않다."""
    ordered = sorted(values)
    if len(ordered) == 1:
        return ordered[0]
    pos = (len(ordered) - 1) * q / 100.0
    lo = math.floor(pos)
    hi = min(lo + 1, len(ordered) - 1)
    return ordered[lo] + (ordered[hi] - ordered[lo]) * (pos - lo)


def stats(latencies_ms):
    """→ (평균, p95, 최대, 표본 수). 표본이 없으면 값은 NaN."""
    if not latencies_ms:
        nan = float("nan")
        return nan, nan, nan, 0
    return (sum(latencies_ms) / len(latencies_ms), percentile(latencies_ms, 95), max(latencies_ms), len(latencies_ms))


def read_samples(path):
    """테스트가 쓴 표본 CSV(sequence,t1,t2,latency_ms) → 지연(ms) 목록."""
    with open(path, newline="", encoding="utf-8") as f:
        return [float(row["latency_ms"]) for row in csv.DictReader(f)]


def read_runs(path):
    """테스트가 쓴 runs.csv → {(결함, 설정): 행}."""
    with open(path, newline="", encoding="utf-8") as f:
        return {(row["fault"], row["setting"]): row for row in csv.DictReader(f)}


def summarize(plan, out_dir):
    """조합마다 표의 한 줄(dict)."""
    out_dir = Path(out_dir)
    runs = read_runs(out_dir / "runs.csv")
    rows = []
    for run in plan["runs"]:
        info = runs[(run["fault"], run["setting"])]
        mean, p95, peak, n = stats(read_samples(out_dir / run["samples"]))
        rows.append({
            "fault": run["fault"], "setting": run["setting"],
            "mean_ms": mean, "p95_ms": p95, "max_ms": peak, "samples": n,
            "filled": int(info["filled_frames"]), "unity_fps": float(info["unity_fps"]),
        })
    return rows


def default_device(run=subprocess.run):
    """CPU 이름과 OS 버전. 호스트 이름은 쓰지 않는다(공개 저장소)."""
    cpu = platform.machine()
    try:
        found = run(["sysctl", "-n", "machdep.cpu.brand_string"], capture_output=True, text=True, check=False).stdout.strip()
        cpu = found or cpu
    except OSError:
        pass
    version = platform.mac_ver()[0]
    return f"{cpu}, macOS {version}" if version else f"{cpu}, {platform.system()} {platform.release()}"


def conditions(plan, mode, elapsed_seconds, device=None, when=None):
    device = device or default_device()
    when = when or datetime.now().strftime("%Y-%m-%d %H:%M")
    start, count, warm = plan["start"], plan["count"], plan["warmupFrames"]
    target = plan["targetFrameRate"]
    return [
        ("실행 라벨", plan["label"] or "(라벨 없음)"),
        ("날짜", when),
        ("기기", device),
        ("모드", f"{mode}, Application.targetFrameRate {target if target > 0 else '제한 없음'}"),
        ("입력", f"{plan['clip']}, 실시간 송신기(bvh_udp_sender.py) → UDP 127.0.0.1:{plan['port']}"),
        ("구간", f"시퀀스 {start}~{start + count - 1}({count / FPS:.1f}초). 앞 {warm}프레임({warm / FPS:.1f}초)은 보내되 재지 않는다"),
        ("결함", f"시드 {plan['seed']}, 끊김 {plan['dropout']}, 가림 {plan['occlusion']}, 떨림 {plan['jitter']}"),
        ("실행 시간", f"{elapsed_seconds / 60:.1f}분(무대 만들기 포함, 조합 {len(plan['runs'])}개)"),
    ]


def fmt(value, digits=2):
    return "—" if value is None or (isinstance(value, float) and math.isnan(value)) else f"{value:.{digits}f}"


def markdown(plan, rows, conds):
    names = {key: name for key, name, _, _ in SETTINGS}
    lines = ["# 클린업 지연(t1 → t2)", ""]
    lines += [f"- {k}: {v}" for k, v in conds]
    lines += [
        "- 표본: 구간 안의 받은 프레임을 리타기터가 입힌 Unity 프레임마다 t2 − t1. 메운 프레임은 빼고 따로 센다"
        "(measurement.md \"결함 비교\", \"지연 표시\").",
        "",
        "| 결함 | 클린업 | 평균 (ms) | p95 (ms) | 최대 (ms) | 표본 | 메운 프레임 | Unity fps |",
        "| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |",
    ]
    for r in rows:
        lines.append(f"| {FAULT_NAMES[r['fault']]} | {names[r['setting']]} | {fmt(r['mean_ms'])} | {fmt(r['p95_ms'])} | "
                     f"{fmt(r['max_ms'])} | {r['samples']} | {r['filled']} | {fmt(r['unity_fps'], 1)} |")
    return "\n".join(lines) + "\n"


def write_csv(path, plan, rows):
    with open(path, "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["label", "fault", "setting", "mean_ms", "p95_ms", "max_ms", "samples", "filled_frames", "unity_fps"])
        for r in rows:
            w.writerow([plan["label"], r["fault"], r["setting"], fmt(r["mean_ms"], 4), fmt(r["p95_ms"], 4),
                        fmt(r["max_ms"], 4), r["samples"], r["filled"], fmt(r["unity_fps"], 2)])


def unity_command(cli, results_xml, root=ROOT):
    return [cli, "test", "--mode", "PlayMode", "--filter", TEST_FILTER, "-o", str(results_xml), str(root)]


def main(argv=None, run=subprocess.run, out=print, clock=time.monotonic, find_cli=run_demo.find_unity_cli,
         out_dir=OUT_DIR):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--label", required=True, help="실행 라벨. 같은 조건을 다시 잴 때는 새 라벨을 쓴다")
    parser.add_argument("--port", type=int, default=DEFAULT_PORT,
                        help=f"무대가 받고 송신기가 보내는 UDP 포트 (기본 {DEFAULT_PORT})")
    parser.add_argument("--seed", type=int, default=make_fault_recordings.DEFAULT_SEED)
    parser.add_argument("--start", type=int, default=make_fault_recordings.DEFAULT_START, help="구간의 첫 시퀀스")
    parser.add_argument("--count", type=int, default=make_fault_recordings.DEFAULT_COUNT, help="구간의 시퀀스 수(30 fps)")
    parser.add_argument("--warmup", type=float, default=DEFAULT_WARMUP,
                        help=f"구간 앞에서 보내되 재지 않는 초 (기본 {DEFAULT_WARMUP:g})")
    parser.add_argument("--target-fps", type=int, default=DEFAULT_TARGET_FPS,
                        help=f"측정 중 Application.targetFrameRate. 0이면 제한 없음 (기본 {DEFAULT_TARGET_FPS})")
    parser.add_argument("--kinds", nargs="+", default=list(make_fault_recordings.KINDS), choices=make_fault_recordings.KINDS)
    parser.add_argument("--settings", nargs="+", default=list(SETTING_KEYS), choices=SETTING_KEYS)
    parser.add_argument("--clip", type=Path, default=make_fault_recordings.DEFAULT_CLIP)
    parser.add_argument("--device", help="표의 기기 칸 (기본: CPU 이름과 OS 버전)")
    args = parser.parse_args(argv)
    if args.count <= 0 or args.start < 0 or args.warmup < 0:
        parser.error("--count must be positive, --start and --warmup >= 0")
    if not (0 < args.port < 65536):
        parser.error("--port must be 1..65535")

    missing = run_demo.missing_prerequisites(ROOT, args.clip)
    if missing:
        for what, command in missing:
            out(f"없음: {what}. 준비: {command}")
        return 2
    cli = find_cli()
    if cli is None:
        out("unity CLI를 찾지 못했다(Docs/Environment.md)")
        return 2

    out_dir = Path(out_dir)  # 테스트만 바꾼다. Unity 테스트는 OUT_DIR을 읽는다
    out_dir.mkdir(parents=True, exist_ok=True)
    for old in list(out_dir.glob("*.csv")) + list(out_dir.glob("*.log")) + list(out_dir.glob("*.jsonl")) + \
            [out_dir / "results.md", out_dir / "results.xml"]:
        old.unlink(missing_ok=True)  # 지난 실행의 값을 읽지 않는다. 컴파일이 실패하면 결과를 새로 쓰지 않는다
    plan = build_plan(args.label, args.port, args.seed, args.start, args.count, args.warmup, args.target_fps,
                      args.kinds, args.settings, args.clip, out_dir)
    plan_path = out_dir / "plan.json"
    plan_path.write_text(json.dumps(plan, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    results_xml = out_dir / "results.xml"
    command = unity_command(cli, results_xml)
    per_run = (plan["warmupFrames"] + plan["count"]) / FPS
    out(f"{len(plan['runs'])}조합 × {per_run:.1f}초, 포트 {args.port}. 실시간이라 {len(plan['runs']) * per_run / 60:.1f}분 넘게 걸린다")
    out("$ " + " ".join(command))
    began = clock()
    try:
        run(command, cwd=ROOT, check=False)
    finally:
        plan_path.unlink(missing_ok=True)  # 다른 실행이 지난 plan을 읽지 않게
    elapsed = clock() - began

    outcome = compare_cleanup.test_outcome(results_xml)
    if outcome is None or outcome[0] != 1 or outcome[1] != 0 or not (out_dir / "runs.csv").is_file():
        out(f"측정 테스트가 끝나지 않았다(결과: {outcome}). Logs/의 batch 로그에서 'error CS'나 실패 메시지를 본다")
        return 1
    rows = summarize(plan, out_dir)
    table = markdown(plan, rows, conditions(plan, "batch 모드 PlayMode 테스트(unity test)", elapsed, device=args.device))
    (out_dir / "results.md").write_text(table, encoding="utf-8")
    write_csv(out_dir / "results.csv", plan, rows)
    out(table)
    out(f"표: {out_dir / 'results.md'}, {out_dir / 'results.csv'}. 표본: {out_dir}/<결함>-<설정>.csv")
    return 0


if __name__ == "__main__":
    sys.exit(main())
